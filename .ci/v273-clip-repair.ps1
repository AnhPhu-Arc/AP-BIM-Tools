param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.3 source mismatch: $a"};return $s.Replace($a,$b)}
function Read-Source([string]$p){[IO.File]::ReadAllText((Join-Path $CadExportRoot $p),$utf8)}
function Write-Source([string]$p,[string]$s){[IO.File]::WriteAllText((Join-Path $CadExportRoot $p),$s,$utf8)}
$p=Read-Source 'Cad\Processor.cs'
$p=One $p 'var sheetEnvelopes=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);' 'var sheetEnvelopes=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);var originalClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);'
$p=One $p 'FlattenProjected(s.FinalDwg,s.Layout,flat,v,Say);' 'FlattenProjected(s.FinalDwg,s.Layout,flat,v,Say,originalClips);'
$p=One $p 'MergeFlattened(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes);' 'MergeFlattened(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips);'
Write-Source 'Cad\Processor.cs' $p
$m=Read-Source 'Cad\ModelMerge.cs'
$m=One $m 'static void AddViewportClip(BlockReference block,Transaction dt,Transaction st,Viewport vp,Point3d center,double scale,Action<string> say){' 'static Point2d[] AddViewportClip(BlockReference block,Transaction dt,Transaction st,Viewport vp,Point3d center,double scale,Action<string> say){'
# Capture from the actual viewport, independently of DWG filter persistence.
$a=$m.IndexOf('  static Point2d[] AddViewportClip(');$b=$m.IndexOf('  static void FlattenProjected(',$a)
if($a -lt 0 -or $b -le $a){throw 'Viewport clip method missing'}
$part=$m.Substring($a,$b-$a)
$start=$part.IndexOf('   var filter=new Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilter();')
if($start -lt 0){throw 'Viewport clip creation missing'}
$part=$part.Substring(0,$start)+@'
   var captured=points.Cast<Point2d>().ToArray();
   SetExactClip(block,dt,captured);
   return captured;
  }
'@ +[Environment]::NewLine
$m=$m.Substring(0,$a)+$part+$m.Substring($b)
$m=One $m 'static void FlattenProjected(string input,string layoutName,string output,DwgVersion version,Action<string> say){' 'static void FlattenProjected(string input,string layoutName,string output,DwgVersion version,Action<string> say,Dictionary<string,Point2d[]> originalClips=null){'
$m=One $m 'AddViewportClip(block,dt,st,vp,center,scale,say);' 'var captured=AddViewportClip(block,dt,st,vp,center,scale,say);if(originalClips!=null)originalClips.Add(btr.Name,captured);say("VP CLIP CAPTURE "+layoutName+" | "+btr.Name+" | points="+captured.Length);'
$helpers=@'
  static void SetExactClip(BlockReference br,Transaction tr,Point2d[] points){
   if(points==null||points.Length<2||points.Any(p=>double.IsNaN(p.X)||double.IsNaN(p.Y)||double.IsInfinity(p.X)||double.IsInfinity(p.Y)))
    throw new System.Exception("Invalid recorded viewport boundary");
   if(!br.IsWriteEnabled)br.UpgradeOpen();
   if(br.ExtensionDictionary.IsNull)br.CreateExtensionDictionary();
   var ext=(DBDictionary)tr.GetObject(br.ExtensionDictionary,OpenMode.ForWrite);
   DBDictionary filters;
   if(ext.Contains("ACAD_FILTER"))filters=tr.GetObject(ext.GetAt("ACAD_FILTER"),OpenMode.ForWrite) as DBDictionary;
   else{
    filters=new DBDictionary();
    ext.SetAt("ACAD_FILTER",filters);tr.AddNewlyCreatedDBObject(filters,true);
   }
   if(filters==null)throw new System.Exception("Invalid ACAD_FILTER dictionary");
   // Keep the owned SpatialFilter with its BlockReference through WBLOCK cloning.
   ext.TreatElementsAsHard=true;filters.TreatElementsAsHard=true;
   if(filters.Contains("SPATIAL")){
    var old=tr.GetObject(filters.GetAt("SPATIAL"),OpenMode.ForWrite);
    filters.Remove("SPATIAL");old.Erase();
   }
   var collection=new Point2dCollection();
   foreach(var p in points)collection.Add(p);
   var filter=new Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilter();
   filter.Definition=new Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilterDefinition(collection,Vector3d.ZAxis,0,0,0,true);
   filters.SetAt("SPATIAL",filter);tr.AddNewlyCreatedDBObject(filter,true);
  }
  static bool SameClipPoints(Point2d[] expected,Point2d[] actual){
   if(expected.Length!=actual.Length||expected.Length<2)return false;
   double span=Math.Max(expected.Max(p=>p.X)-expected.Min(p=>p.X),expected.Max(p=>p.Y)-expected.Min(p=>p.Y));
   double tol=Math.Max(1e-6,span*1e-9);
   Func<Point2d,Point2d,bool> equal=(a,b)=>Math.Abs(a.X-b.X)<=tol&&Math.Abs(a.Y-b.Y)<=tol;
   for(int offset=0;offset<actual.Length;offset++){
    bool direct=true,reverse=true;
    for(int i=0;i<expected.Length;i++){
     direct&=equal(expected[i],actual[(offset+i)%actual.Length]);
     reverse&=equal(expected[i],actual[(offset-i+actual.Length)%actual.Length]);
    }
    if(direct||reverse)return true;
   }
   return false;
  }
  static void VerifyExactClip(BlockReference br,Transaction tr,Point2d[] expected){
   var filter=ReadSheetClip(br,tr);
   if(filter==null||!filter.Definition.Enabled||filter.Inverted||!SameClipPoints(expected,filter.Definition.GetPoints().Cast<Point2d>().ToArray()))
    throw new System.Exception("Viewport boundary missing or changed | "+br.Handle);
  }
  static void RestoreViewportClips(Database src,Transaction st,Database target,Transaction dt,IdMapping map,ObjectId owner,Dictionary<string,Point2d[]> captured,Dictionary<string,Point2d[]> finalClips,HashSet<string> restored,Action<string> say){
   var bt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);
   var ms=(BlockTableRecord)st.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
   // Use source model-space references and IdMapping, not destination block
   // names (MangleName may rename them), nor geometric extents of unclipped content.
   var mappings=new Dictionary<ObjectId,ObjectId>();
   foreach(IdPair pair in map)if(pair.IsCloned&&!pair.Key.IsNull&&!pair.Value.IsNull)mappings[pair.Key]=pair.Value;
   foreach(ObjectId id in ms){
    var original=st.GetObject(id,OpenMode.ForRead) as BlockReference;if(original==null)continue;
    var sourceDef=(BlockTableRecord)st.GetObject(original.BlockTableRecord,OpenMode.ForRead);
    if(!sourceDef.Name.StartsWith("CSE_VP_",StringComparison.OrdinalIgnoreCase))continue;
    Point2d[] points;
    if(captured==null||!captured.TryGetValue(sourceDef.Name,out points))throw new System.Exception("No original viewport clip record | "+sourceDef.Name);
    ObjectId destination;
    if(!mappings.TryGetValue(id,out destination))throw new System.Exception("Viewport clone mapping missing | "+sourceDef.Name);
    var br=dt.GetObject(destination,OpenMode.ForRead) as BlockReference;
    if(br==null||!br.OwnerId.Equals(owner))throw new System.Exception("Viewport clone owner mismatch | "+sourceDef.Name);
    var a=original.BlockTransform.ToArray();var b=br.BlockTransform.ToArray();
    if(a.Length!=b.Length||a.Zip(b,(x,y)=>Math.Abs(x-y)>Math.Max(1e-8,Math.Abs(x)*1e-10)).Any(x=>x))
     throw new System.Exception("Viewport clone transform changed | "+sourceDef.Name);
    // Always rebuild the generated filter in the destination DB, even when
    // the clone appears to carry it. Never alter any user's pre-existing XCLIP.
    SetExactClip(br,dt,points);VerifyExactClip(br,dt,points);
    if(!restored.Add(sourceDef.Name))throw new System.Exception("Viewport record duplicated | "+sourceDef.Name);
    finalClips.Add(br.Handle.ToString(),points);
    say("VP CLIP RESTORED "+sourceDef.Name+" | "+original.Handle+" -> "+br.Handle+" | points="+points.Length);
   }
  }
  static void VerifyFinalViewportClips(Database db,Dictionary<string,Point2d[]> expected,Action<string> say){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var checkedHandles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(ObjectId id in ms){
     var wrapper=tr.GetObject(id,OpenMode.ForRead) as BlockReference;
     if(wrapper==null)throw new System.Exception("Unexpected ungrouped sheet");
     var def=(BlockTableRecord)tr.GetObject(wrapper.BlockTableRecord,OpenMode.ForRead);
     foreach(ObjectId childId in def){
      var child=tr.GetObject(childId,OpenMode.ForRead) as BlockReference;if(child==null)continue;
      var key=child.Handle.ToString();Point2d[] points;
      if(!expected.TryGetValue(key,out points))continue;
      VerifyExactClip(child,tr,points);
      if(!checkedHandles.Add(key))throw new System.Exception("Duplicate viewport handle "+key);
     }
    }
    if(checkedHandles.Count!=expected.Count)throw new System.Exception("Viewport reopen count mismatch: "+checkedHandles.Count+" / "+expected.Count);
   }
   say("VP CLIP REOPEN VERIFIED | "+expected.Count);
  }
'@
$m=One $m '  static void ProtectMergedSheets(Database db,FrameGrid grid,Action<string> say){' ($helpers+[Environment]::NewLine+'  static void ProtectMergedSheets(Database db,FrameGrid grid,Action<string> say){')
$m=One $m 'Dictionary<string,Extents3d> paperEnvelopes=null){' 'Dictionary<string,Extents3d> paperEnvelopes=null,Dictionary<string,Point2d[]> originalClips=null){'
$m=One $m 'var grid=new FrameGrid(frameList.ToArray(),columns,gap,envelopeList.ToArray());' 'var grid=new FrameGrid(frameList.ToArray(),columns,gap,envelopeList.ToArray());var finalClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);var restored=new HashSet<string>(StringComparer.OrdinalIgnoreCase);'
$m=One $m 'InDb(target,()=>RepairRasterMap(src,target,st,dt,cloneMap,say));' 'InDb(target,()=>{RepairRasterMap(src,target,st,dt,cloneMap,say);RestoreViewportClips(src,st,target,dt,cloneMap,bid,originalClips,finalClips,restored,say);});'
$m=One $m 'InDb(target,()=>ProtectMergedSheets(target,grid,say));target.SaveAs(path,version);' 'if(originalClips!=null&&restored.Count!=originalClips.Count)throw new System.Exception("Captured viewport count mismatch: "+restored.Count+" / "+originalClips.Count);InDb(target,()=>{ProtectMergedSheets(target,grid,say);VerifyFinalViewportClips(target,finalClips,say);});target.SaveAs(path,version);'
$m=One $m 'using(var gridCheck=Open(path))VerifyGridPlacement(gridCheck,grid,say);' 'using(var gridCheck=Open(path)){VerifyGridPlacement(gridCheck,grid,say);VerifyFinalViewportClips(gridCheck,finalClips,say);}'
# Runtime probe exercises the exact production clone path with real projected
# viewport references; deliberately delete one source filter to force recovery.
$m=One $m 'FlattenProjected(layoutTests[1].FinalDwg,layoutTests[1].Layout,projected,DwgVersion.AC1032,report);' 'var fixtureClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);FlattenProjected(layoutTests[1].FinalDwg,layoutTests[1].Layout,projected,DwgVersion.AC1032,report,fixtureClips);'
$anchor='throw new System.Exception("Projected fixture transform incorrect: "+projectedBlock.Position+" | "+projectedBlock.ScaleFactors);'
$extra=@'
    }
    // Simulate the reported loss of ACAD_FILTER at a DWG stage.
    using(var broken=Open(projected)){
     InDb(broken,()=>{using(var tr=broken.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(broken.BlockTableId,OpenMode.ForRead);
      var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
      var br=ms.Cast<ObjectId>().Select(id=>tr.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>().Single();
      var clip=ReadSheetClip(br,tr);
      if(clip!=null){
       var dict=(DBDictionary)tr.GetObject(clip.OwnerId,OpenMode.ForWrite);
       clip.UpgradeOpen();dict.Remove("SPATIAL");clip.Erase();
      }
      tr.Commit();
     }});
     string damaged=Path.Combine(folder,"Fdamaged.dwg");
     broken.SaveAs(damaged,DwgVersion.AC1032);
    }
    string second=Path.Combine(folder,"Fprojected2.dwg");
    FlattenProjected(layoutTests[2].FinalDwg,layoutTests[2].Layout,second,DwgVersion.AC1032,report,fixtureClips);
    var mergedClips=Path.Combine(folder,"Mclip-recovery.dwg");
    var damagedPath=Path.Combine(folder,"Fdamaged.dwg");
    var probeFrames=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);
    var probeEnvelopes=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);
    Extents3d pe;
    probeFrames.Add(damagedPath,ReadPaperFrame(layoutTests[1].FinalDwg,layoutTests[1].Layout,report,out pe));probeEnvelopes.Add(damagedPath,pe);
    probeFrames.Add(second,ReadPaperFrame(layoutTests[2].FinalDwg,layoutTests[2].Layout,report,out pe));probeEnvelopes.Add(second,pe);
    MergeFlattened(new List<SheetItem>{new SheetItem{Number="CLIP-RECOVERY",FinalDwg=damagedPath},new SheetItem{Number="CLIP-SECOND",FinalDwg=second}},mergedClips,DwgVersion.AC1032,2,10,report,probeFrames,probeEnvelopes,fixtureClips);
    report("PASS: projected viewport clip rebuilt after deliberate loss; merged DWG reopened.");
    {
'@
# Existing closing brace after anchor closes a newly introduced empty scope.
$m=One $m $anchor ($anchor+[Environment]::NewLine+$extra)
Write-Source 'Cad\ModelMerge.cs' $m
Write-Host 'V2.7.3: capture viewport polygon before saving, restore via IdMapping on clone, validate exact vertices and reopen, regression with deliberately missing clip.'
