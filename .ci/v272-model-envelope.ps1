param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.2 source mismatch: $a"};return $s.Replace($a,$b)}
function Read-Source([string]$p){[IO.File]::ReadAllText((Join-Path $CadExportRoot $p),$utf8)}
function Write-Source([string]$p,[string]$s){[IO.File]::WriteAllText((Join-Path $CadExportRoot $p),$s,$utf8)}
$p=Read-Source 'Cad\Processor.cs'
$p=One $p 'var sheetFrames=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);' 'var sheetFrames=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);var sheetEnvelopes=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);'
$p=One $p 'sheetFrames.Add(flat,ReadPaperFrame(s.FinalDwg,s.Layout,Say));' 'Extents3d envelope;sheetFrames.Add(flat,ReadPaperFrame(s.FinalDwg,s.Layout,Say,out envelope));sheetEnvelopes.Add(flat,envelope);'
$p=One $p 'MergeFlattened(success,merged,v,j.Columns,j.Gap,Say,sheetFrames);' 'MergeFlattened(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes);'
Write-Source 'Cad\Processor.cs' $p
$m=Read-Source 'Cad\ModelMerge.cs'
$m=One $m 'static Extents3d ReadPaperFrame(string path,string layoutName,Action<string> say){' 'static Extents3d ReadPaperFrame(string path,string layoutName,Action<string> say,out Extents3d envelope){'
$old=@'
    var frame=FindPaperRectangle(p,tr);
    if(frame.HasValue&&ValidFrame(frame.Value)){say("SHEET FRAME RECT "+layoutName+" | "+frame.Value);return frame.Value;}
    // Fallback is paper-only geometry (never the unbounded model projection).
    frame=PaperContentBounds(p,tr);
    if(frame.HasValue&&ValidFrame(frame.Value)){say("SHEET FRAME PAPER FALLBACK "+layoutName+" | "+frame.Value);return frame.Value;}
    throw new System.Exception("Cannot establish paper frame for "+layoutName);
'@
$new=@'
    var frame=FindPaperRectangle(p,tr);
    bool rectangle=frame.HasValue&&ValidFrame(frame.Value);
    if(!rectangle)frame=PaperContentBounds(p,tr);
    if(!frame.HasValue||!ValidFrame(frame.Value))throw new System.Exception("Cannot establish paper frame for "+layoutName);
    envelope=frame.Value;
    // Preserve actual paper annotations even if they extend beyond the title frame.
    // Do not use full extents of the projected model; use each actual viewport footprint.
    foreach(ObjectId id in p){
     var e=tr.GetObject(id,OpenMode.ForRead) as Entity;
     if(e==null||e is Viewport||!e.Visible)continue;
     try{envelope.AddExtents(e.GeometricExtents);}
     catch(Autodesk.AutoCAD.Runtime.Exception ex){throw new System.Exception("Cannot bound paper entity "+layoutName+" | "+e.Handle+" | "+e.GetType().Name,ex);}
    }
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var vpIds=VisibleViewportIds(l,p,tr,EntityBounds(ms,tr),say);
    foreach(ObjectId id in vpIds){
     var vp=(Viewport)tr.GetObject(id,OpenMode.ForRead);
     if(vp.Width<=0||vp.Height<=0)throw new System.Exception("Invalid viewport footprint "+layoutName);
     var q=vp.CenterPoint;
     envelope.AddExtents(new Extents3d(new Point3d(q.X-vp.Width/2,q.Y-vp.Height/2,0),new Point3d(q.X+vp.Width/2,q.Y+vp.Height/2,0)));
    }
    if(!ValidFrame(envelope))throw new System.Exception("Invalid content envelope "+layoutName);
    say((rectangle?"SHEET FRAME RECT ":"SHEET FRAME PAPER FALLBACK ")+layoutName+" | "+frame.Value);
    say("SHEET CONTENT ENVELOPE "+layoutName+" | "+envelope);
    return frame.Value;
'@
# Normalize here-string newlines to the actual source style for precise anchor matching.
$m=One $m $old $new
$m=One $m 'public double[] X,Y;public Extents3d[] Frames;' 'public double[] X,Y;public Extents3d[] Frames,Envelopes;'
$m=One $m 'public FrameGrid(Extents3d[] frames,int columns,double gap){' 'public FrameGrid(Extents3d[] frames,int columns,double gap,Extents3d[] envelopes=null){'
$old=@'
    Frames=frames;
    int nc=Math.Min(columns,frames.Length),nr=(frames.Length-1)/columns+1;
    var cw=new double[nc];var rh=new double[nr];X=new double[frames.Length];Y=new double[frames.Length];
    for(int i=0;i<frames.Length;i++){
     var f=frames[i];if(!ValidFrame(f))throw new System.Exception("Invalid sheet frame "+(i+1));
     cw[i%columns]=Math.Max(cw[i%columns],f.MaxPoint.X-f.MinPoint.X);
     rh[i/columns]=Math.Max(rh[i/columns],f.MaxPoint.Y-f.MinPoint.Y);
    }
    var cx=new double[nc];var ry=new double[nr];
    for(int i=1;i<nc;i++)cx[i]=cx[i-1]+cw[i-1]+gap;
    for(int i=1;i<nr;i++)ry[i]=ry[i-1]-rh[i-1]-gap;
    for(int i=0;i<frames.Length;i++){X[i]=cx[i%columns];Y[i]=ry[i/columns];}
'@
$new=@'
    Frames=frames;Envelopes=envelopes??frames;
    if(Envelopes.Length!=frames.Length)throw new System.Exception("Envelope count mismatch");
    int nc=Math.Min(columns,frames.Length),nr=(frames.Length-1)/columns+1;
    var left=new double[nc];var right=new double[nc];var top=new double[nr];var bottom=new double[nr];X=new double[frames.Length];Y=new double[frames.Length];
    for(int i=0;i<frames.Length;i++){
     var f=frames[i];var e=Envelopes[i];if(!ValidFrame(f)||!ValidFrame(e))throw new System.Exception("Invalid sheet frame/envelope "+(i+1));
     int col=i%columns,row=i/columns;
     left[col]=Math.Max(left[col],f.MinPoint.X-e.MinPoint.X);
     right[col]=Math.Max(right[col],Math.Max(f.MaxPoint.X,e.MaxPoint.X)-f.MinPoint.X);
     top[row]=Math.Max(top[row],e.MaxPoint.Y-f.MaxPoint.Y);
     bottom[row]=Math.Max(bottom[row],f.MaxPoint.Y-Math.Min(f.MinPoint.Y,e.MinPoint.Y));
    }
    var cx=new double[nc];var ry=new double[nr];
    for(int i=1;i<nc;i++)cx[i]=cx[i-1]+right[i-1]+gap+left[i];
    for(int i=1;i<nr;i++)ry[i]=ry[i-1]-bottom[i-1]-gap-top[i];
    for(int i=0;i<frames.Length;i++){X[i]=cx[i%columns];Y[i]=ry[i/columns];}
    for(int i=0;i<frames.Length;i++)for(int j=0;j<i;j++){
     var a=Envelopes[i];var b=Envelopes[j];var u=Insert(i);var v=Insert(j);
     double dx=Math.Min(a.MaxPoint.X+u.X,b.MaxPoint.X+v.X)-Math.Max(a.MinPoint.X+u.X,b.MinPoint.X+v.X);
     double dy=Math.Min(a.MaxPoint.Y+u.Y,b.MaxPoint.Y+v.Y)-Math.Max(a.MinPoint.Y+u.Y,b.MinPoint.Y+v.Y);
     if(dx>1e-6&&dy>1e-6)throw new System.Exception("Content envelope overlap: "+(j+1)+" / "+(i+1));
    }
'@
$m=One $m $old $new
$m=One $m 'Dictionary<string,Extents3d> paperFrames=null){' 'Dictionary<string,Extents3d> paperFrames=null,Dictionary<string,Extents3d> paperEnvelopes=null){'
$m=One $m 'var grid=new FrameGrid(frameList.ToArray(),columns,gap);' @'
var envelopeList=new List<Extents3d>();
   for(int i=0;i<flats.Count;i++){
    Extents3d e;
    if(paperEnvelopes!=null){if(!paperEnvelopes.TryGetValue(flats[i],out e))throw new System.Exception("Missing paper content envelope "+flats[i]);}
    else e=frameList[i]; // direct synthetic fixture; no paper viewport projection
    envelopeList.Add(e);
   }
   var grid=new FrameGrid(frameList.ToArray(),columns,gap,envelopeList.ToArray());
'@
$helpers=@'
  static void AddSheetEnvelopeClip(BlockReference block,Transaction tr,Point3d center,double width,double height){
   // The clip coordinates belong to the unscaled sheet wrapper definition.
   var points=new Point2dCollection();
   points.Add(new Point2d(center.X-width/2,center.Y-height/2));
   points.Add(new Point2d(center.X+width/2,center.Y+height/2));
   var filter=new Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilter();
   filter.Definition=new Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilterDefinition(points,Vector3d.ZAxis,0,0,0,true);
   block.CreateExtensionDictionary();
   var ext=(DBDictionary)tr.GetObject(block.ExtensionDictionary,OpenMode.ForWrite);
   var dictionary=new DBDictionary();ext.SetAt("ACAD_FILTER",dictionary);tr.AddNewlyCreatedDBObject(dictionary,true);
   dictionary.SetAt("SPATIAL",filter);tr.AddNewlyCreatedDBObject(filter,true);
  }
  static Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilter ReadSheetClip(BlockReference br,Transaction tr){
   if(br.ExtensionDictionary.IsNull)return null;
   var ext=(DBDictionary)tr.GetObject(br.ExtensionDictionary,OpenMode.ForRead);
   if(!ext.Contains("ACAD_FILTER"))return null;
   var filters=(DBDictionary)tr.GetObject(ext.GetAt("ACAD_FILTER"),OpenMode.ForRead);
   if(!filters.Contains("SPATIAL"))return null;
   return tr.GetObject(filters.GetAt("SPATIAL"),OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Filters.SpatialFilter;
  }
  static void ProtectMergedSheets(Database db,FrameGrid grid,Action<string> say){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var map=new Dictionary<string,BlockReference>(StringComparer.OrdinalIgnoreCase);
    foreach(ObjectId id in ms){
     var br=tr.GetObject(id,OpenMode.ForRead) as BlockReference;
     if(br==null)throw new System.Exception("Unexpected ungrouped sheet before clip");
     var def=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
     map.Add(def.Name,br);
    }
    for(int i=0;i<grid.Frames.Length;i++){
     var br=map["CSE_SHEET_"+(i+1).ToString("D4")];
     var e=grid.Envelopes[i];var f=grid.Frames[i];
     // Verify every generated viewport block is still clipped after cloning.
     var def=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
     foreach(ObjectId id in def){
      var child=tr.GetObject(id,OpenMode.ForRead) as BlockReference;if(child==null)continue;
      var childDef=(BlockTableRecord)tr.GetObject(child.BlockTableRecord,OpenMode.ForRead);
      if(childDef.Name.IndexOf("CSE_VP_",StringComparison.OrdinalIgnoreCase)<0)continue;
      var inner=ReadSheetClip(child,tr);
      if(inner==null||!inner.Definition.Enabled||inner.Inverted)throw new System.Exception("Projected viewport clip missing: sheet "+(i+1)+" | "+child.Handle);
     }
     if(ReadSheetClip(br,tr)!=null)throw new System.Exception("Unexpected pre-existing sheet clip");
     br.UpgradeOpen();
     // Clip the wrapper to the union of original paper annotations and viewport
     // footprints, not merely the title border. No entities are erased.
     AddSheetEnvelopeClip(br,tr,new Point3d((e.MinPoint.X+e.MaxPoint.X)/2,(e.MinPoint.Y+e.MaxPoint.Y)/2,0),e.MaxPoint.X-e.MinPoint.X,e.MaxPoint.Y-e.MinPoint.Y);
     say("GRID CONTENT GUARD "+(i+1)+" | "+e);
    }
    tr.Commit();
   }
  }
  static void VerifySheetClip(BlockReference br,Transaction tr,Extents3d e){
   var clip=ReadSheetClip(br,tr);
   if(clip==null||!clip.Definition.Enabled||clip.Inverted)throw new System.Exception("Persisted sheet clip missing or disabled");
   var pts=clip.Definition.GetPoints();
   if(pts.Count<2)throw new System.Exception("Persisted sheet clip has no valid boundary");
   double xmin=double.PositiveInfinity,ymin=double.PositiveInfinity,xmax=double.NegativeInfinity,ymax=double.NegativeInfinity;
   foreach(Point2d p in pts){xmin=Math.Min(xmin,p.X);xmax=Math.Max(xmax,p.X);ymin=Math.Min(ymin,p.Y);ymax=Math.Max(ymax,p.Y);}
   double tol=Math.Max(1e-5,Math.Max(e.MaxPoint.X-e.MinPoint.X,e.MaxPoint.Y-e.MinPoint.Y)*1e-8);
   if(Math.Abs(xmin-e.MinPoint.X)>tol||Math.Abs(ymin-e.MinPoint.Y)>tol||Math.Abs(xmax-e.MaxPoint.X)>tol||Math.Abs(ymax-e.MaxPoint.Y)>tol)
    throw new System.Exception("Persisted sheet clip boundary mismatch");
  }
'@
$m=One $m '  static void VerifyGridPlacement(Database db,FrameGrid grid,Action<string> say){' ($helpers+[Environment]::NewLine+'  static void VerifyGridPlacement(Database db,FrameGrid grid,Action<string> say){')
$m=One $m 'var expected=grid.Insert(i);' 'VerifySheetClip(br,tr,grid.Envelopes[i]);var expected=grid.Insert(i);'
$m=One $m 'say("GRID FRAME REOPEN OK | "+grid.Frames.Length);' 'say("GRID FRAME + CONTENT CLIP REOPEN OK | "+grid.Frames.Length);'
# Insert before final Model save only (the anchor is scoped to MergeFlattened).
$start=$m.IndexOf('  static void MergeFlattened(')
if($start -lt 0){throw 'MergeFlattened missing'}
$tail=$m.Substring($start)
$tail=One $tail 'target.SaveAs(path,version);' 'InDb(target,()=>ProtectMergedSheets(target,grid,say));target.SaveAs(path,version);'
$m=$m.Substring(0,$start)+$tail
# Add runtime regression case with deliberate asymmetric overflow on every edge.
$anchor='var frames=Enumerable.Range(0,13).Select(i=>new Extents3d(new Point3d(100*i,-30*i,0),new Point3d(100*i+420+(i%3)*100,-30*i+297+(i%4)*40,0))).ToArray();'
$extra=@'
    var expanded=frames.Select((f,i)=>new Extents3d(new Point3d(f.MinPoint.X-75-i*2,f.MinPoint.Y-90-i*3,0),new Point3d(f.MaxPoint.X+100+i*5,f.MaxPoint.Y+60+i*4,0))).ToArray();
    foreach(int n in new[]{1,2,5,6,10,20}){
     var eg=new FrameGrid(frames,n,25,expanded);
     for(int i=0;i<frames.Length;i++){
      if(i>=n&&eg.X[i]!=eg.X[i-n])throw new System.Exception("Envelope frame column regression");
      if(i%n>0&&eg.Y[i]!=eg.Y[i-1])throw new System.Exception("Envelope frame row regression");
      for(int j=0;j<i;j++){
       var a=expanded[i];var b=expanded[j];var u=eg.Insert(i);var v=eg.Insert(j);
       double dx=Math.Min(a.MaxPoint.X+u.X,b.MaxPoint.X+v.X)-Math.Max(a.MinPoint.X+u.X,b.MinPoint.X+v.X);
       double dy=Math.Min(a.MaxPoint.Y+u.Y,b.MaxPoint.Y+v.Y)-Math.Max(a.MinPoint.Y+u.Y,b.MinPoint.Y+v.Y);
       if(dx>1e-6&&dy>1e-6)throw new System.Exception("Envelope regression overlap");
      }
     }
    }
'@
$m=One $m $anchor ($anchor+[Environment]::NewLine+$extra)
Write-Source 'Cad\ModelMerge.cs' $m
Write-Host 'V2.7.2 Model C: original frame alignment, asymmetric content envelopes, wrapper clip, save/reopen clip validation.'
