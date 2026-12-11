using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadSheetExport {
 public partial class Processor {
  const string NativeABLayerPrefix="AP_CSE_B_";
  sealed class NativeView {
   public Viewport Vp;
   public double PaperMmPerModelUnit;
   public HashSet<ObjectId> Frozen;
  }
  static double PaperMmPerUnit(Layout l){
   // Revit normally writes millimetre paper coordinates. The viewport
   // scale maps model coordinates to paper coordinates; inches need 25.4.
   return string.Equals(l.PlotPaperUnits.ToString(),"Inches",StringComparison.OrdinalIgnoreCase)?25.4:1.0;
  }
  static double NativeDimScale(Dimension d,List<NativeView> views,Transaction tr,Action<string> say){
   Extents3d ext=EditBounds(d);
   // Use measured definition points, not oversized text extents, for
   // assigning a dimension to its view. A dimension can be shared by
   // several viewports: choose the scale giving the closest source paper
   // text height to the original annotation convention.
   if(d is RotatedDimension r)ext=new Extents3d(r.XLine1Point,r.XLine1Point);
   if(d is RotatedDimension rd)ext.AddPoint(rd.XLine2Point);
   if(d is AlignedDimension ad){ext=new Extents3d(ad.XLine1Point,ad.XLine1Point);ext.AddPoint(ad.XLine2Point);}
   if(d is RadialDimension rad){ext=new Extents3d(rad.Center,rad.Center);ext.AddPoint(rad.ChordPoint);}
   var candidates=views.Where(v=>IsTop2D(v.Vp)&&IntersectsView(v.Vp,ext)&&!v.Frozen.Contains(d.LayerId)).ToList();
   if(candidates.Count==0)return 0;
   var scales=candidates.Select(v=>v.PaperMmPerModelUnit).Distinct().OrderBy(x=>x).ToArray();
   if(scales.Length==1)return scales[0];
   double text=d.Dimtxt;
   using(var style=d.GetDimstyleData()){
    if(!style.Dimtxsty.IsNull){
     var font=tr.GetObject(style.Dimtxsty,OpenMode.ForRead) as TextStyleTableRecord;
     if(font!=null&&font.TextSize>0)text=font.TextSize;
    }
   }
   double nominal=text*(d.Dimscale>0?d.Dimscale:1);
   double chosen=scales.OrderBy(x=>Math.Abs(Math.Log(Math.Max(1e-12,nominal*x/DefaultPaperDimHeight)))).ThenBy(x=>x).First();
   say("AB DIM MULTIPLE VP SCALES | handle="+d.Handle+" | chosen="+DimNum(chosen)+" | candidates="+string.Join(",",scales.Select(DimNum)));
   return chosen;
  }
  // A/B retain native model coordinates; C retains its existing paper-mm path.
  static bool NativeABBadGlyph(Dimension d,Transaction tr,double paperFactor){
   double glyph=DimGlyphHeight(d,tr)*paperFactor;
   return glyph>MaxPaperDimHeight+1e-6||(d.DimensionText!=" "&&glyph>0&&glyph<MinPaperDimHeight-1e-6);
  }
  static void VerifyNativeABDimAppearance(Dimension d,Transaction tr,double paperFactor){
   double paperText=d.Dimtxt*d.Dimscale*paperFactor;
   if(d.Annotative==AnnotativeStates.True||!DimNear(d.Dimscale,1)||!PaperDimHeightOK(paperText)||NativeABBadGlyph(d,tr,paperFactor))
    throw new System.Exception("AB DIM scale/glyph invalid | "+d.Handle+" | paper="+DimNum(paperText)+" | glyph="+DimNum(DimGlyphHeight(d,tr)*paperFactor));
  }
  static void NormalizeLayoutDimension(Dimension d,Transaction tr,double paperFactor,EditStats stats){
   if(paperFactor<=1e-12||double.IsNaN(paperFactor)||double.IsInfinity(paperFactor))throw new System.Exception("Invalid Layout annotation scale");
   double lfac=d.Dimlfac;double? raw=RawDimLength(d);
   string original=d.DimensionText??"";
   double oldScale=d.Dimscale;
   bool annotative=d.Annotative==AnnotativeStates.True;
   if(annotative||oldScale<=0||double.IsNaN(oldScale)||double.IsInfinity(oldScale))oldScale=1;
   double ht=d.Dimtxt,asz=d.Dimasz,exe=d.Dimexe,exo=d.Dimexo,gap=d.Dimgap,dli=d.Dimdli,cen=d.Dimcen,tick=d.Dimtsz,dle=d.Dimdle;
   NormalizeFixedDimText(d,tr,ref ht);
   double nominal=ht*oldScale*paperFactor;
   bool resize=!PaperDimHeightOK(nominal);
   double wanted=resize?DefaultPaperDimHeight:nominal;
   double graphicFactor=oldScale*paperFactor;
   if(resize&&nominal>1e-12&&!double.IsInfinity(nominal)&&!double.IsNaN(nominal))graphicFactor*=wanted/nominal;
   d.Annotative=AnnotativeStates.False;
   d.Dimscale=1;
   // Materialize each graphic variable in native coordinates in one pass.
   // Do not normalize to paper coordinates then change DIMSCALE again.
   d.Dimtxt=wanted/paperFactor;
   d.Dimtsz=PaperDimAccessory(tick,graphicFactor,wanted,0.25,1.0,0.5,false,true)/paperFactor;
   d.Dimasz=PaperDimAccessory(asz,graphicFactor,wanted,0.25,1.5,0.75,false,true)/paperFactor;
   d.Dimgap=PaperDimAccessory(gap,graphicFactor,wanted,0.1,0.5,0.25,true,true)/paperFactor;
   d.Dimexe=PaperDimAccessory(exe,graphicFactor,wanted,0.15,0.6,0.4,false,true)/paperFactor;
   d.Dimexo=PaperDimAccessory(exo,graphicFactor,wanted,0.15,0.6,0.4,false,true)/paperFactor;
   d.Dimdle=PaperDimAccessory(dle,graphicFactor,wanted,0.15,0.75,0.4,false,true)/paperFactor;
   d.Dimdli=PaperLength(dli,graphicFactor,7.5,30)/paperFactor;
   d.Dimcen=PaperLength(cen,graphicFactor,0,15)/paperFactor;
   ApplyBoldTick(d,tr,wanted/paperFactor);
   d.Dimscale=1;d.Dimlfac=lfac;
   if((d.DimensionText??"")!=original)d.DimensionText=original;
   d.ResetTextDefinedSize();
   d.RecomputeDimensionBlock(true);
   if(NativeABBadGlyph(d,tr,paperFactor)){
    // Only remove inline height formatting if actual text is out of range.
    string corrected=System.Text.RegularExpressions.Regex.Replace(original,@"(?<!\\)\\H[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?[xX]?;","");
    if(corrected!=original)d.DimensionText=corrected;
    d.ResetTextDefinedSize();
    d.RecomputeDimensionBlock(true);
   }
   var after=RawDimLength(d);
   if(!DimNear(d.Dimlfac,lfac)||raw.HasValue&&(!after.HasValue||!DimNear(raw.Value,after.Value)))
    throw new System.Exception("AB DIM changed measurement | "+d.Handle);
   VerifyNativeABDimAppearance(d,tr,paperFactor);
   stats.DimNormalized++;if(resize)stats.DimResized++;
  }
  // TransformBy on a native entity is not a general affine transform.
  // Keep non-uniform, sheared, degenerate and mirrored source INSERTs intact.
  // A uniform parent can be expanded; each nested INSERT is then checked
  // in its new coordinate system before any of its definition is cloned.
  static bool NativeABCanExpandTransform(Matrix3d xf){
   var x=Vector3d.XAxis.TransformBy(xf);
   var y=Vector3d.YAxis.TransformBy(xf);
   var z=Vector3d.ZAxis.TransformBy(xf);
   double a=x.Length,b=y.Length,c=z.Length;
   if(new[]{a,b,c}.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<=1e-12))return false;
   double scale=Math.Max(a,Math.Max(b,c));
   const double tol=1e-9;
   if(Math.Abs(a-b)>tol*scale||Math.Abs(a-c)>tol*scale)return false;
   x=x.GetNormal();y=y.GetNormal();z=z.GetNormal();
   return Math.Abs(x.DotProduct(y))<=tol&&Math.Abs(x.DotProduct(z))<=tol&&
          Math.Abs(y.DotProduct(z))<=tol&&x.CrossProduct(y).DotProduct(z)>0;
  }
  static bool RetainNativeABBlock(BlockReference br,Transaction tr,Action<string> say){
   var b=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
   if(b.IsFromExternalReference||b.IsFromOverlayReference){say("AB RETAIN XREF | "+br.Handle+" | "+b.Name);return true;}
   var clip=ReadSheetClip(br,tr);
   if(clip!=null&&clip.Definition.Enabled){say("AB RETAIN SOURCE XCLIP | "+br.Handle+" | "+b.Name);return true;}
   if(HasAttributes(br,tr)||br.IsDynamicBlock){return true;}
   // MINSERT contains an array of instances, not a single BlockTransform.
   if(br is MInsertBlock){say("AB RETAIN MINSERT | "+br.Handle);return true;}
   if(!NativeABCanExpandTransform(br.BlockTransform)){
    say("AB RETAIN AFFINE BLOCK | "+br.Handle+" | "+b.Name+" | scale="+br.ScaleFactors);
    return true;
   }
   return false;
  }
  static void NativeABEntity(Database db,Transaction tr,BlockTableRecord ms,ObjectId id,List<NativeView> views,EditStats stats,Action<string> say,int depth,bool preserveBlocks=false,Dictionary<string,double> dimFactors=null){
   var e=EditEntity(tr,id,OpenMode.ForWrite);
   if(e==null)throw new System.Exception("Layout model entity missing");
   if(!preserveBlocks&&e is BlockReference br&&!RetainNativeABBlock(br,tr,say)){
    // Keep invisible/off/frozen source content, but never make a hidden
    // wrapper's children visible by expanding it.
    var parentLayer=(LayerTableRecord)tr.GetObject(br.LayerId,OpenMode.ForRead);
    bool frozenInView=views.Any(v=>v.Frozen.Contains(br.LayerId));
    if(depth>=32){
     say("AB RETAIN DEEP BLOCK | "+br.Handle+" | depth="+depth);
    }else if(br.Visible&&!parentLayer.IsOff&&!parentLayer.IsFrozen&&!frozenInView){
     // Never continue in the same database after a failed DeepCloneObjects
     // or TransformBy. The entire candidate is disposable.
     string label=br.Handle.ToString()+" | "+br.Name;
     List<ObjectId> children;
     try{children=ExpandEditBlock(db,tr,ms,br,stats,true);}
     catch(Autodesk.AutoCAD.Runtime.Exception ex){
      throw new System.Exception("AB expansion rejected | "+label+" | "+ex.ErrorStatus,ex);
     }
     foreach(var child in children)NativeABEntity(db,tr,ms,child,views,stats,say,depth+1,false,dimFactors);
     return;
    }else say("AB RETAIN HIDDEN/FROZEN BLOCK | "+br.Handle+" | layer="+br.Layer);
   }
   if(e is Dimension d&&EditVisible(d,tr)){
    double scale=NativeDimScale(d,views,tr,say);
    if(scale>0){
     NormalizeLayoutDimension(d,tr,scale,stats);
     if(dimFactors!=null)dimFactors.Add(d.Handle.ToString(),scale);
    }
    else say("AB DIM SCALE UNRESOLVED | "+d.Handle+" | kept original");
   }
   RepairEditableRaster(e,tr);
   stats.Kept++;stats.Order.Add(id);
  }
  sealed class NativeABInventory {
   public Dictionary<string,string> Model,Paper;
  }
  static Dictionary<string,string> NativeABHandles(IEnumerable<ObjectId> ids,Transaction tr,bool planned=false){
   var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   foreach(var id in ids){
    if(id.IsNull)throw new System.Exception("AB inventory contains null ID");
    if(id.IsErased){if(planned)throw new System.Exception("AB planned entity erased | "+id.Handle);continue;}
    var e=EditEntity(tr,id,OpenMode.ForRead);
    if(e==null)throw new System.Exception("AB inventory contains non-entity | "+id.Handle);
    string h=e.Handle.ToString();
    if(result.ContainsKey(h))throw new System.Exception("AB duplicate entity handle | "+h);
    result.Add(h,e.GetType().FullName);
   }
   return result;
  }
  static void NativeABAssertInventory(Dictionary<string,string> expected,Dictionary<string,string> actual,string stage){
   var missing=expected.Keys.Where(k=>!actual.ContainsKey(k)).ToArray();
   var extra=actual.Keys.Where(k=>!expected.ContainsKey(k)).ToArray();
   var changed=expected.Keys.Where(k=>actual.ContainsKey(k)&&expected[k]!=actual[k]).ToArray();
   if(missing.Length!=0||extra.Length!=0||changed.Length!=0)
    throw new System.Exception("AB inventory mismatch | "+stage+" | expected="+expected.Count+" | actual="+actual.Count+
     " | missing="+missing.Length+" ["+string.Join(",",missing.Take(12))+"] | extra="+extra.Length+" ["+string.Join(",",extra.Take(12))+"] | type changed="+changed.Length+" ["+string.Join(",",changed.Take(12))+"]");
  }
  static NativeABInventory NativeABReadInventory(string path,string layoutName){
   using(var db=Open(path))using(var tr=db.TransactionManager.StartTransaction()){
    var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
    if(!ld.Contains(layoutName))throw new System.Exception("AB Layout not found on reopen | "+layoutName);
    var l=(Layout)tr.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)tr.GetObject(l.BlockTableRecordId,OpenMode.ForRead);
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    return new NativeABInventory{Model=NativeABHandles(ms.Cast<ObjectId>(),tr),Paper=NativeABHandles(paper.Cast<ObjectId>(),tr)};
   }
  }
  static EditStats PrepareNativeABCandidate(string path,string temp,string layoutName,DwgVersion version,NativeABInventory original,bool preserveBlocks,Action<string> say){
   var stats=new EditStats{Sheet=layoutName};
   Dictionary<string,string> expected=null;
   var dimFactors=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
   using(var db=Open(path)){
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
     if(!ld.Contains(layoutName))throw new System.Exception("Layout not found: "+layoutName);
     var layout=(Layout)tr.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
     var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     var views=new List<NativeView>();
     var primary=layout.GetViewports();ObjectId overall=primary.Count>0?primary[0]:ObjectId.Null;
     double unit=PaperMmPerUnit(layout);
     foreach(ObjectId id in paper){
      var vp=tr.GetObject(id,OpenMode.ForRead) as Viewport;
      if(vp!=null&&id!=overall&&vp.Number!=1&&vp.Height>0&&vp.ViewHeight>0)views.Add(new NativeView{Vp=vp,PaperMmPerModelUnit=unit*vp.Height/vp.ViewHeight,Frozen=new HashSet<ObjectId>(vp.GetFrozenLayers().Cast<ObjectId>())});
     }
     foreach(ObjectId id in EditDrawOrder(ms,tr))NativeABEntity(db,tr,ms,id,views,stats,say,0,preserveBlocks,dimFactors);
     expected=NativeABHandles(stats.Order,tr,true);
     NativeABAssertInventory(expected,NativeABHandles(ms.Cast<ObjectId>(),tr),"before save model");
     if(preserveBlocks)NativeABAssertInventory(original.Model,expected,"safe retry original model");
     if(stats.Order.Count>0){
      var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForWrite);
      order.SetRelativeDrawOrder(new ObjectIdCollection(stats.Order.ToArray()));
     }
     foreach(ObjectId id in paper){
      var d=tr.GetObject(id,OpenMode.ForRead) as Dimension;
      if(d!=null){if(!d.IsWriteEnabled)d.UpgradeOpen();NormalizeLayoutDimension(d,tr,unit,stats);dimFactors.Add(d.Handle.ToString(),unit);}
     }
     NativeABAssertInventory(original.Paper,NativeABHandles(paper.Cast<ObjectId>(),tr),"before save paper");
     tr.Commit();
    }});
    db.SaveAs(temp,version);
   }
   var reopened=NativeABReadInventory(temp,layoutName);
   NativeABAssertInventory(expected,reopened.Model,"reopen model");
   NativeABAssertInventory(original.Paper,reopened.Paper,"reopen paper");
   using(var check=Open(temp))using(var tr=check.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(check.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var ld=(DBDictionary)tr.GetObject(check.LayoutDictionaryId,OpenMode.ForRead);
    var layout=(Layout)tr.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
    int checkedDims=0;
    foreach(var id in ms.Cast<ObjectId>().Concat(paper.Cast<ObjectId>())){
     double factor;
     if(id.IsErased||!dimFactors.TryGetValue(id.Handle.ToString(),out factor))continue;
     var d=EditEntity(tr,id,OpenMode.ForRead) as Dimension;
     if(d==null)throw new System.Exception("AB persisted DIM missing | "+id.Handle);
     VerifyNativeABDimAppearance(d,tr,factor);
     checkedDims++;
    }
    if(checkedDims!=dimFactors.Count)throw new System.Exception("AB persisted DIM count mismatch");
    say("AB DIM REOPEN VERIFIED | "+layoutName+" | count="+checkedDims);
   }
   return stats;
  }
  static bool NativeABRecoverable(System.Exception ex){
   // Optional CAD edits/validation may fail; do not hide disk/permission
   // failures or attempt to continue after a fatal CLR exception.
   return ex is Autodesk.AutoCAD.Runtime.Exception||ex.GetType()==typeof(System.Exception)||
    ex is InvalidOperationException||ex is ArgumentException||ex is NotSupportedException;
  }
  static void PrepareEditableLayoutFile(string path,string layoutName,DwgVersion version,Action<string> say,Action<int> testReject=null){
   // Source is the already packed/normalized DWG. Never write to it until
   // a candidate has independently reopened and passed exact ID checks.
   var original=NativeABReadInventory(path,layoutName);
   for(int attempt=0;attempt<2;attempt++){
    bool preserveBlocks=attempt==1;
    string temp=Path.Combine(Path.GetDirectoryName(path),"AB"+Guid.NewGuid().ToString("N").Substring(0,10)+".dwg");
    try{
     EditStats stats;
     try{
      stats=PrepareNativeABCandidate(path,temp,layoutName,version,original,preserveBlocks,say);
      if(testReject!=null)testReject(attempt);
     }catch(System.Exception ex) when(NativeABRecoverable(ex)){
      say("AB CANDIDATE DISCARDED | "+layoutName+" | attempt="+(attempt+1)+" | "+ex);
      continue;
     }
     // Publication errors are not caught by the optional-edit fallback.
     File.Replace(temp,path,null);
     if(preserveBlocks)say("AB SAFE SOURCE | "+layoutName+" | retained original model blocks; direct DIM normalization only");
     say("AB EDITABLE SOURCE | "+layoutName+" | direct model="+stats.Order.Count+" | expanded="+stats.Expanded+" | normalized dims="+stats.DimNormalized);
     return;
    }finally{if(File.Exists(temp))File.Delete(temp);}
   }
   // Both candidates were rejected. The source file was never replaced.
   // Check it again, keep it unchanged and allow normal link/export checks.
   var verified=NativeABReadInventory(path,layoutName);
   NativeABAssertInventory(original.Model,verified.Model,"original fallback model");
   NativeABAssertInventory(original.Paper,verified.Paper,"original fallback paper");
   say("AB SAFE SOURCE | "+layoutName+" | packed normalized DWG kept unchanged; optional editable conversion skipped");
  }
  sealed class NativeABGroup {
   public string Name;
   public readonly Dictionary<ObjectId,ObjectId> Layers=new Dictionary<ObjectId,ObjectId>();
   public readonly List<ObjectId> Order=new List<ObjectId>();
  }
  static ObjectId NativeABLayer(Database db,Transaction tr,ObjectId oldId,int sheet){
   var lt=(LayerTable)tr.GetObject(db.LayerTableId,OpenMode.ForRead);
   var old=(LayerTableRecord)tr.GetObject(oldId,OpenMode.ForRead);
   // Keep human-readable original layer names as suffixes, but ensure
   // unique sheet ownership including shared layer 0 / Defpoints.
   string suffix=old.Name;
   if(suffix.Length>110)suffix=suffix.Substring(0,110);
   string name=NativeABLayerPrefix+sheet.ToString("D5")+"_"+old.Handle+"_"+suffix;
   if(lt.Has(name))throw new System.Exception("Native Layout isolation layer already exists "+name);
   if(!lt.IsWriteEnabled)lt.UpgradeOpen();
   // AutoCAD 2021 requires a resident LayerTableRecord for Transparency
   // (and other database-dependent properties). Register first, then copy.
   var layer=new LayerTableRecord{Name=name};
   var id=lt.Add(layer);
   tr.AddNewlyCreatedDBObject(layer,true);
   if(id.IsNull||layer.Database==null)throw new System.Exception("AB B layer registration failed | "+name);
   layer.Color=old.Color;
   layer.LinetypeObjectId=old.LinetypeObjectId;
   layer.LineWeight=old.LineWeight;
   layer.IsPlottable=old.IsPlottable;
   layer.Transparency=old.Transparency;
   layer.IsOff=old.IsOff;
   layer.Description=old.Description;
   if(!old.PlotStyleNameId.IsNull)layer.PlotStyleNameId=old.PlotStyleNameId;
   layer.IsFrozen=old.IsFrozen;layer.IsLocked=old.IsLocked;
   // Do not silently ignore opacity or plotting properties to pass preflight.
   if(!layer.Transparency.Equals(old.Transparency)||layer.LinetypeObjectId!=old.LinetypeObjectId||
      layer.LineWeight!=old.LineWeight||layer.IsPlottable!=old.IsPlottable||
      layer.IsOff!=old.IsOff||layer.IsFrozen!=old.IsFrozen||layer.IsLocked!=old.IsLocked)
    throw new System.Exception("AB B layer property copy mismatch | "+name);
   return id;
  }
  static void CopyNativeABViewportOverrides(LayerTableRecord old,LayerTableRecord layer,ObjectId vp){
   if(!old.HasViewportOverrides(vp))return;
   var a=old.GetViewportOverrides(vp);var b=layer.GetViewportOverrides(vp);
   if(a.IsColorOverridden)b.Color=a.Color;
   if(a.IsLinetypeOverridden)b.LinetypeObjectId=a.LinetypeObjectId;
   if(a.IsLineWeightOverridden)b.LineWeight=a.LineWeight;
   if(a.IsTransparencyOverridden)b.Transparency=a.Transparency;
   if(a.IsPlotStyleOverridden)b.PlotStyleNameId=a.PlotStyleNameId;
  }
  static void ExpandNativeLayoutMerge(Database db,List<LayerAndLayout> parts,Action<string> say){
   var groups=new List<NativeABGroup>();
   // Existing Mode B has already built real layout tabs and restored
   // source viewport cameras/frozen layers. Expand its synthetic wrappers
   // after that, and replace wrapper-layer isolation by entity-layer isolation.
   InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
    var owners=new Dictionary<ObjectId,BlockReference>();
    foreach(ObjectId id in ms){
     var br=tr.GetObject(id,OpenMode.ForWrite) as BlockReference;
     if(br==null||owners.ContainsKey(br.LayerId))throw new System.Exception("Unexpected Mode B isolation wrapper");
     owners.Add(br.LayerId,br);
    }
    for(int i=0;i<parts.Count;i++){
     var l=(Layout)tr.GetObject(parts[i].Layout,OpenMode.ForRead);
     var g=new NativeABGroup{Name=l.LayoutName};groups.Add(g);
     BlockReference wrapper;
     if(!owners.TryGetValue(parts[i].Layer,out wrapper))continue; // paper-only
     owners.Remove(parts[i].Layer);
     var stats=new EditStats();
     foreach(var id in ExpandEditBlock(db,tr,ms,wrapper,stats,true)){
      var e=EditEntity(tr,id,OpenMode.ForWrite);
      ObjectId layerId,oldId=e.LayerId;
      if(!g.Layers.TryGetValue(oldId,out layerId)){layerId=NativeABLayer(db,tr,oldId,i+1);g.Layers.Add(oldId,layerId);}
      e.LayerId=layerId;g.Order.Add(id);
     }
     say("AB B DIRECT MODEL "+(i+1)+"/"+parts.Count+" | "+g.Name+" | entities="+g.Order.Count+" | layers="+g.Layers.Count+" | registered layer properties verified");
    }
    if(owners.Count!=0)throw new System.Exception("Unmatched Model B wrapper");
    var desired=groups.SelectMany(g=>g.Order).ToArray();
    if(desired.Length>0){
     var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForWrite);
     order.SetRelativeDrawOrder(new ObjectIdCollection(desired));
    }
    tr.Commit();
   }});
   var all=new HashSet<ObjectId>(groups.SelectMany(g=>g.Layers.Values));
   for(int i=0;i<parts.Count;i++){
    int index=i;var g=groups[i];
    InDb(db,()=>LayoutManager.Current.CurrentLayout=g.Name);
    using(var tr=db.TransactionManager.StartTransaction()){
     foreach(var snapshot in parts[index].ViewportStates){
      var vp=(Viewport)tr.GetObject(snapshot.Id,OpenMode.ForWrite);
      var frozen=new HashSet<ObjectId>(vp.GetFrozenLayers().Cast<ObjectId>());
      var mine=new HashSet<ObjectId>(g.Layers.Values);
      var add=new HashSet<ObjectId>(all.Where(id=>!mine.Contains(id)));
      foreach(var pair in g.Layers){
       if(frozen.Contains(pair.Key))add.Add(pair.Value);
       var old=(LayerTableRecord)tr.GetObject(pair.Key,OpenMode.ForRead);
       var layer=(LayerTableRecord)tr.GetObject(pair.Value,OpenMode.ForWrite);
       CopyNativeABViewportOverrides(old,layer,vp.ObjectId);
      }
      add.ExceptWith(frozen);
      if(add.Count>0){
       bool locked=vp.Locked;vp.Locked=false;
       vp.FreezeLayersInViewport(new ObjectIdCollection(add.ToArray()).GetEnumerator());
       vp.Locked=locked;
      }
      var expected=new HashSet<string>(frozen.Concat(add).Select(x=>x.Handle.ToString()),StringComparer.OrdinalIgnoreCase);
      snapshot.ExpectedFrozenHandles=expected.ToArray();
      snapshot.AssertFrozen(vp);snapshot.Assert(vp,true);
     }
     tr.Commit();
    }
    say("AB B VIEWPORT ISOLATION "+(i+1)+"/"+parts.Count+" | "+g.Name);
   }
  }
  static void VerifyNativeLayoutIsolation(Database db){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var ranges=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);
    foreach(ObjectId id in ms){
     var e=EditEntity(tr,id,OpenMode.ForRead);
     if(e==null||!e.Layer.StartsWith(NativeABLayerPrefix,StringComparison.Ordinal))throw new System.Exception("Model B entity lacks direct sheet layer ownership");
     int pos=e.Layer.IndexOf('_',NativeABLayerPrefix.Length);
     if(pos<0)throw new System.Exception("Invalid Model B sheet layer");
     string group=e.Layer.Substring(0,pos);
     Extents3d current;
     var ex=EditBounds(e);
     if(ranges.TryGetValue(group,out current)){current.AddExtents(ex);ranges[group]=current;}else ranges.Add(group,ex);
    }
    var sorted=ranges.Values.OrderBy(x=>x.MinPoint.X).ToList();
    for(int i=1;i<sorted.Count;i++)if(sorted[i].MinPoint.X<sorted[i-1].MaxPoint.X-1e-6)throw new System.Exception("Direct Model B sheet extents overlap");
   }
  }
  static void NativeABAffineProbe(Action<string> say){
   using(var db=new Database(true,true)){
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForWrite);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     var inner=new BlockTableRecord{Name="AP_AB_AFFINE_INNER",Origin=Point3d.Origin};
     var innerId=bt.Add(inner);tr.AddNewlyCreatedDBObject(inner,true);
     var line=new Line(new Point3d(0,0,0),new Point3d(10,0,0));
     inner.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);
     var circle=new Circle(new Point3d(5,5,0),Vector3d.ZAxis,2);
     inner.AppendEntity(circle);tr.AddNewlyCreatedDBObject(circle,true);
     var outer=new BlockTableRecord{Name="AP_AB_AFFINE_OUTER",Origin=Point3d.Origin};
     var outerId=bt.Add(outer);tr.AddNewlyCreatedDBObject(outer,true);
     var nonuniform=new BlockReference(new Point3d(12,20,0),innerId){ScaleFactors=new Scale3d(2,1,1),Rotation=0.31};
     outer.AppendEntity(nonuniform);tr.AddNewlyCreatedDBObject(nonuniform,true);
     var ordinary=new Line(new Point3d(0,0,0),new Point3d(3,4,0));
     outer.AppendEntity(ordinary);tr.AddNewlyCreatedDBObject(ordinary,true);
     var parent=new BlockReference(new Point3d(100,200,0),outerId);
     var parentId=ms.AppendEntity(parent);tr.AddNewlyCreatedDBObject(parent,true);
     var normal=new BlockReference(new Point3d(300,400,0),innerId);
     var normalId=ms.AppendEntity(normal);tr.AddNewlyCreatedDBObject(normal,true);
     var mirror=new BlockReference(new Point3d(500,600,0),innerId){ScaleFactors=new Scale3d(-1,1,1)};
     var mirrorId=ms.AppendEntity(mirror);tr.AddNewlyCreatedDBObject(mirror,true);
     if(!NativeABCanExpandTransform(parent.BlockTransform)||NativeABCanExpandTransform(nonuniform.BlockTransform)||NativeABCanExpandTransform(mirror.BlockTransform))
      throw new System.Exception("AB affine transform classification fixture failed");
     var stats=new EditStats{Sheet="AB_AFFINE_FIXTURE"};
     var views=new List<NativeView>();
     NativeABEntity(db,tr,ms,parentId,views,stats,say,0);
     NativeABEntity(db,tr,ms,normalId,views,stats,say,0);
     NativeABEntity(db,tr,ms,mirrorId,views,stats,say,0);
     var output=stats.Order.Select(id=>EditEntity(tr,id,OpenMode.ForRead)).ToList();
     var retained=output.OfType<BlockReference>().ToList();
     if(stats.Expanded!=2||output.Count!=5||retained.Count!=2||output.OfType<Line>().Count()!=2||output.OfType<Circle>().Count()!=1)
      throw new System.Exception("AB affine fixture lost or duplicated native geometry");
     var nested=retained.Single(b=>b.ObjectId!=mirrorId);
     if(nested.BlockTableRecord!=innerId||!DimNear(nested.ScaleFactors.X,2)||!DimNear(nested.ScaleFactors.Y,1)||
        !DimNear(nested.Rotation,0.31)||nested.Position.DistanceTo(new Point3d(112,220,0))>1e-6||
        !DimNear(mirror.ScaleFactors.X,-1))
      throw new System.Exception("AB affine retained INSERT transform changed");
     if(ms.Cast<ObjectId>().Count()!=output.Count)throw new System.Exception("AB affine fixture contains duplicate or orphan model geometry");
     tr.Commit();
    }});
   }
   say("PASS: A/B affine nested INSERT, reflected INSERT and ordinary editable sibling fixture");
  }
  static void NativeABRecoveryProbe(Action<string> say){
   string folder=Path.Combine(Path.GetTempPath(),"AP_AB_RECOVERY_"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(folder);
   string path=Path.Combine(folder,"source.dwg"),layoutName=null;
   try{
    using(var db=new Database(true,true)){
     InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
      var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
      foreach(DBDictionaryEntry entry in ld){
       var l=(Layout)tr.GetObject(entry.Value,OpenMode.ForRead);
       if(!l.ModelType){layoutName=l.LayoutName;break;}
      }
      if(layoutName==null)throw new System.Exception("AB recovery fixture missing paper layout");
      var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForWrite);
      var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
      var block=new BlockTableRecord{Name="AP_AB_RECOVERY_BLOCK",Origin=Point3d.Origin};
      var bid=bt.Add(block);tr.AddNewlyCreatedDBObject(block,true);
      var line=new Line(Point3d.Origin,new Point3d(50,10,0));
      block.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);
      var insert=new BlockReference(new Point3d(100,200,0),bid);
      ms.AppendEntity(insert);tr.AddNewlyCreatedDBObject(insert,true);
      tr.Commit();
     }});
     db.SaveAs(path,DwgVersion.AC1032);
    }
    var before=NativeABReadInventory(path,layoutName);
    int calls=0;
    PrepareEditableLayoutFile(path,layoutName,DwgVersion.AC1032,say,n=>{
     calls++;
     if(n==0)throw new System.Exception("TEST injected rejection after editable candidate reopen");
    });
    if(calls!=2)throw new System.Exception("AB safe retry not executed");
    var safe=NativeABReadInventory(path,layoutName);
    NativeABAssertInventory(before.Model,safe.Model,"fixture retained INSERT");
    NativeABAssertInventory(before.Paper,safe.Paper,"fixture retained paper");
    byte[] bytes=File.ReadAllBytes(path);
    calls=0;
    PrepareEditableLayoutFile(path,layoutName,DwgVersion.AC1032,say,n=>{
     calls++;throw new System.Exception("TEST injected rejection of both candidates");
    });
    if(calls!=2||!bytes.SequenceEqual(File.ReadAllBytes(path)))throw new System.Exception("AB original fallback modified source bytes");
    var final=NativeABReadInventory(path,layoutName);
    NativeABAssertInventory(safe.Model,final.Model,"fixture original fallback");
    say("PASS: A/B save-reopen rejection, fresh-database safe retry and byte-identical original fallback");
   }finally{Directory.Delete(folder,true);}
  }
  static void NativeABDimProbe(Action<string> say){
   NativeABAffineProbe(say);
   NativeABRecoveryProbe(say);
   using(var db=new Database(true,true)){
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     foreach(double f in new[]{0.005,0.01,0.02,0.04,0.05,0.1,0.2,1.0,25.4}){
      var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,300,0),"",db.Dimstyle);
      ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
      d.Annotative=AnnotativeStates.False;d.Dimtxt=2.5/f;d.Dimscale=1;d.Dimlfac=1;d.Dimtsz=1.25/f;d.Dimexe=1/f;d.Dimexo=1/f;
      d.RecomputeDimensionBlock(true);
      NormalizeLayoutDimension(d,tr,f,new EditStats());
      if(!DimNear(RawDimLength(d).Value,1000)||!DimNear(d.Dimlfac,1)||!DimNear(d.Dimtxt*d.Dimscale*f,2.5)||
       !DimNear(d.Dimscale,1)||!DimNear(d.Dimasz*d.Dimscale*f,1.25)||!ArrowSignature(d,tr).Contains(BoldTickName))throw new System.Exception("AB native model DIM fixture failed "+f);
      VerifyNativeABDimAppearance(d,tr,f);
      var tiny=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,350,0),"",db.Dimstyle);
      ms.AppendEntity(tiny);tr.AddNewlyCreatedDBObject(tiny,true);
      tiny.Annotative=AnnotativeStates.False;tiny.Dimscale=1;tiny.Dimtxt=0.025/f;tiny.Dimlfac=0.5;
      tiny.Dimtsz=0.0125/f;tiny.Dimexe=0.01/f;tiny.Dimexo=0.01/f;
      tiny.RecomputeDimensionBlock(true);
      NormalizeLayoutDimension(tiny,tr,f,new EditStats());
      if(!DimNear(tiny.Dimscale,1)||!DimNear(tiny.Dimtxt*f,2.5)||!DimNear(tiny.Dimlfac,0.5)||!DimNear(RawDimLength(tiny).Value,1000))
       throw new System.Exception("AB undersized DIM repair fixture failed "+f);
      VerifyNativeABDimAppearance(tiny,tr,f);
     }
     tr.Abort();
    }});
   }
   say("PASS: A/B native model measurement and projected DIM appearance fixtures (9 factors, including undersized text)");
  }
 }
}
