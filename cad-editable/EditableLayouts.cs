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
  static void NormalizeLayoutDimension(Dimension d,Transaction tr,double paperFactor,EditStats stats){
   if(paperFactor<=1e-12||double.IsNaN(paperFactor)||double.IsInfinity(paperFactor))throw new System.Exception("Invalid Layout annotation scale");
   double lfac=d.Dimlfac;double? raw=RawDimLength(d);
   // Reuse C's graphic-size normalization, but leave all definition
   // geometry in original Model/Paper coordinates. First compute effective
   // paper dimensions, then restore inverse viewport scale on DIMSCALE.
   if(d.Annotative!=AnnotativeStates.True)d.Dimscale=(d.Dimscale>0?d.Dimscale:1)*paperFactor;
   NormalizePaperDimension(d,tr,stats);
   d.Dimscale=1/paperFactor;d.Dimlfac=lfac;
   d.RecomputeDimensionBlock(true);
   var after=RawDimLength(d);
   if(!DimNear(d.Dimlfac,lfac)||raw.HasValue&&(!after.HasValue||!DimNear(raw.Value,after.Value))||!PaperDimHeightOK(d.Dimtxt*d.Dimscale*paperFactor))
    throw new System.Exception("Layout DIM definition/appearance changed | "+d.Handle);
   double glyph=DimGlyphHeight(d,tr);
   if(glyph*paperFactor>MaxPaperDimHeight+1e-6)throw new System.Exception("Layout DIM glyph oversized | "+d.Handle);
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
  static bool NativeABScaleRejected(Autodesk.AutoCAD.Runtime.Exception ex){
   return ex.ErrorStatus.ToString().IndexOf("CannotScaleNonUniformly",StringComparison.OrdinalIgnoreCase)>=0;
  }
  static bool TryExpandNativeABBlock(Database db,BlockTableRecord ms,BlockReference br,EditStats stats,Action<string> say,out List<ObjectId> children){
   children=null;
   string label=br.Handle.ToString()+" | "+br.Name;
   ObjectId modelId=ms.ObjectId,blockId=br.ObjectId;
   // A separate nested transaction is essential: DeepCloneObjects may have
   // appended several children before a later TransformBy rejects the scale.
   // Abort only this expansion, including its clones; never erase a source
   // INSERT or continue with partly transformed children.
   try{
    using(var attempt=db.TransactionManager.StartTransaction()){
     var model=(BlockTableRecord)attempt.GetObject(modelId,OpenMode.ForWrite);
     var source=(BlockReference)attempt.GetObject(blockId,OpenMode.ForWrite);
     var local=new EditStats();
     var expanded=ExpandEditBlock(db,attempt,model,source,local,true);
     attempt.Commit();
     children=expanded;stats.Expanded+=local.Expanded;
    }
    return true;
   }catch(Autodesk.AutoCAD.Runtime.Exception ex) when(NativeABScaleRejected(ex)){
    say("AB RETAIN TRANSFORM REJECTED | "+label+" | "+ex.ErrorStatus+" | atomic expansion rolled back");
    return false;
   }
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
  static void NativeABEntity(Database db,Transaction tr,BlockTableRecord ms,ObjectId id,List<NativeView> views,EditStats stats,Action<string> say,int depth){
   var e=EditEntity(tr,id,OpenMode.ForWrite);
   if(e==null)throw new System.Exception("Layout model entity missing");
   if(e is BlockReference br&&!RetainNativeABBlock(br,tr,say)){
    // Keep invisible/off/frozen source content, but never make a hidden
    // wrapper's children visible by expanding it.
    var parentLayer=(LayerTableRecord)tr.GetObject(br.LayerId,OpenMode.ForRead);
    bool frozenInView=views.Any(v=>v.Frozen.Contains(br.LayerId));
    if(depth>=32){
     say("AB RETAIN DEEP BLOCK | "+br.Handle+" | depth="+depth);
    }else if(br.Visible&&!parentLayer.IsOff&&!parentLayer.IsFrozen&&!frozenInView){
     List<ObjectId> children;
     if(TryExpandNativeABBlock(db,ms,br,stats,say,out children)){
      foreach(var child in children)NativeABEntity(db,tr,ms,child,views,stats,say,depth+1);
      return;
     }
     // The failed nested transaction has already rolled back; reacquire
     // the original entity in the owning transaction before retaining it.
     e=EditEntity(tr,id,OpenMode.ForWrite);
     if(e==null||e.IsErased)throw new System.Exception("Native AB rollback lost original block: "+id);
    }else say("AB RETAIN HIDDEN/FROZEN BLOCK | "+br.Handle+" | layer="+br.Layer);
   }
   if(e is Dimension d&&EditVisible(d,tr)){
    double scale=NativeDimScale(d,views,tr,say);
    if(scale>0)NormalizeLayoutDimension(d,tr,scale,stats);
    else say("AB DIM SCALE UNRESOLVED | "+d.Handle+" | kept original");
   }
   RepairEditableRaster(e,tr);
   stats.Kept++;stats.Order.Add(id);
  }
  static void PrepareEditableLayoutFile(string path,string layoutName,DwgVersion version,Action<string> say){
   string temp=Path.Combine(Path.GetDirectoryName(path),"AB"+Guid.NewGuid().ToString("N").Substring(0,10)+".dwg");
   var stats=new EditStats{Sheet=layoutName};
   try{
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
      foreach(ObjectId id in EditDrawOrder(ms,tr))NativeABEntity(db,tr,ms,id,views,stats,say,0);
      if(stats.Order.Count>0){
       var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForWrite);
       order.SetRelativeDrawOrder(new ObjectIdCollection(stats.Order.ToArray()));
      }
      // Paper-space DIM already measures in the source Layout's units.
      // Do not alter plot settings, title blocks or floating viewport entities.
      foreach(ObjectId id in paper){
       var d=tr.GetObject(id,OpenMode.ForRead) as Dimension;
       if(d!=null){if(!d.IsWriteEnabled)d.UpgradeOpen();NormalizeLayoutDimension(d,tr,unit,stats);}
      }
      tr.Commit();
     }});
     db.SaveAs(temp,version);
    }
    using(var check=Open(temp))using(var tr=check.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(check.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
     if(ms.Cast<ObjectId>().Count()!=stats.Order.Count)throw new System.Exception("Editable Layout model count changed on reopen");
     var ld=(DBDictionary)tr.GetObject(check.LayoutDictionaryId,OpenMode.ForRead);
     if(!ld.Contains(layoutName))throw new System.Exception("Editable Layout lost its paper tab");
    }
    File.Replace(temp,path,null);
    say("AB EDITABLE SOURCE | "+layoutName+" | direct model="+stats.Order.Count+" | expanded="+stats.Expanded+" | normalized dims="+stats.DimNormalized);
   }finally{if(File.Exists(temp))File.Delete(temp);}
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
   var layer=new LayerTableRecord{Name=name,Color=old.Color,LinetypeObjectId=old.LinetypeObjectId,LineWeight=old.LineWeight,
    IsPlottable=old.IsPlottable,Transparency=old.Transparency,IsOff=old.IsOff,Description=old.Description};
   if(!old.PlotStyleNameId.IsNull)layer.PlotStyleNameId=old.PlotStyleNameId;
   var id=lt.Add(layer);tr.AddNewlyCreatedDBObject(layer,true);
   layer.IsFrozen=old.IsFrozen;layer.IsLocked=old.IsLocked;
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
     say("AB B DIRECT MODEL "+(i+1)+"/"+parts.Count+" | "+g.Name+" | entities="+g.Order.Count+" | layers="+g.Layers.Count);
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
  static void NativeABDimProbe(Action<string> say){
   NativeABAffineProbe(say);
   using(var db=new Database(true,true)){
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     foreach(double f in new[]{0.01,0.02,0.04,0.05,0.1,1.0}){
      var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,300,0),"",db.Dimstyle);
      ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
      d.Annotative=AnnotativeStates.False;d.Dimtxt=2.5/f;d.Dimscale=1;d.Dimlfac=1;d.Dimtsz=1.25/f;d.Dimexe=1/f;d.Dimexo=1/f;
      d.RecomputeDimensionBlock(true);
      NormalizeLayoutDimension(d,tr,f,new EditStats());
      if(!DimNear(RawDimLength(d).Value,1000)||!DimNear(d.Dimlfac,1)||!DimNear(d.Dimtxt*d.Dimscale*f,2.5)||
       !DimNear(d.Dimasz*d.Dimscale*f,1.25)||!ArrowSignature(d,tr).Contains(BoldTickName))throw new System.Exception("AB native model DIM fixture failed "+f);
     }
     tr.Abort();
    }});
   }
   say("PASS: A/B native model measurement and projected DIM appearance fixtures (6 scales)");
  }
 }
}
