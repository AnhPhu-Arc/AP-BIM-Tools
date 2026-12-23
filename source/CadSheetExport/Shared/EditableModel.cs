using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadSheetExport {
 public partial class Processor {
  // The final DWG contains actual editable Model entities, not sheet or viewport wrappers.
  // Temporary projection filters are not used to determine the physical output boundary.
  sealed class EditBoundary {
   public readonly Point2d[] P;
   public readonly double X0,Y0,X1,Y1,Eps;
   public readonly bool Rectangle;
   public EditBoundary(Point2d[] p,Matrix3d xf){
    if(p==null||p.Length<2)throw new System.Exception("Invalid viewport clip boundary");
    if(p.Length==2){
     double a=Math.Min(p[0].X,p[1].X),b=Math.Min(p[0].Y,p[1].Y),c=Math.Max(p[0].X,p[1].X),d=Math.Max(p[0].Y,p[1].Y);
     p=new[]{new Point2d(a,b),new Point2d(c,b),new Point2d(c,d),new Point2d(a,d)};
    }
    var q=p.Select(x=>new Point3d(x.X,x.Y,0).TransformBy(xf)).Select(x=>new Point2d(x.X,x.Y)).ToList();
    if(q.Count>3&&q[0].GetDistanceTo(q[q.Count-1])<1e-9)q.RemoveAt(q.Count-1);
    P=q.ToArray();X0=P.Min(x=>x.X);Y0=P.Min(x=>x.Y);X1=P.Max(x=>x.X);Y1=P.Max(x=>x.Y);
    Eps=Math.Max(1e-7,Math.Max(X1-X0,Y1-Y0)*1e-9);
    if(P.Length<3||X1-X0<=Eps||Y1-Y0<=Eps)throw new System.Exception("Degenerate viewport clip polygon");
    // Four distinct exact corners in cyclic edge order: never fast-path a
    // bow-tie, concave polygon or near-rectangular but tilted boundary.
    if(P.Length==4){
     var corners=new HashSet<int>();bool axis=true;
     for(int i=0;i<4;i++){
      var a=P[i];var b=P[(i+1)%4];
      bool xlo=a.X==X0,xhi=a.X==X1,ylo=a.Y==Y0,yhi=a.Y==Y1;
      if(!(xlo||xhi)||!(ylo||yhi)){axis=false;break;}
      corners.Add((xhi?1:0)+(yhi?2:0));
      if(!((a.X==b.X)^(a.Y==b.Y)))axis=false;
     }
     Rectangle=axis&&corners.Count==4;
    }
   }
   public bool Inside(double x,double y){
    if(Rectangle)return x>=X0-Eps&&x<=X1+Eps&&y>=Y0-Eps&&y<=Y1+Eps;
    bool hit=false;
    for(int i=0,j=P.Length-1;i<P.Length;j=i++){
     var a=P[j];var b=P[i];double dx=b.X-a.X,dy=b.Y-a.Y,ls=dx*dx+dy*dy;
     if(ls>Eps*Eps){
      double t=((x-a.X)*dx+(y-a.Y)*dy)/ls;
      if(t>=-Eps&&t<=1+Eps&&Math.Abs((x-a.X)*dy-(y-a.Y)*dx)<=Eps*Math.Sqrt(ls))return true;
     }
     if((a.Y>y)!=(b.Y>y)&&x<(b.X-a.X)*(y-a.Y)/(b.Y-a.Y)+a.X)hit=!hit;
    }
    return hit;
   }
   public bool Inside(Point3d p){return Inside(p.X,p.Y);}
   static bool SegmentBox(Point2d a,Point2d b,double x0,double y0,double x1,double y1){
    if(x0>x1||y0>y1)return false;
    double lo=0,hi=1,dx=b.X-a.X,dy=b.Y-a.Y;
    double[] p={-dx,dx,-dy,dy},q={a.X-x0,x1-a.X,a.Y-y0,y1-a.Y};
    for(int i=0;i<4;i++){
     if(Math.Abs(p[i])<1e-15){if(q[i]<0)return false;continue;}
     double t=q[i]/p[i];
     if(p[i]<0)lo=Math.Max(lo,t);else hi=Math.Min(hi,t);
     if(lo>hi)return false;
    }
    return true;
   }
   // -1 outside, 0 boundary crossing/uncertain, 1 certainly within polygon.
   public int Classify(Extents3d e){
    double a=e.MinPoint.X,b=e.MinPoint.Y,c=e.MaxPoint.X,d=e.MaxPoint.Y;
    if(c<X0-Eps||a>X1+Eps||d<Y0-Eps||b>Y1+Eps)return -1;
    if(Rectangle)return a>=X0-Eps&&c<=X1+Eps&&b>=Y0-Eps&&d<=Y1+Eps?1:0;
    var corners=new[]{Inside(a,b),Inside(a,d),Inside(c,b),Inside(c,d)};
    bool edge=false,interior=false;
    for(int i=0;i<P.Length;i++){
     var u=P[i];var v=P[(i+1)%P.Length];
     edge|=SegmentBox(u,v,a-Eps,b-Eps,c+Eps,d+Eps);
     interior|=SegmentBox(u,v,a+Eps,b+Eps,c-Eps,d-Eps);
    }
    if(corners.All(x=>x)&&!interior)return 1;
    if(!corners.Any(x=>x)&&!edge&&!P.Any(x=>x.X>=a-Eps&&x.X<=c+Eps&&x.Y>=b-Eps&&x.Y<=d+Eps))return -1;
    return 0;
   }
  }
  sealed class EditStats {
   public int Kept,Trimmed,Outside,Expanded,DimNormalized,DimResized,NonUniformRetained;
   public double SheetScale=1.0;
   public readonly Dictionary<string,int> NativeBoundary=new Dictionary<string,int>(StringComparer.Ordinal);
   public void Note(Entity e){string k=e.GetType().Name;int n;NativeBoundary.TryGetValue(k,out n);NativeBoundary[k]=n+1;}
   public readonly List<ObjectId> Order=new List<ObjectId>();
   public string Sheet;
   public Action<string> Log;
  }
  sealed class EditRecord {
   public string Handle,Kind;
   public Extents3d Bounds;
   public double? DimRaw;
   public double DimFactor,DimAppearance,DimTick,DimArrow,DimGap,DimExt,DimOffset,DimLineExt;
   public string DimArrowSignature;
   public string DimText;
   public int SheetIndex,DrawRank;
   public double SheetScale=1.0;
  }
  static Entity EditEntity(Transaction tr,ObjectId id,OpenMode mode){
   return tr.GetObject(id,mode,false,true) as Entity;
  }
  static Extents3d EditBounds(Entity e){
   try{return e.GeometricExtents;}
   catch(Autodesk.AutoCAD.Runtime.Exception ex){throw new System.Exception("Cannot measure editable "+e.GetType().Name+" | "+e.Handle,ex);}
  }
  static void KeepBoundaryNative(Entity e,Transaction tr,EditStats stats){
   RepairEditableRaster(e,tr);stats.Note(e);stats.Kept++;stats.Order.Add(e.ObjectId);
  }
  static bool EditVisible(Entity e,Transaction tr){
   var layer=(LayerTableRecord)tr.GetObject(e.LayerId,OpenMode.ForRead);
   return e.Visible&&!layer.IsOff&&!layer.IsFrozen;
  }
  static void InheritBlockStyle(Entity e,BlockReference parent){
   if(e.Layer=="0")e.LayerId=parent.LayerId;
   if(e.ColorIndex==0)e.Color=parent.Color;
   if(e.Linetype.Equals("ByBlock",StringComparison.OrdinalIgnoreCase))e.LinetypeId=parent.LinetypeId;
   if(e.LineWeight==LineWeight.ByBlock)e.LineWeight=parent.LineWeight;
   if(e.Transparency.IsByBlock)e.Transparency=parent.Transparency;
  }
  // Dimension.Measurement is a host-managed current measurement; a newly
  // transformed/open-for-write entity in a side DB can have a stale value.
  // Compute independent geometric measurements from definition points.
  static double? RawDimLength(Dimension d){
   var rotated=d as RotatedDimension;
   if(rotated!=null){
    var direction=new Vector3d(Math.Cos(rotated.Rotation),Math.Sin(rotated.Rotation),0)
      .TransformBy(Matrix3d.PlaneToWorld(rotated.Normal));
    return Math.Abs((rotated.XLine2Point-rotated.XLine1Point).DotProduct(direction.GetNormal()));
   }
   var aligned=d as AlignedDimension;
   if(aligned!=null)return aligned.XLine1Point.DistanceTo(aligned.XLine2Point);
   var radial=d as RadialDimension;
   if(radial!=null)return radial.Center.DistanceTo(radial.ChordPoint);
   var diametric=d as DiametricDimension;
   if(diametric!=null)return diametric.ChordPoint.DistanceTo(diametric.FarChordPoint);
   var large=d as RadialDimensionLarge;
   if(large!=null)return large.Center.DistanceTo(large.ChordPoint);
   var ordinate=d as OrdinateDimension;
   if(ordinate!=null){
    double angle=-ordinate.HorizontalRotation+(ordinate.UsingXAxis?0:Math.PI/2);
    var direction=new Vector3d(Math.Cos(angle),Math.Sin(angle),0)
      .TransformBy(Matrix3d.PlaneToWorld(ordinate.Normal));
    return (ordinate.DefiningPoint-ordinate.Origin).DotProduct(direction.GetNormal());
   }
   return null;
  }
  static bool DimNear(double a,double b){
   return !double.IsNaN(a)&&!double.IsNaN(b)&&!double.IsInfinity(a)&&!double.IsInfinity(b)&&Math.Abs(a-b)<=Math.Max(1e-6,Math.Max(Math.Abs(a),Math.Abs(b))*1e-7);
  }
  static string DimNum(double n){return n.ToString("G17",System.Globalization.CultureInfo.InvariantCulture);}
  static string DimDiagnostics(Dimension d,double factor,double? before,double? after,double oldLfac){
   return d.GetType().Name+" | handle="+d.Handle+" | scale="+DimNum(factor)+" | raw before="+(before.HasValue?DimNum(before.Value):"n/a")+" | raw after="+(after.HasValue?DimNum(after.Value):"n/a")+" | old LFAC="+DimNum(oldLfac)+" | new LFAC="+DimNum(d.Dimlfac)+" | DIMSCALE="+DimNum(d.Dimscale);
  }
  // A fixed-height text style overrides DIMTXT. Give projected dimensions a
  // private variable-height copy of that style rather than modify the shared
  // source style or allow a large fixed height to survive the projection.
  static ObjectId EnsureVariableHeightTextStyle(Database db,Transaction tr,ObjectId textStyleId,out double fixedSize){
   fixedSize=0;
   if(textStyleId.IsNull)return textStyleId;
   var style=tr.GetObject(textStyleId,OpenMode.ForRead) as TextStyleTableRecord;
   if(style==null||style.TextSize<=0)return textStyleId;
   fixedSize=style.TextSize;
   var table=(TextStyleTable)tr.GetObject(db.TextStyleTableId,OpenMode.ForRead);
   string name="AP_CSE_DIM_TEXT_"+style.Handle.ToString();
   ObjectId id=ObjectId.Null;
   if(table.Has(name)){
    id=table[name];
    var existing=(TextStyleTableRecord)tr.GetObject(id,OpenMode.ForRead);
    if(existing.TextSize!=0||!string.Equals(existing.FileName,style.FileName,StringComparison.OrdinalIgnoreCase)){
     name+="_"+Guid.NewGuid().ToString("N").Substring(0,8);
     id=ObjectId.Null;
    }
   }
   if(id.IsNull){
    if(!table.IsWriteEnabled)table.UpgradeOpen();
    var copy=(TextStyleTableRecord)style.Clone();copy.Name=name;copy.TextSize=0;
    id=table.Add(copy);tr.AddNewlyCreatedDBObject(copy,true);
   }
   return id;
  }
  static bool NormalizeFixedDimText(Dimension d,Transaction tr,ref double textHeight){
   using(var data=d.GetDimstyleData()){
    double fixedSize;
    var id=EnsureVariableHeightTextStyle(d.Database,tr,data.Dimtxsty,out fixedSize);
    if(fixedSize<=0||id==data.Dimtxsty)return false;
    textHeight=fixedSize;
    data.Dimtxsty=id;
    d.SetDimstyleData(data);
    return true;
   }
  }
  static void EditTransform(Entity e,Matrix3d xf,Transaction tr){
   // Preserve editable linear measurement when projecting a scaled viewport.
   var dim=e as Dimension;
   bool linear=dim is AlignedDimension||dim is RotatedDimension||dim is RadialDimension||dim is DiametricDimension||dim is OrdinateDimension||dim is RadialDimensionLarge||dim is ArcDimension;
   double factor=dim!=null?Vector3d.XAxis.TransformBy(xf).Length:1;
   double oldLfac=linear?dim.Dimlfac:1;
   double oldScale=dim!=null?dim.Dimscale:1;
   bool scaled=dim!=null&&Math.Abs(factor-1)>1e-9;
   // Capture per-entity effective overrides before TransformBy. Dimscale
   // controls graphical sizes, Dimlfac controls measured linear values.
   double oldText=scaled?dim.Dimtxt:0,oldArrow=scaled?dim.Dimasz:0;
   double oldExe=scaled?dim.Dimexe:0,oldExo=scaled?dim.Dimexo:0;
   double oldGap=scaled?dim.Dimgap:0,oldDli=scaled?dim.Dimdli:0,oldTick=scaled?dim.Dimtsz:0,oldDle=scaled?dim.Dimdle:0;
   double? oldRaw=linear&&scaled?RawDimLength(dim):null;
   string oldOverride=scaled?dim.DimensionText:null;
   bool annotative=scaled&&dim.Annotative==AnnotativeStates.True;
   var br=e as BlockReference;
   Dictionary<ObjectId,Point3d> att=null;
   if(br!=null&&br.AttributeCollection.Count>0){att=new Dictionary<ObjectId,Point3d>();foreach(ObjectId id in br.AttributeCollection){
    var ar=tr.GetObject(id,OpenMode.ForRead,false,true) as AttributeReference;if(ar!=null)att[id]=ar.Position;
   }}
   e.TransformBy(xf);
   if(att!=null)foreach(var item in att){
    var ar=(AttributeReference)tr.GetObject(item.Key,OpenMode.ForWrite,false,true);
    var expected=item.Value.TransformBy(xf);
    if(ar.Position.DistanceTo(expected)>1e-6){
     if(ar.Position.DistanceTo(item.Value)>1e-6)throw new System.Exception("Attribute transform changed unexpectedly: "+ar.Handle);
     ar.TransformBy(xf);
    }
    if(ar.Position.DistanceTo(expected)>1e-5)throw new System.Exception("Attribute transform failed: "+ar.Handle);
   }
   if(scaled){
    if(factor<=1e-12||double.IsNaN(factor)||double.IsInfinity(factor))throw new System.Exception("Invalid dimension projection scale");
    // The output Model uses paper-sized coordinates. Freeze an annotative
    // or auto-scale dimension at its paper-size appearance instead of
    // allowing the final Model CANNOSCALE to enlarge it again.
    if(annotative)dim.Annotative=AnnotativeStates.False;
    double appearance=oldScale>0&&!annotative?oldScale*factor:1.0;
    bool hadFixed=NormalizeFixedDimText(dim,tr,ref oldText);
    dim.Dimtxt=hadFixed?oldText*factor/appearance:oldText;dim.Dimasz=oldArrow;dim.Dimexe=oldExe;
    dim.Dimexo=oldExo;dim.Dimgap=oldGap;dim.Dimdli=oldDli;dim.Dimtsz=oldTick;dim.Dimdle=oldDle;
    dim.Dimscale=appearance;
    if(linear)dim.Dimlfac=(oldLfac<0?1:oldLfac)/factor;
    if(dim.DimensionText!=oldOverride)dim.DimensionText=oldOverride;
    dim.RecomputeDimensionBlock(true);
    if(Math.Abs(dim.Dimscale-appearance)>Math.Max(1e-9,appearance*1e-8))
     throw new System.Exception("Dimension appearance scale rejected | "+dim.Handle);
    if(linear){
     double effective=oldLfac<0?1:oldLfac;
     double? newRaw=RawDimLength(dim);
     if(!DimNear(dim.Dimlfac,effective/factor)||
        (oldRaw.HasValue&&(!newRaw.HasValue||!DimNear(newRaw.Value,oldRaw.Value*factor)||!DimNear(newRaw.Value*dim.Dimlfac,oldRaw.Value*effective))))
      throw new System.Exception("Dimension definition/scale mismatch | "+DimDiagnostics(dim,factor,oldRaw,newRaw,oldLfac));
    }
   }else if(linear&&oldLfac<0){
    dim.Dimlfac=Math.Abs(oldLfac);dim.RecomputeDimensionBlock(true);
   }
  }
  static List<ObjectId> EditDrawOrder(BlockTableRecord b,Transaction tr){
   var all=b.Cast<ObjectId>().ToList();
   var table=(DrawOrderTable)tr.GetObject(b.DrawOrderTableId,OpenMode.ForRead);
   var order=table.GetFullDrawOrder(0).Cast<ObjectId>().ToList();
   var ids=new HashSet<ObjectId>(all);
   if(order.Count!=all.Count||order.Any(x=>!ids.Contains(x)))return all;
   return order;
  }
  static Dictionary<ObjectId,ObjectId> EditMap(IdMapping map){
   var result=new Dictionary<ObjectId,ObjectId>();
   foreach(IdPair pair in map)if(pair.IsCloned&&!pair.Key.IsNull&&!pair.Value.IsNull)result[pair.Key]=pair.Value;
   return result;
  }
  static bool HasAttributes(BlockReference b,Transaction tr){
   if(b.AttributeCollection.Count>0||b.IsDynamicBlock)return true;
   var d=(BlockTableRecord)tr.GetObject(b.BlockTableRecord,OpenMode.ForRead);
   foreach(ObjectId id in d)if(tr.GetObject(id,OpenMode.ForRead) is AttributeDefinition)return true;
   return false;
  }
  static void CheckUnclippedBlock(BlockReference br,Transaction tr,HashSet<ObjectId> chain,int depth){
   if(depth>32)throw new System.Exception("Nested block depth exceeds limit");
   var clip=ReadSheetClip(br,tr);
   if(clip!=null&&clip.Definition.Enabled)throw new System.Exception("Existing source XCLIP requires explicit physical conversion | "+br.Handle);
   var d=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
   if(d.Name.IndexOf("CSE_VP_",StringComparison.OrdinalIgnoreCase)>=0||d.Name.IndexOf("CSE_SHEET_",StringComparison.OrdinalIgnoreCase)>=0)
    throw new System.Exception("Generated wrapper in editable output | "+d.Name);
   if(d.IsFromExternalReference||d.IsFromOverlayReference)throw new System.Exception("Unbound Xref in editable Model | "+d.Name);
   if(!chain.Add(d.ObjectId))throw new System.Exception("Circular block nesting");
   try{foreach(ObjectId id in d)if(tr.GetObject(id,OpenMode.ForRead) is BlockReference child)CheckUnclippedBlock(child,tr,chain,depth+1);}
   finally{chain.Remove(d.ObjectId);}
  }
  static void RepairEditableRaster(Entity e,Transaction tr){
   var im=e as RasterImage;if(im==null)return;
   if(im.ImageDefId.IsNull)throw new System.Exception("Editable raster definition missing: "+im.Handle);
   if(im.ReactorId.IsNull){
    RasterImage.EnableReactors(true);
    var def=(RasterImageDef)tr.GetObject(im.ImageDefId,OpenMode.ForWrite);
    im.AssociateRasterDef(def);
   }
   if(im.ReactorId.IsNull)throw new System.Exception("Editable raster reactor missing: "+im.Handle);
  }
  static bool IsNonUniformScale(BlockReference br){
   var s=br.ScaleFactors;
   double ax=Math.Abs(s.X),ay=Math.Abs(s.Y),az=Math.Abs(s.Z);
   double tol=Math.Max(1e-6,Math.Max(ax,Math.Max(ay,az))*1e-6);
   return Math.Abs(ax-ay)>tol||Math.Abs(ax-az)>tol;
  }
  static List<ObjectId> ExpandEditBlock(Database db,Transaction tr,BlockTableRecord model,BlockReference br,EditStats stats,bool nativeLayout=false){
   bool ignored;
   return ExpandEditBlock(db,tr,model,br,stats,out ignored,nativeLayout);
  }
  static List<ObjectId> ExpandEditBlock(Database db,Transaction tr,BlockTableRecord model,BlockReference br,EditStats stats,out bool nativeRetained,bool nativeLayout=false){
   nativeRetained=false;
   var definition=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
   if(definition.IsFromExternalReference||definition.IsFromOverlayReference)throw new System.Exception("Cannot expand unbound Xref "+definition.Name);
   var source=EditDrawOrder(definition,tr);
   var input=new ObjectIdCollection(source.ToArray());
   var output=new List<ObjectId>();
   if(input.Count>0){
    var map=new IdMapping();db.DeepCloneObjects(input,model.ObjectId,map,false);
    var mapped=EditMap(map);
    try{
     foreach(ObjectId id in source){
      ObjectId newid;if(!mapped.TryGetValue(id,out newid))throw new System.Exception("Block content clone failed: "+definition.Name);
      var e=EditEntity(tr,newid,OpenMode.ForWrite);
      if(e==null||!e.OwnerId.Equals(model.ObjectId))throw new System.Exception("Invalid editable block child");
      InheritBlockStyle(e,br);
      double? signed=nativeLayout&&e is Dimension nd&&Math.Abs(Vector3d.XAxis.TransformBy(br.BlockTransform).Length-1)<1e-9?(double?)nd.Dimlfac:null;
      EditTransform(e,br.BlockTransform,tr);
      if(signed.HasValue&&e is Dimension d&&d.Dimlfac!=signed.Value){d.Dimlfac=signed.Value;d.RecomputeDimensionBlock(true);}
      RepairEditableRaster(e,tr);output.Add(newid);
     }
    }catch(Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus==Autodesk.AutoCAD.Runtime.ErrorStatus.CannotScaleNonUniformly){
     foreach(ObjectId clonedId in mapped.Values){
      if(clonedId.IsNull||clonedId.IsErased)continue;
      var ce=EditEntity(tr,clonedId,OpenMode.ForWrite);
      if(ce!=null&&!ce.IsErased)ce.Erase();
     }
     nativeRetained=true;
     return new List<ObjectId>();
    }
   }
   if(!br.IsWriteEnabled)br.UpgradeOpen();br.Erase();stats.Expanded++;
   return output;
  }
  static bool CurveSamplesInside(Curve curve,EditBoundary boundary){
   double a=curve.StartParam,b=curve.EndParam;
   foreach(double f in new[]{0.0,0.1,0.25,0.5,0.75,0.9,1.0})
    if(!boundary.Inside(curve.GetPointAtParameter(a+(b-a)*f)))return false;
   return true;
  }
  static bool CurveInteriorSample(Curve curve,EditBoundary boundary){
   return boundary.Inside(curve.GetPointAtParameter((curve.StartParam+curve.EndParam)/2));
  }
  static List<double> ClipCurveParameters(Curve curve,EditBoundary boundary){
   var ext=EditBounds(curve);
   if(ext.MaxPoint.Z-ext.MinPoint.Z>boundary.Eps)throw new System.Exception("Non-planar curve crosses viewport | "+curve.Handle);
   var cuts=new List<double>();double z=(ext.MinPoint.Z+ext.MaxPoint.Z)/2;
   double lo=curve.StartParam,hi=curve.EndParam,eps=Math.Max(1e-10,Math.Abs(hi-lo)*1e-10);
   for(int i=0;i<boundary.P.Length;i++){
    var a=boundary.P[i];var b=boundary.P[(i+1)%boundary.P.Length];
    if(a.GetDistanceTo(b)<boundary.Eps)continue;
    using(var line=new Line(new Point3d(a.X,a.Y,z),new Point3d(b.X,b.Y,z))){
     var pts=new Point3dCollection();
     curve.IntersectWith(line,Intersect.OnBothOperands,pts,IntPtr.Zero,IntPtr.Zero);
     foreach(Point3d hit in pts){
      var q=curve.GetClosestPointTo(hit,false);double t=curve.GetParameterAtPoint(q);
      if(t>lo+eps&&t<hi-eps&&!cuts.Any(x=>Math.Abs(x-t)<=eps))cuts.Add(t);
     }
    }
   }
   cuts.Sort();return cuts;
  }
  static void TrimEditCurve(Curve curve,EditBoundary boundary,BlockTableRecord model,Transaction tr,EditStats stats){
   var cuts=ClipCurveParameters(curve,boundary);
   if(cuts.Count==0){
    if(CurveSamplesInside(curve,boundary)){stats.Kept++;stats.Order.Add(curve.ObjectId);return;}
    if(new[]{0.05,0.1,0.25,0.5,0.75,0.9,0.95}.All(f=>!boundary.Inside(curve.GetPointAtParameter(curve.StartParam+(curve.EndParam-curve.StartParam)*f)))){if(!curve.IsWriteEnabled)curve.UpgradeOpen();curve.Erase();stats.Outside++;return;}
    throw new System.Exception("Ambiguous curve at viewport boundary | "+curve.Handle);
   }
   var pars=new DoubleCollection(cuts.ToArray());
   var pieces=curve.GetSplitCurves(pars);
   int n=0;
   foreach(DBObject obj in pieces){
    var part=obj as Curve;
    if(part==null){obj.Dispose();throw new System.Exception("Curve split returned non-curve");}
    if(!CurveInteriorSample(part,boundary)){part.Dispose();continue;}
    if(!CurveSamplesInside(part,boundary)){part.Dispose();throw new System.Exception("Curve trim verification failed | "+curve.Handle);}
    var id=model.AppendEntity(part);tr.AddNewlyCreatedDBObject(part,true);
    part.SetPropertiesFrom(curve);
    using(var data=curve.XData){if(data!=null)part.XData=data;}stats.Order.Add(id);n++;
   }
   if(!curve.IsWriteEnabled)curve.UpgradeOpen();curve.Erase();stats.Trimmed++;if(n==0)stats.Outside++;
  }
  // Model C uses paper millimetres. The native dimension still measures
  // its original geometry through LFAC; only its graphic-size variables
  // are materialized in paper units. A plausible source paper size is kept.
  const double DefaultPaperDimHeight=2.5,MinPaperDimHeight=1.0,MaxPaperDimHeight=7.0;
  static bool PaperDimHeightOK(double h,double sheetScale=1.0){
   double s=sheetScale>0&&!double.IsNaN(sheetScale)&&!double.IsInfinity(sheetScale)?sheetScale:1.0;
   double lo=MinPaperDimHeight*s,hi=MaxPaperDimHeight*s;
   return !double.IsNaN(h)&&!double.IsInfinity(h)&&h>=lo-1e-6*s&&h<=hi+1e-6*s;
  }
  static double DimGlyphHeight(Dimension d,Transaction tr){
   if(d.DimBlockId.IsNull)return 0;
   var def=tr.GetObject(d.DimBlockId,OpenMode.ForRead) as BlockTableRecord;
   if(def==null)return 0;
   double height=0;
   foreach(ObjectId id in def){
    var e=tr.GetObject(id,OpenMode.ForRead);
    if(e is MText mt)height=Math.Max(height,mt.TextHeight);
    else if(e is DBText dt)height=Math.Max(height,dt.Height);
   }
   return height;
  }
  static double PaperLength(double value,double factor,double fallback,double max){
   double v=value*factor;
   if(double.IsNaN(v)||double.IsInfinity(v)||Math.Abs(v)>max)return fallback;
   return v;
  }
  // Paper-size rules, not global style changes. Preserve valid source sizes,
  // zero tick size (arrowhead mode), and the negative DIMGAP text-frame flag.
  // Clamp a dimension graphic length cleanly relative to text height.
  static double ClampDimProportion(double value,double height,double minRatio,double maxRatio,double defaultRatio,bool signed=false,bool keepZero=false){
   if(value==0&&keepZero)return 0;
   double v=Math.Abs(value);
   if(double.IsNaN(v)||double.IsInfinity(v)||height<=0||v<height*minRatio||v>height*maxRatio)v=height*defaultRatio;
   return signed&&value<0?-v:v;
  }
  static double PaperDimAccessory(double source,double factor,double height,double minRatio,double maxRatio,double defaultRatio,bool signed,bool keepZero){
   if(source==0&&keepZero)return 0;
   return ClampDimProportion(source*factor,height,minRatio,maxRatio,defaultRatio,signed,keepZero);
  }
  static bool IsLinearTickDimension(Dimension d,Transaction tr){
   if(!(d is RotatedDimension||d is AlignedDimension))return false;
   if(d.Dimtsz>0)return true;
   using(var data=d.GetDimstyleData()){
    return IsTickArrow(data.Dimsah?data.Dimblk1:data.Dimblk,tr)||IsTickArrow(data.Dimsah?data.Dimblk2:data.Dimblk,tr);
   }
  }
  static void NormalizePaperDimAccessories(Dimension d,Transaction tr,double tick,double arrow,double gap,double factor,double height){
   bool isTick=tick>0||IsLinearTickDimension(d,tr);
   if(isTick){
    d.Dimtsz=0;
    double rawTick=(tick>0?tick:arrow)*factor;
    d.Dimasz=ClampDimProportion(rawTick,height,0.35,0.60,0.50,false,false);
   }else{
    d.Dimtsz=0;
    d.Dimasz=PaperDimAccessory(arrow,factor,height,0.25,1.0,0.75,false,true);
   }
   // Keep text cleanly offset above the dim line (never 0 or cramped).
   d.Dimgap=ClampDimProportion(gap*factor,height,0.25,0.45,0.30,true,false);
  }
  const string ArchTickName="_ArchTick";
  const double ArchTickWidthRatio=0.24;
  const string BoldTickName=ArchTickName;
  static string DimArrowName(ObjectId id,Transaction tr){
   if(id.IsNull)return "";
   var b=tr.GetObject(id,OpenMode.ForRead) as BlockTableRecord;
   return b==null?"":b.Name;
  }
  static bool IsBoldSolidArchTick(BlockTableRecord b,Transaction tr){
   var ids=b.Cast<ObjectId>().Where(x=>!x.IsErased).ToArray();
   if(ids.Length!=1)return false;
   var s=tr.GetObject(ids[0],OpenMode.ForRead) as Solid;
   if(s==null||!string.Equals(s.Layer,"0",StringComparison.Ordinal)||s.ColorIndex!=0)return false;
   double d=ArchTickWidthRatio/(2.0*Math.Sqrt(2.0));
   return s.GetPointAt(0).DistanceTo(new Point3d(-0.5-d,-0.5+d,0))<1e-6&&
          s.GetPointAt(1).DistanceTo(new Point3d(-0.5+d,-0.5-d,0))<1e-6&&
          s.GetPointAt(2).DistanceTo(new Point3d(0.5-d,0.5+d,0))<1e-6&&
          s.GetPointAt(3).DistanceTo(new Point3d(0.5+d,0.5-d,0))<1e-6;
  }
  static Solid CreateArchTickSolid(Database db){
   double d=ArchTickWidthRatio/(2.0*Math.Sqrt(2.0));
   // Z-order vertex pairs define a non-twisted filled quad so both AutoCAD and Revit Import CAD preserve thickness.
   var s=new Solid(
    new Point3d(-0.5-d,-0.5+d,0),
    new Point3d(-0.5+d,-0.5-d,0),
    new Point3d(0.5-d,0.5+d,0),
    new Point3d(0.5+d,0.5-d,0));
   s.SetDatabaseDefaults(db);s.Layer="0";s.ColorIndex=0;s.LineWeight=LineWeight.ByBlock;
   return s;
  }
  // Use AutoCAD's reserved built-in "_ArchTick" block filled with an AcDbSolid polygon
  // so AutoCAD keeps short dims inline with DIMDLE==DIMEXE, AND Revit CAD re-import retains tick thickness.
  static ObjectId EnsureArchTick(Database db,Transaction tr){
   var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
   if(bt.Has(ArchTickName)){
    var existing=(BlockTableRecord)tr.GetObject(bt[ArchTickName],OpenMode.ForRead);
    if(IsBoldSolidArchTick(existing,tr))return existing.ObjectId;
    if(!existing.IsWriteEnabled)existing.UpgradeOpen();
    foreach(ObjectId oid in existing.Cast<ObjectId>().ToList()){
     if(oid.IsErased)continue;
     var obj=tr.GetObject(oid,OpenMode.ForWrite,false,true);
     obj.Erase();
    }
    var solid=CreateArchTickSolid(db);
    existing.AppendEntity(solid);tr.AddNewlyCreatedDBObject(solid,true);
    return existing.ObjectId;
   }
   if(!bt.IsWriteEnabled)bt.UpgradeOpen();
   var def=new BlockTableRecord{Name=ArchTickName,Origin=Point3d.Origin};
   var id=bt.Add(def);tr.AddNewlyCreatedDBObject(def,true);
   var stroke=CreateArchTickSolid(db);
   def.AppendEntity(stroke);tr.AddNewlyCreatedDBObject(stroke,true);
   return id;
  }
  static ObjectId EnsureBoldTick(Database db,Transaction tr)=>EnsureArchTick(db,tr);
  static bool IsTickArrow(ObjectId id,Transaction tr){
   if(id.IsNull)return false;
   var b=tr.GetObject(id,OpenMode.ForRead) as BlockTableRecord;
   if(b==null)return false;
   var n=b.Name;
   if(n.IndexOf("tick",StringComparison.OrdinalIgnoreCase)>=0||n.IndexOf("oblique",StringComparison.OrdinalIgnoreCase)>=0)return true;
   // Revit can export a custom unnamed diagonal-line symbol. Recognize
   // only a single straight oblique stroke, not a multi-entity arrow.
   var ids=b.Cast<ObjectId>().ToArray();
   if(ids.Length!=1)return false;
   var e=tr.GetObject(ids[0],OpenMode.ForRead);
   Vector2d v;
   if(e is Line l)v=new Vector2d(l.EndPoint.X-l.StartPoint.X,l.EndPoint.Y-l.StartPoint.Y);
   else if(e is Polyline p&&!p.Closed&&p.NumberOfVertices==2&&Math.Abs(p.GetBulgeAt(0))<1e-9)v=p.GetPoint2dAt(1)-p.GetPoint2dAt(0);
   else return false;
   return Math.Abs(v.X)>1e-9&&Math.Abs(v.Y/v.X)>=0.6&&Math.Abs(v.Y/v.X)<=1.67;
  }
  static string ArrowSignature(Dimension d,Transaction tr){
   if(!(d is RotatedDimension||d is AlignedDimension))return "";
   using(var data=d.GetDimstyleData()){
    return data.Dimsah?"S|"+DimArrowName(data.Dimblk1,tr)+"|"+DimArrowName(data.Dimblk2,tr):"C|"+DimArrowName(data.Dimblk,tr);
   }
  }
  static void ApplyBoldTick(Dimension d,Transaction tr,double height){
   // Only linear dimensions already using ticks are converted. Preserve
   // radius/diameter/angular and intentionally different arrowheads.
   if(!(d is RotatedDimension||d is AlignedDimension))return;
   using(var data=d.GetDimstyleData()){
    bool nativeTick=d.Dimtsz>0;
    bool first=nativeTick||IsTickArrow(data.Dimsah?data.Dimblk1:data.Dimblk,tr);
    bool second=nativeTick||IsTickArrow(data.Dimsah?data.Dimblk2:data.Dimblk,tr);
    if(!first&&!second)return;
    var arch=EnsureArchTick(d.Database,tr);
    double size=nativeTick?d.Dimtsz:d.Dimasz;
    if(size<=0)size=height*0.5;
    double oldLfac=d.Dimlfac,oldGap=d.Dimgap,oldExe=d.Dimexe,oldDle=d.Dimdle;
    data.Dimtsz=0;data.Dimasz=size;
    if(first&&second){
     data.Dimsah=false;data.Dimblk=arch;
    }else{
     var b1=data.Dimsah?data.Dimblk1:data.Dimblk;
     var b2=data.Dimsah?data.Dimblk2:data.Dimblk;
     data.Dimsah=true;data.Dimblk1=first?arch:b1;data.Dimblk2=second?arch:b2;
    }
    d.SetDimstyleData(data);
    d.Dimtsz=0;d.Dimasz=size;d.Dimlfac=oldLfac;d.Dimgap=oldGap;d.Dimexe=oldExe;d.Dimdle=oldDle;
   }
  }
  static void NormalizeWitnessLines(Dimension d,Transaction tr,double exe,double exo,double dle,double factor,double height){
   // Equal horizontal (DIMDLE) and witness (DIMEXE) overhang for tick dimensions.
   bool isTick=IsLinearTickDimension(d,tr);
   double ext=ClampDimProportion(exe*factor,height,0.35,0.60,0.45,false,!isTick);
   d.Dimexe=ext;
   d.Dimexo=ClampDimProportion(exo*factor,height,0.20,0.60,0.40,false,true);
   d.Dimdle=isTick?ext:ClampDimProportion(dle*factor,height,0.35,0.60,0.45,false,true);
  }
  // Normalize root DimStyleTableRecords in Model C directly to paper-mm values
  // (Dimscale=1, Dimlfac=1, _ArchTick, Dimexe==Dimdle, clean Dimgap, variable TextStyle)
  // so drawing new dimensions directly with any exported DimStyle matches cleanly.
  static void NormalizePaperDimStyles(Database db,Transaction tr,Dictionary<ObjectId,double> styleHeights=null,Dictionary<ObjectId,double> styleScales=null,double defaultSheetScale=1.0,Action<string> say=null){
   if(styleHeights==null){
    styleHeights=new Dictionary<ObjectId,double>();
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    foreach(ObjectId eid in ms){
     if(eid.IsErased)continue;
     var d=EditEntity(tr,eid,OpenMode.ForRead) as Dimension;
     if(d==null||d.DimensionStyle.IsNull)continue;
     if(!styleHeights.ContainsKey(d.DimensionStyle)&&PaperDimHeightOK(d.Dimtxt,defaultSheetScale))styleHeights[d.DimensionStyle]=d.Dimtxt;
    }
   }
   var dst=(DimStyleTable)tr.GetObject(db.DimStyleTableId,OpenMode.ForRead);
   int updated=0;
   foreach(ObjectId id in dst){
    if(id.IsErased)continue;
    var ds=tr.GetObject(id,OpenMode.ForRead) as DimStyleTableRecord;
    if(ds==null||ds.IsDependent)continue;
    double sheetK=styleScales!=null&&styleScales.TryGetValue(id,out double sk)&&sk>0?sk:defaultSheetScale;
    double scale=ds.Dimscale>0&&!double.IsNaN(ds.Dimscale)&&!double.IsInfinity(ds.Dimscale)?ds.Dimscale:1.0;
    double fixedSize;
    var varFontId=EnsureVariableHeightTextStyle(db,tr,ds.Dimtxsty,out fixedSize);
    double h;
    if(!styleHeights.TryGetValue(id,out h)){
     double nom=fixedSize>0?fixedSize:ds.Dimtxt*scale;
     h=PaperDimHeightOK(nom,sheetK)?nom:DefaultPaperDimHeight*sheetK;
    }
    bool nativeTick=ds.Dimtsz>0;
    bool firstTick=nativeTick||IsTickArrow(ds.Dimsah?ds.Dimblk1:ds.Dimblk,tr);
    bool secondTick=nativeTick||IsTickArrow(ds.Dimsah?ds.Dimblk2:ds.Dimblk,tr);
    bool hasTick=firstTick||secondTick;
    if(!ds.IsWriteEnabled)ds.UpgradeOpen();
    ds.Annotative=AnnotativeStates.False;
    ds.Dimscale=1.0;
    ds.Dimlfac=1.0;
    if(fixedSize>0&&!varFontId.IsNull)ds.Dimtxsty=varFontId;
    ds.Dimtxt=h;
    if(hasTick){
     var arch=EnsureArchTick(db,tr);
     double rawTick=(nativeTick?ds.Dimtsz:ds.Dimasz)*scale;
     ds.Dimtsz=0;
     ds.Dimasz=ClampDimProportion(rawTick,h,0.35,0.60,0.50,false,false);
     if(firstTick&&secondTick){ds.Dimsah=false;ds.Dimblk=arch;}
     else{
      var b1=ds.Dimsah?ds.Dimblk1:ds.Dimblk;
      var b2=ds.Dimsah?ds.Dimblk2:ds.Dimblk;
      ds.Dimsah=true;ds.Dimblk1=firstTick?arch:b1;ds.Dimblk2=secondTick?arch:b2;
     }
     double ext=ClampDimProportion(ds.Dimexe*scale,h,0.35,0.60,0.45,false,false);
     ds.Dimexe=ext;ds.Dimdle=ext;
    }else{
     ds.Dimtsz=0;
     ds.Dimasz=ClampDimProportion(ds.Dimasz*scale,h,0.25,1.0,0.75,false,true);
     ds.Dimexe=ClampDimProportion(ds.Dimexe*scale,h,0.35,0.60,0.45,false,true);
     ds.Dimdle=ClampDimProportion(ds.Dimdle*scale,h,0.35,0.60,0.45,false,true);
    }
    ds.Dimexo=ClampDimProportion(ds.Dimexo*scale,h,0.20,0.60,0.40,false,true);
    ds.Dimgap=ClampDimProportion(ds.Dimgap*scale,h,0.25,0.45,0.30,true,false);
    ds.Dimdli=PaperLength(ds.Dimdli,scale,7.5*sheetK,30*sheetK);
    ds.Dimcen=PaperLength(ds.Dimcen,scale,0,15*sheetK);
    ds.Dimfxlen=ClampDimProportion(ds.Dimfxlen*scale,h,0.8,4.0,1.5,false,true);
    updated++;
   }
   if(updated>0&&say!=null)say("PAPER DIMSTYLE NORMALIZED | count="+updated);
  }
  static void NormalizePaperDimension(Dimension d,Transaction tr,EditStats stats){
   // Capture the measurement and the complete original override text before
   // modifying style data. Never use a new numeric override to fake a value.
   double sheetScale=stats.SheetScale>0?stats.SheetScale:1.0;
   double defaultHeight=DefaultPaperDimHeight*sheetScale,maxHeight=MaxPaperDimHeight*sheetScale;
   double lfac=d.Dimlfac;
   double? raw=RawDimLength(d);
   string original=d.DimensionText??"";
   bool annotative=d.Annotative==AnnotativeStates.True;
   double overall=d.Dimscale;
   if(annotative||overall<=0||double.IsNaN(overall)||double.IsInfinity(overall))overall=1;
   double ht=d.Dimtxt,asz=d.Dimasz,exe=d.Dimexe,exo=d.Dimexo,gap=d.Dimgap,dli=d.Dimdli,cen=d.Dimcen,tick=d.Dimtsz,dle=d.Dimdle,fxl=d.Dimfxlen;
   bool hadFixed=NormalizeFixedDimText(d,tr,ref ht);
   double nominal=hadFixed?ht:ht*overall;
   // A source dim that was already projected correctly needs no arbitrary
   // resizing. When nominal size is invalid, retain semantic content and
   // use a conventional 2.5 mm engineering annotation height at sheet scale.
   bool resize=!PaperDimHeightOK(nominal,sheetScale);
   double wanted=resize?defaultHeight:nominal;
   double graphicFactor=overall;
   if(resize&&nominal>1e-12&&!double.IsInfinity(nominal)&&!double.IsNaN(nominal))graphicFactor*=wanted/nominal;
   d.Annotative=AnnotativeStates.False;
   d.Dimscale=1;
   d.Dimtxt=wanted;
   ApplyBoldTick(d,tr,wanted);
   NormalizePaperDimAccessories(d,tr,tick,asz,gap,graphicFactor,wanted);
   NormalizeWitnessLines(d,tr,exe,exo,dle,graphicFactor,wanted);
   d.Dimdli=PaperLength(dli,graphicFactor,7.5*sheetScale,30*sheetScale);
   d.Dimcen=PaperLength(cen,graphicFactor,0,15*sheetScale);
   if(d.DimfxlenOn)d.Dimfxlen=ClampDimProportion(fxl*graphicFactor,wanted,0.8,4.0,1.5,false,true);
   d.Dimlfac=lfac;
   if((d.DimensionText??"")!=original)d.DimensionText=original;
   if(resize)d.ResetTextDefinedSize();
   d.RecomputeDimensionBlock(true);
   double glyph=DimGlyphHeight(d,tr);
   if(glyph>maxHeight+1e-4*sheetScale){
    // Remove only inline height formatting that can override the corrected
    // DIMTXT. All literal text, measurement tokens and other formatting stay.
    string corrected=System.Text.RegularExpressions.Regex.Replace(original,@"(?<!\\)\\H[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?[xX]?;","");
    if(corrected!=original)d.DimensionText=corrected;
    d.ResetTextDefinedSize();
    d.Dimtxt=defaultHeight;
    ApplyBoldTick(d,tr,defaultHeight);
    NormalizePaperDimAccessories(d,tr,tick,asz,gap,graphicFactor*defaultHeight/wanted,defaultHeight);
    NormalizeWitnessLines(d,tr,exe,exo,dle,graphicFactor*defaultHeight/wanted,defaultHeight);
    if(d.DimfxlenOn)d.Dimfxlen=ClampDimProportion(fxl*graphicFactor*defaultHeight/wanted,defaultHeight,0.8,4.0,1.5,false,true);
    d.Dimscale=1;d.Dimlfac=lfac;
    d.RecomputeDimensionBlock(true);
    glyph=DimGlyphHeight(d,tr);
    resize=true;
   }
   double? after=RawDimLength(d);
   if(!DimNear(lfac,d.Dimlfac)||raw.HasValue&&(!after.HasValue||!DimNear(raw.Value,after.Value)))
    throw new System.Exception("Paper DIM changed definition or LFAC | "+d.Handle);
   if(!PaperDimHeightOK(d.Dimtxt*d.Dimscale,sheetScale)||glyph>maxHeight+1e-4*sheetScale)
    throw new System.Exception("Paper DIM height not normalized | "+d.Handle+" | nominal="+DimNum(nominal)+" | glyph="+DimNum(glyph));
   stats.DimNormalized++;if(resize)stats.DimResized++;
  }
  static void VerifyPaperDimension(Dimension d,Transaction tr,double sheetScale=1.0){
   double maxHeight=MaxPaperDimHeight*sheetScale;
   if(d.Annotative==AnnotativeStates.True||!DimNear(d.Dimscale,1)||!PaperDimHeightOK(d.Dimtxt*d.Dimscale,sheetScale))
    throw new System.Exception("Persisted paper DIM scale invalid | "+d.Handle);
   double glyph=DimGlyphHeight(d,tr);
   if(glyph>maxHeight+1e-4*sheetScale)throw new System.Exception("Persisted paper DIM glyph oversized | "+d.Handle+" | height="+DimNum(glyph));
  }
  static void EditPhysicalEntity(Database db,Transaction tr,BlockTableRecord model,ObjectId id,EditBoundary boundary,EditStats stats,int depth){
   if(depth>32)throw new System.Exception("Editable block nesting limit");
   var e=EditEntity(tr,id,OpenMode.ForWrite);if(e==null)throw new System.Exception("Non-entity in projection");
   if(!EditVisible(e,tr)){e.Erase();stats.Outside++;return;}
   if(e is Dimension projectedDim)NormalizePaperDimension(projectedDim,tr,stats);
   var ext=EditBounds(e);int relation=boundary.Classify(ext);
   if(relation<0){e.Erase();stats.Outside++;return;}
   if(e is BlockReference br){
    var clip=ReadSheetClip(br,tr);
    if(clip!=null&&clip.Definition.Enabled)throw new System.Exception("Nested source XCLIP cannot safely be removed | "+br.Handle);
    if(HasAttributes(br,tr)){
     CheckUnclippedBlock(br,tr,new HashSet<ObjectId>(),0);
     if(relation!=1){KeepBoundaryNative(br,tr,stats);return;}
     stats.Kept++;stats.Order.Add(id);return;
    }
    if(IsNonUniformScale(br)||br is MInsertBlock){
     CheckUnclippedBlock(br,tr,new HashSet<ObjectId>(),0);
     var btr=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
     stats.NonUniformRetained++;
     if(stats.Log!=null)stats.Log("EDITABLE NONUNIFORM BLOCK RETAINED | "+br.Handle+" | "+btr.Name+" | scale=("+DimNum(br.ScaleFactors.X)+","+DimNum(br.ScaleFactors.Y)+","+DimNum(br.ScaleFactors.Z)+")");
     KeepBoundaryNative(br,tr,stats);
     return;
    }
    bool nativeRetained;
    var children=ExpandEditBlock(db,tr,model,br,stats,out nativeRetained);
    if(nativeRetained){
     CheckUnclippedBlock(br,tr,new HashSet<ObjectId>(),0);
     var btr=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
     stats.NonUniformRetained++;
     if(stats.Log!=null)stats.Log("EDITABLE NONUNIFORM BLOCK RETAINED | "+br.Handle+" | "+btr.Name+" | scale=("+DimNum(br.ScaleFactors.X)+","+DimNum(br.ScaleFactors.Y)+","+DimNum(br.ScaleFactors.Z)+") | fallback=CannotScaleNonUniformly");
     KeepBoundaryNative(br,tr,stats);
     return;
    }
    foreach(var child in children)EditPhysicalEntity(db,tr,model,child,boundary,stats,depth+1);
    return;
   }
   if(e is ProxyEntity||e is Viewport||e is Ole2Frame||e is UnderlayReference)
    throw new System.Exception("Unsupported visible editable object: "+e.GetType().Name+" | "+e.Handle);
   if(relation==1){RepairEditableRaster(e,tr);stats.Kept++;stats.Order.Add(id);return;}
   var curve=e as Curve;
   if(curve!=null){TrimEditCurve(curve,boundary,model,tr,stats);return;}
   // Indivisible native objects stay whole instead of aborting or silently
   // losing text, dimensions, hatch or attribute semantics. The final sheet
   // envelope is measured again before placement; report all such decisions.
   KeepBoundaryNative(e,tr,stats);
  }
  static void EditPaperEntity(Entity e,Transaction tr,EditStats stats){
   if(!e.Visible){e.Erase();stats.Outside++;return;}
   if(e is BlockReference br)CheckUnclippedBlock(br,tr,new HashSet<ObjectId>(),0);
   if(e is Viewport||e is ProxyEntity||e is Ole2Frame||e is UnderlayReference)throw new System.Exception("Unsupported paper entity "+e.GetType().Name+" | "+e.Handle);
   if(e is Dimension paperDim)NormalizePaperDimension(paperDim,tr,stats);
   RepairEditableRaster(e,tr);stats.Kept++;stats.Order.Add(e.ObjectId);
  }
  static void CheckWithinEnvelope(Entity e,Extents3d envelope){
   var ex=EditBounds(e);double eps=Math.Max(0.02,Math.Max(envelope.MaxPoint.X-envelope.MinPoint.X,envelope.MaxPoint.Y-envelope.MinPoint.Y)*1e-8);
   if(ex.MinPoint.X<envelope.MinPoint.X-eps||ex.MinPoint.Y<envelope.MinPoint.Y-eps||ex.MaxPoint.X>envelope.MaxPoint.X+eps||ex.MaxPoint.Y>envelope.MaxPoint.Y+eps)
    throw new System.Exception("Editable geometry outside reserved sheet envelope: "+e.GetType().Name+" | "+e.Handle);
  }
  static Extents3d ShiftEnvelope(Extents3d e,Matrix3d transform){
   return new Extents3d(e.MinPoint.TransformBy(transform),e.MaxPoint.TransformBy(transform));
  }
  // Only relative order WITHIN a sheet affects rendering. Sheet envelopes
  // are disjoint, so moving half a million entities to the top is unnecessary.
  // The AutoCAD MoveToTop API preserves their old relative order, not input order.
  static HashSet<int> FindOrderMismatches(ObjectIdCollection actual,List<List<ObjectId>> groups){
   var ranks=new Dictionary<ObjectId,Tuple<int,int>>();
   int count=0;
   for(int i=0;i<groups.Count;i++)for(int j=0;j<groups[i].Count;j++){
    ranks.Add(groups[i][j],Tuple.Create(i,j));count++;
   }
   var next=new int[groups.Count];var bad=new HashSet<int>();int seen=0;
   var visited=new HashSet<ObjectId>();
   foreach(ObjectId id in actual){
    Tuple<int,int> r;
    if(!ranks.TryGetValue(id,out r)||!visited.Add(id))throw new System.Exception("Unexpected/duplicate entity in draw order");
    if(r.Item2!=next[r.Item1])bad.Add(r.Item1);
    next[r.Item1]++;seen++;
   }
   if(seen!=count||next.Where((n,i)=>n!=groups[i].Count).Any())throw new System.Exception("Draw order entity count mismatch "+seen+" / "+count);
   return bad;
  }
  static void FixSheetDrawOrder(Database db,List<List<ObjectId>> groups,Action<string> say){
   say("EDITABLE ORDER SCAN BEGIN | entities="+groups.Sum(x=>x.Count));
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForRead);
    var bad=FindOrderMismatches(order.GetFullDrawOrder(0),groups);
    say("EDITABLE ORDER SCAN OK | repair="+bad.Count+"/"+groups.Count);
    if(bad.Count>0){
     order.UpgradeOpen();
     int done=0;
     foreach(int i in bad.OrderBy(x=>x)){
      say("EDITABLE ORDER REPAIR "+(done+1)+"/"+bad.Count+" | sheet="+(i+1)+" | entities="+groups[i].Count);
      // This API actually sorts the supplied IDs into their existing slots
      // in the specified order. Never change ordering of other sheets.
      order.SetRelativeDrawOrder(new ObjectIdCollection(groups[i].ToArray()));
      done++;
      say("EDITABLE ORDER REPAIR OK "+done+"/"+bad.Count);
     }
     say("EDITABLE ORDER VERIFY BEGIN");
     var remaining=FindOrderMismatches(order.GetFullDrawOrder(0),groups);
     if(remaining.Count!=0)throw new System.Exception("Sheet relative draw order verification failed | sheets="+string.Join(",",remaining.Select(i=>(i+1).ToString())));
    }
    say("EDITABLE ORDER COMMIT BEGIN");
    tr.Commit();
   }
   say("EDITABLE ORDER VERIFIED | sheets="+groups.Count);
  }
  static void VerifyPersistedDrawOrder(BlockTableRecord ms,Transaction tr,Dictionary<string,EditRecord> expected,Action<string> say){
   say("EDITABLE REOPEN ORDER SCAN | entities="+expected.Count);
   var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForRead);
   var next=new Dictionary<int,int>();
   int n=0;
   foreach(ObjectId id in order.GetFullDrawOrder(0)){
    EditRecord rec;
    if(!expected.TryGetValue(id.Handle.ToString(),out rec))throw new System.Exception("Unexpected persisted draw order handle");
    int rank;next.TryGetValue(rec.SheetIndex,out rank);
    if(rank!=rec.DrawRank)throw new System.Exception("Persisted sheet draw order changed | sheet="+(rec.SheetIndex+1)+" | handle="+id.Handle);
    next[rec.SheetIndex]=rank+1;
    n++;
    if(n%25000==0)say("EDITABLE REOPEN ORDER CHECK "+n+"/"+expected.Count);
   }
   if(n!=expected.Count)throw new System.Exception("Persisted draw order count mismatch");
  }
  static void RelativeOrderProbe(Action<string> say){
   using(var db=new Database(true,true)){
    var groups=new List<List<ObjectId>>{new List<ObjectId>(),new List<ObjectId>()};
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     // Interleave two disjoint sheets, deliberately reverse first sheet.
     for(int i=0;i<12;i++){
      var line=new Line(new Point3d(i%2*1000,i,0),new Point3d(i%2*1000+10,i,0));
      var id=ms.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);
      groups[i%2].Add(id);
     }
     groups[0].Reverse();tr.Commit();
    }});
    InDb(db,()=>FixSheetDrawOrder(db,groups,say));
   }
   say("PASS: per-sheet relative draw order fixture");
  }
  static void VerifyEditableModel(Database db,Dictionary<string,EditRecord> expected,Action<string> say){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    int n=0;
    foreach(ObjectId id in ms){
     var e=EditEntity(tr,id,OpenMode.ForRead);
     EditRecord rec;
     if(e==null||!expected.TryGetValue(e.Handle.ToString(),out rec)||rec.Kind!=e.GetType().Name)
      throw new System.Exception("Unexpected object in reopened editable Model");
     if(e is BlockReference br)CheckUnclippedBlock(br,tr,new HashSet<ObjectId>(),0);
     CheckWithinEnvelope(e,rec.Bounds);
     var d=e as Dimension;
     if(d!=null){
      VerifyPaperDimension(d,tr,rec.SheetScale);
      var raw=RawDimLength(d);
      if((rec.DimRaw.HasValue&&(!raw.HasValue||!DimNear(raw.Value,rec.DimRaw.Value)))||!DimNear(d.Dimlfac,rec.DimFactor)||!DimNear(d.Dimscale,rec.DimAppearance)||!DimNear(d.Dimtsz,rec.DimTick)||!DimNear(d.Dimasz,rec.DimArrow)||!DimNear(d.Dimgap,rec.DimGap)||!DimNear(d.Dimexe,rec.DimExt)||!DimNear(d.Dimexo,rec.DimOffset)||!DimNear(d.Dimdle,rec.DimLineExt)||ArrowSignature(d,tr)!=rec.DimArrowSignature||(d.DimensionText??"")!=rec.DimText)
       throw new System.Exception("Reopened Dimension definition/scale changed | "+DimDiagnostics(d,1,rec.DimRaw,raw,rec.DimFactor));
     }
     n++;
     if(n%25000==0)say("EDITABLE REOPEN ENTITY CHECK "+n+"/"+expected.Count);
    }
    if(n!=expected.Count)throw new System.Exception("Editable output count changed: "+n+" / "+expected.Count);
    VerifyPersistedDrawOrder(ms,tr,expected,say);
    say("EDITABLE MODEL REOPEN OK | entities="+n+" | no active generated XCLIP");
   }
  }
  // Consistent clear spacing between equal-sized frames. Compute a single
  // safety increment for the whole drawing, not varying by column/row.
  // Mixed frame sizes retain a straight common top-left grid and can
  // necessarily have different edge gaps.
  sealed class UniformEditGrid {
   public readonly double[] X,Y;
   public readonly Extents3d[] Frames,Envelopes;
   public readonly double GapX,GapY;
   public readonly bool Adjusted;
   public double Gap {get{return GapX;}}
   readonly int cols;
   public UniformEditGrid(Extents3d[] f,int columns,double requested,Extents3d[] e,double? vertical=null){
    double gy=vertical??requested;
    if(f.Length==0||f.Length!=e.Length||columns<1||requested<0||gy<0||double.IsNaN(requested)||double.IsInfinity(requested)||double.IsNaN(gy)||double.IsInfinity(gy))throw new System.Exception("Invalid paper frame grid inputs");
    Frames=f;Envelopes=e;cols=columns;X=new double[f.Length];Y=new double[f.Length];
    double left=0,right=0,top=0,bottom=0;
    for(int i=0;i<f.Length;i++){
     var a=f[i];var b=e[i];
     if(!ValidFrame(a)||!ValidFrame(b))throw new System.Exception("Invalid paper frame "+(i+1));
     left=Math.Max(left,a.MinPoint.X-b.MinPoint.X);
     right=Math.Max(right,b.MaxPoint.X-a.MaxPoint.X);
     top=Math.Max(top,b.MaxPoint.Y-a.MaxPoint.Y);
     bottom=Math.Max(bottom,a.MinPoint.Y-b.MinPoint.Y);
    }
    // Exact paper frame gaps first, regardless of annotation extents.
    // Different paper widths use row-wise exact gaps; common widths
    // naturally align the columns. Rows align at the top-left corners.
    GapX=requested;GapY=gy;
    Layout(GapX,GapY);
    if(HasOverlap()){
     // Preserve all native geometry. Only enlarge if the exact frame gap
     // would REALLY cause an envelope collision. Report both actual gaps.
     GapX=requested+left+right;GapY=gy+top+bottom;
     Adjusted=true;Layout(GapX,GapY);
     if(HasOverlap())throw new System.Exception("Paper frame grid collision after safety spacing");
    }
   }
   void Layout(double gx,double gy){
    double y=0;
    for(int start=0;start<Frames.Length;start+=cols){
     double x=0,rowHeight=0;int end=Math.Min(Frames.Length,start+cols);
     for(int i=start;i<end;i++){
      var f=Frames[i];X[i]=x;Y[i]=y;
      x+=f.MaxPoint.X-f.MinPoint.X+gx;rowHeight=Math.Max(rowHeight,f.MaxPoint.Y-f.MinPoint.Y);
     }
     y-=rowHeight+gy;
    }
   }
   bool HasOverlap(){
    for(int i=0;i<Frames.Length;i++)for(int j=0;j<i;j++){
     var a=Envelopes[i];var b=Envelopes[j];var u=Insert(i);var v=Insert(j);
     double dx=Math.Min(a.MaxPoint.X+u.X,b.MaxPoint.X+v.X)-Math.Max(a.MinPoint.X+u.X,b.MinPoint.X+v.X);
     double dy=Math.Min(a.MaxPoint.Y+u.Y,b.MaxPoint.Y+v.Y)-Math.Max(a.MinPoint.Y+u.Y,b.MinPoint.Y+v.Y);
     if(dx>1e-6&&dy>1e-6)return true;
    }
    return false;
   }
   public Point3d Insert(int i){return new Point3d(X[i]-Frames[i].MinPoint.X,Y[i]-Frames[i].MaxPoint.Y,0);}
  }
  static void MergeEditable(List<SheetItem> sheets,string path,DwgVersion version,int columns,double gap,Action<string> say,Dictionary<string,Extents3d> frames,Dictionary<string,Extents3d> envelopes,Dictionary<string,Point2d[]> clips,double? gapY=null,Dictionary<string,double> sheetScales=null){
   if(sheets.Count==0||frames==null||envelopes==null||clips==null)throw new System.Exception("Editable Model inputs missing");
   var total=System.Diagnostics.Stopwatch.StartNew();
   CheckGridMath();
   var measured=sheets.Select(s=>envelopes[s.FinalDwg]).ToArray();
   var sheetObjects=new List<List<ObjectId>>();
   var sheetScaleList=sheets.Select(s=>sheetScales!=null&&sheetScales.TryGetValue(s.FinalDwg,out double k)&&k>0?k:1.0).ToArray();
   double gridScale=DominantTrueScale(sheetScaleList);
   var frameList=sheets.Select(s=>frames[s.FinalDwg]).ToArray();
   var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var expected=new Dictionary<string,EditRecord>(StringComparer.OrdinalIgnoreCase);
   var styleHeights=new Dictionary<ObjectId,double>();
   var styleHeightPriority=new Dictionary<ObjectId,bool>();
   var styleScales=new Dictionary<ObjectId,double>();
   using(var target=new Database(true,true)){
    for(int i=0;i<sheets.Count;i++){
     var sheet=sheets[i];var stats=new EditStats{Sheet=sheet.Number,SheetScale=sheetScaleList[i],Log=say};
     var sheetClock=System.Diagnostics.Stopwatch.StartNew();
     say("EDITABLE PROCESS "+(i+1)+"/"+sheets.Count+" | "+sheet.Number+" | scale=1:"+DimNum(sheetScaleList[i]));
     try{
      using(var src=Open(sheet.FinalDwg))using(var st=src.TransactionManager.StartTransaction()){
       var sbt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);
       var sm=(BlockTableRecord)st.GetObject(sbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
       var ids=EditDrawOrder(sm,st);
       if(ids.Count==0)throw new System.Exception("Empty projected sheet");
       if(src.Insunits!=UnitsValue.Millimeters&&src.Insunits!=UnitsValue.Undefined)throw new System.Exception("Model C requires millimetre DWG units | "+src.Insunits);
       if(i==0)target.Insunits=UnitsValue.Millimeters;
       // First process in sheet coordinates; place only after all final extents are known.
       InDb(target,()=>{using(var dt=target.TransactionManager.StartTransaction()){
        var bt=(BlockTable)dt.GetObject(target.BlockTableId,OpenMode.ForRead);
        var ms=(BlockTableRecord)dt.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
        var map=new IdMapping();src.WblockCloneObjects(new ObjectIdCollection(ids.ToArray()),ms.ObjectId,map,DuplicateRecordCloning.MangleName,false);
        RepairRasterMap(src,target,st,dt,map,say);
        var mapped=EditMap(map);
        foreach(var oldid in ids){
         ObjectId id;if(!mapped.TryGetValue(oldid,out id))throw new System.Exception("Sheet object clone missing");
         var original=EditEntity(st,oldid,OpenMode.ForRead);
         var e=EditEntity(dt,id,OpenMode.ForWrite);
         if(e==null||!e.OwnerId.Equals(ms.ObjectId))throw new System.Exception("Invalid direct Model clone");
         var oldbr=original as BlockReference;Point2d[] points=null;string name=null;
         if(oldbr!=null)name=((BlockTableRecord)st.GetObject(oldbr.BlockTableRecord,OpenMode.ForRead)).Name;
         if(name!=null&&clips.TryGetValue(name,out points)){
          if(!used.Add(name))throw new System.Exception("Repeated viewport projection "+name);
          var br=(BlockReference)e;
          var boundary=new EditBoundary(points,br.BlockTransform);
          foreach(var child in ExpandEditBlock(target,dt,ms,br,stats))EditPhysicalEntity(target,dt,ms,child,boundary,stats,0);
         }else{
          if(name!=null&&name.StartsWith("CSE_VP_",StringComparison.OrdinalIgnoreCase))throw new System.Exception("Missing physical viewport boundary "+name);
          EditPaperEntity(e,dt,stats);
         }
        }
        if(stats.Order.Count==0)throw new System.Exception("No visible editable entities in sheet");
        // Defer global draw order until all sheet entity IDs are collected.
        foreach(ObjectId id in stats.Order){
         var e=EditEntity(dt,id,OpenMode.ForRead);measured[i].AddExtents(EditBounds(e));
         var dim=e as Dimension;
         if(dim!=null&&!dim.DimensionStyle.IsNull&&PaperDimHeightOK(dim.Dimtxt,sheetScaleList[i])){
          styleScales[dim.DimensionStyle]=sheetScaleList[i];
          bool isUnit=DimNear(dim.Dimlfac,1.0);
          if(!styleHeights.ContainsKey(dim.DimensionStyle)||(isUnit&&!styleHeightPriority[dim.DimensionStyle])){
           styleHeights[dim.DimensionStyle]=dim.Dimtxt;
           styleHeightPriority[dim.DimensionStyle]=isUnit;
          }
         }
        }
        dt.Commit();
       }});
      }
      sheetObjects.Add(new List<ObjectId>(stats.Order));
      if(stats.NativeBoundary.Count>0)say("EDITABLE NATIVE RETAINED | "+sheet.Number+" | "+string.Join(", ",stats.NativeBoundary.OrderBy(k=>k.Key).Select(k=>k.Key+"="+k.Value)));
      if(stats.DimNormalized>0)say("EDITABLE DIM PAPER | "+sheet.Number+" | count="+stats.DimNormalized+" | resized="+stats.DimResized);
      say("EDITABLE SHEET "+sheet.Number+" | row="+(i/columns+1)+" | col="+(i%columns+1)+" | native="+stats.Kept+" | trimmed="+stats.Trimmed+" | outside="+stats.Outside+" | expanded="+stats.Expanded+" | ms="+sheetClock.ElapsedMilliseconds);
     }catch(System.Exception ex){throw new System.Exception("EDITABLE MODEL | "+sheet.Number+" | "+ex.Message,ex);}
    }
    if(used.Count!=clips.Count)throw new System.Exception("Editable viewport count mismatch "+used.Count+" / "+clips.Count);
    // Standardize root DimStyleTableRecords directly at each sheet's true scale
    // (Dimscale=1, Dimlfac=1, _ArchTick Solid block, Dimexe==Dimdle, clean Dimgap)
    // so drawing new dimensions directly with any exported DimStyle matches 1:1.
    InDb(target,()=>{using(var stTr=target.TransactionManager.StartTransaction()){NormalizePaperDimStyles(target,stTr,styleHeights,styleScales,gridScale,say);stTr.Commit();}});
    // FrameGrid uses the measured extents of the actual editable entities,
    // including whole annotations crossing a viewport. No XCLIP wrapper.
    say("PERF editable geometry ms="+total.ElapsedMilliseconds);
    var placementClock=System.Diagnostics.Stopwatch.StartNew();
    double scaledGap=gap*gridScale,scaledGapY=(gapY??gap)*gridScale;
    var grid=new UniformEditGrid(frameList,columns,scaledGap,measured,scaledGapY);
    say("EDITABLE GRID GAP | scale=1:"+DimNum(gridScale)+" | requested paper X="+gap+" Y="+(gapY??gap)+" mm | actual X="+grid.GapX+" Y="+grid.GapY+" mm");
    if(grid.Adjusted)say("EDITABLE GRID ADJUSTED | X="+grid.GapX+" mm; Y="+grid.GapY+" mm");
    for(int i=0;i<sheets.Count;i++){
     var shift=Matrix3d.Displacement(grid.Insert(i)-Point3d.Origin);
     var envelope=ShiftEnvelope(grid.Envelopes[i],shift);
     InDb(target,()=>{using(var dt=target.TransactionManager.StartTransaction()){
      int drawRank=0;
      foreach(var id in sheetObjects[i]){
       var e=EditEntity(dt,id,OpenMode.ForWrite);
       if(e==null)throw new System.Exception("Missing editable entity during placement");
       EditTransform(e,shift,dt);CheckWithinEnvelope(e,envelope);
       string handle=e.Handle.ToString();
       var record=new EditRecord{Handle=handle,Kind=e.GetType().Name,Bounds=envelope,SheetIndex=i,DrawRank=drawRank++,SheetScale=sheetScaleList[i]};
       var d=e as Dimension;if(d!=null){record.DimRaw=RawDimLength(d);record.DimFactor=d.Dimlfac;record.DimAppearance=d.Dimscale;record.DimTick=d.Dimtsz;record.DimArrow=d.Dimasz;record.DimGap=d.Dimgap;record.DimExt=d.Dimexe;record.DimOffset=d.Dimexo;record.DimLineExt=d.Dimdle;record.DimArrowSignature=ArrowSignature(d,dt);record.DimText=d.DimensionText??"";}
       expected.Add(handle,record);
      }
      dt.Commit();
     }});
     say("EDITABLE PLACED "+sheets[i].Number+" | "+grid.Insert(i)+" | envelope="+envelope);
    }
    say("PERF editable placement ms="+placementClock.ElapsedMilliseconds);
    var orderClock=System.Diagnostics.Stopwatch.StartNew();
    InDb(target,()=>FixSheetDrawOrder(target,sheetObjects,say));
    say("PERF draw order ms="+orderClock.ElapsedMilliseconds+" | entities="+expected.Count);
    say("EDITABLE PURGE BEGIN");
    // Remove unreferenced generated block definitions. The ordinary symbol and
    // title-block definitions remain usable. Do not purge arbitrary user styles.
    InDb(target,()=>{using(var tr=target.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(target.BlockTableId,OpenMode.ForRead);
     var candidates=new ObjectIdCollection();
     foreach(ObjectId id in bt){
      var def=(BlockTableRecord)tr.GetObject(id,OpenMode.ForRead);
      if(def.Name.IndexOf("CSE_VP_",StringComparison.OrdinalIgnoreCase)>=0||def.Name.IndexOf("CSE_SHEET_",StringComparison.OrdinalIgnoreCase)>=0)candidates.Add(id);
     }
     target.Purge(candidates);
     foreach(ObjectId id in candidates){var def=(BlockTableRecord)tr.GetObject(id,OpenMode.ForWrite);def.Erase();}
     tr.Commit();
    }});
    // Every placed entity was checked against its measured envelope above.
    // Keep the complete persisted-DWG verification below (no duplicate
    // global read/extent traversal immediately before saving).
    say("EDITABLE PURGE OK");
    var saveClock=System.Diagnostics.Stopwatch.StartNew();
    say("EDITABLE SAVE | "+expected.Count+" entities");
    target.SaveAs(path,version);
    say("PERF editable save ms="+saveClock.ElapsedMilliseconds);
   }
   var verifyClock=System.Diagnostics.Stopwatch.StartNew();
   say("EDITABLE REOPEN VERIFY");
   using(var check=Open(path))VerifyEditableModel(check,expected,say);
   say("PERF editable reopen ms="+verifyClock.ElapsedMilliseconds+" | total ms="+total.ElapsedMilliseconds);
   say("MODEL VERIFIED: "+sheets.Count+" editable sheets");
  }
  static void PersistedDimProbe(Action<string> say){
   string path=Path.Combine(Path.GetTempPath(),"AP-dim-probe-"+Guid.NewGuid().ToString("N")+".dwg");
   var expected=new Dictionary<string,Tuple<double,double,double,double,string>>();
   try{
    using(var db=new Database(true,true)){
     InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
      var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
      foreach(double f in new[]{0.01,0.02,0.04,0.05,0.1,0.6,1.0}){
       foreach(double lfac in new[]{1.0,2.0,-2.0}){
        foreach(bool rotated in new[]{true,false}){
         Dimension d=rotated?(Dimension)new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,400,0),new Point3d(500,600,0),"",db.Dimstyle)
          :new AlignedDimension(new Point3d(0,0,0),new Point3d(1000,400,0),new Point3d(500,600,0),"",db.Dimstyle);
         ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
         d.Annotative=AnnotativeStates.False;d.Dimscale=1;d.Dimtxt=250;d.Dimasz=150;d.Dimlfac=lfac;
         // Negative model DIMLFAC is paper-only. A unit-scale fixture uses a
         // positive coefficient, because no viewport scale conversion occurs.
         if(f==1&&lfac<0)d.Dimlfac=1;
         d.Dimlunit=2;d.Dimdec=0;d.Dimalt=false;d.Dimtol=false;d.Dimlim=false;d.Dimpost="";
         d.RecomputeDimensionBlock(true);
         double raw=RawDimLength(d).Value,eff=d.Dimlfac<0?1:d.Dimlfac;
         string originalText=d.DimensionText??"";
         EditTransform(d,Matrix3d.Scaling(f,Point3d.Origin),tr);
         EditTransform(d,Matrix3d.Displacement(new Vector3d(123,456,0)),tr);
         expected.Add(d.Handle.ToString(),Tuple.Create(raw*f,raw*eff,250*f,150*f,originalText));
         say("DIM PROBE | "+DimDiagnostics(d,f,raw,RawDimLength(d),lfac)+" | host Measurement="+DimNum(d.Measurement));
        }
       }
      }
      tr.Commit();
     }});
     db.SaveAs(path,DwgVersion.AC1032);
    }
    using(var db=Open(path)){
     InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
      var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
      int count=0;
      foreach(ObjectId id in ms){
       var d=tr.GetObject(id,OpenMode.ForRead) as Dimension;
       if(d==null)continue;
       Tuple<double,double,double,double,string> e;
       var raw=RawDimLength(d);
       if(!expected.TryGetValue(d.Handle.ToString(),out e)||!raw.HasValue||!DimNear(raw.Value,e.Item1)||!DimNear(raw.Value*d.Dimlfac,e.Item2)||
          !DimNear(d.Dimtxt*d.Dimscale,e.Item3)||!DimNear(d.Dimasz*d.Dimscale,e.Item4)||(d.DimensionText??"")!=e.Item5)
        throw new System.Exception("Persisted Dimension definition/appearance mismatch | "+DimDiagnostics(d,1,null,raw,d.Dimlfac));
       if(d.DimBlockId.IsNull)throw new System.Exception("Persisted Dimension has no graphics block | "+d.Handle);
       var graphics=(BlockTableRecord)tr.GetObject(d.DimBlockId,OpenMode.ForRead);
       var labels=new List<string>();var heights=new List<double>();
       foreach(ObjectId gid in graphics){
        var obj=tr.GetObject(gid,OpenMode.ForRead);
        if(obj is MText mt){labels.Add(mt.Text);heights.Add(mt.TextHeight);}
        else if(obj is DBText dt){labels.Add(dt.TextString);heights.Add(dt.Height);}
       }
       if(labels.Count==0||heights.All(h=>!DimNear(h,e.Item3)))throw new System.Exception("Persisted Dimension glyph height mismatch | "+d.Handle+" | expected="+DimNum(e.Item3)+" | actual="+string.Join(",",heights.Select(DimNum)));
       string wanted=Math.Round(e.Item2,0,MidpointRounding.AwayFromZero).ToString("F0",System.Globalization.CultureInfo.InvariantCulture);
       if(!labels.Any(t=>t.Trim().Replace(" ","")==wanted))throw new System.Exception("Persisted Dimension glyph value mismatch | "+d.Handle+" | expected="+wanted+" | actual="+string.Join(" / ",labels));
       count++;
      }
      if(count!=expected.Count)throw new System.Exception("Persisted Dimension count mismatch "+count+" / "+expected.Count);
      say("PASS: persisted Dimension definition, LFAC, DIMSCALE, text/arrow size and override | count="+count);
     }});
    }
   }finally{try{if(File.Exists(path))File.Delete(path);var bak=Path.ChangeExtension(path,".bak");if(File.Exists(bak))File.Delete(bak);}catch(IOException){}catch(UnauthorizedAccessException){}}
  }
  static void EditableGeometryProbe(Database db,Action<string> say){
   InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
    var clip=new EditBoundary(new[]{new Point2d(0,0),new Point2d(100,100)},Matrix3d.Identity);
    // Fast rectangle and conservative polygon-path checks.
    if(!clip.Rectangle||clip.Classify(new Extents3d(new Point3d(0,0,0),new Point3d(100,100,0)))!=1||
       clip.Classify(new Extents3d(new Point3d(101,1,0),new Point3d(120,10,0)))!=-1||
       clip.Classify(new Extents3d(new Point3d(90,10,0),new Point3d(120,20,0)))!=0)
     throw new System.Exception("Rectangle fast-path classification fixture failed");
    var concave=new EditBoundary(new[]{new Point2d(0,0),new Point2d(100,0),new Point2d(100,100),new Point2d(50,50),new Point2d(0,100)},Matrix3d.Identity);
    if(concave.Rectangle||concave.Inside(new Point3d(50,90,0)))throw new System.Exception("Concave clip fixture failed");
    var line=new Line(new Point3d(-10,50,0),new Point3d(120,50,0));line.ColorIndex=3;
    var id=ms.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);
    var stats=new EditStats();EditPhysicalEntity(db,tr,ms,id,clip,stats,0);
    if(stats.Trimmed!=1||stats.Order.Count!=1)throw new System.Exception("Editable crossing line fixture failed");
    var result=(Line)tr.GetObject(stats.Order[0],OpenMode.ForRead);
    if(Math.Abs(result.Length-100)>1e-5||result.ColorIndex!=3||Math.Min(result.StartPoint.X,result.EndPoint.X)<-1e-6||Math.Max(result.StartPoint.X,result.EndPoint.X)>100+1e-6)throw new System.Exception("Editable line endpoints/properties mismatch");
    var text=new DBText{Position=new Point3d(10,10,0),Height=2,TextString="AP native text"};var tid=ms.AppendEntity(text);tr.AddNewlyCreatedDBObject(text,true);
    EditPhysicalEntity(db,tr,ms,tid,clip,stats,0);
    if(text.IsErased||text.TextString!="AP native text"||!stats.Order.Contains(tid))throw new System.Exception("Editable native Text lost");
    var mt=new MText{Location=new Point3d(90,75,0),TextHeight=4,Width=80,Contents="NATIVE MTEXT MUST REMAIN EDITABLE",ColorIndex=5};
    var mid=ms.AppendEntity(mt);tr.AddNewlyCreatedDBObject(mt,true);
    var me=EditBounds(mt);
    if(clip.Classify(me)!=0)throw new System.Exception("MText fixture did not cross boundary: "+me);
    EditPhysicalEntity(db,tr,ms,mid,clip,stats,0);
    if(mt.IsErased||mt.Contents.IndexOf("NATIVE MTEXT",StringComparison.Ordinal)<0||mt.ColorIndex!=5||!stats.NativeBoundary.ContainsKey("MText"))throw new System.Exception("Crossing MText lost native type/content/properties");
    var outside=new DBText{Position=new Point3d(500,500,0),Height=2,TextString="outside"};
    var outsideId=ms.AppendEntity(outside);tr.AddNewlyCreatedDBObject(outside,true);
    EditPhysicalEntity(db,tr,ms,outsideId,clip,stats,0);
    if(!outside.IsErased)throw new System.Exception("Outside annotation must not be exported");
    // A retained object may extend outside its original sheet frame;
    // recompute both horizontal and vertical clearance from final bounds.
    var frame=new Extents3d(new Point3d(0,0,0),new Point3d(100,100,0));
    var env=frame;env.AddExtents(EditBounds(mt));
    var g=new FrameGrid(new[]{frame,frame,frame,frame},2,10,new[]{env,frame,frame,frame});
    if(g.X[1]-g.X[0]<env.MaxPoint.X+10-1e-6)throw new System.Exception("Retained MText envelope spacing failed");
    var ugrid=new UniformEditGrid(new[]{frame,frame,frame,frame},2,10,new[]{env,frame,frame,frame});
    if(Math.Abs(ugrid.X[1]-ugrid.X[0]-100-ugrid.GapX)>1e-7||Math.Abs(ugrid.Y[0]-ugrid.Y[2]-100-ugrid.GapY)>1e-7||ugrid.X[1]!=ugrid.X[3])throw new System.Exception("Uniform grid fixture failed");
    var regular=new UniformEditGrid(new[]{frame,frame,frame,frame},2,10,new[]{frame,frame,frame,frame});
    if(Math.Abs(regular.Gap-10)>1e-9)throw new System.Exception("Unexpected gap enlargement");
    var smallOverflow=new Extents3d(new Point3d(0,0,0),new Point3d(103,100,0));
    var exact=new UniformEditGrid(new[]{frame,frame,frame,frame},2,10,new[]{smallOverflow,frame,frame,frame},25);
    if(exact.Adjusted||!DimNear(exact.X[1],110)||!DimNear(exact.Y[2],-125))throw new System.Exception("Exact X/Y mm gap fixture failed");
    var wide=new Extents3d(new Point3d(0,0,0),new Point3d(150,100,0));
    var mixed=new UniformEditGrid(new[]{wide,frame,frame,frame},2,10,new[]{wide,frame,frame,frame},25);
    if(mixed.Adjusted||!DimNear(mixed.X[1],160)||!DimNear(mixed.X[3],110))throw new System.Exception("Mixed frame edge gap fixture failed");
    foreach(double scale in new[]{0.01,0.02,0.04,0.05,0.1,1.0}){
     var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,300,0),"",db.Dimstyle);
     ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
     d.Annotative=AnnotativeStates.False;
     d.Dimscale=1;d.Dimtxt=250;d.Dimasz=150;d.Dimlfac=1;d.RecomputeDimensionBlock(true);
     EditTransform(d,Matrix3d.Scaling(scale,Point3d.Origin),tr);
     if(!DimNear(RawDimLength(d).Value*d.Dimlfac,1000)||Math.Abs(d.Dimtxt*d.Dimscale-250*scale)>1e-6||Math.Abs(d.Dimasz*d.Dimscale-150*scale)>1e-6)
      throw new System.Exception("Dimension value/appearance fixture failed: "+DimDiagnostics(d,scale,1000,RawDimLength(d),1));
     EditTransform(d,Matrix3d.Displacement(new Vector3d(100,100,0)),tr);
     if(!DimNear(RawDimLength(d).Value*d.Dimlfac,1000)||Math.Abs(d.Dimtxt*d.Dimscale-250*scale)>1e-6)
      throw new System.Exception("Dimension placement fixture failed: "+DimDiagnostics(d,scale,1000,RawDimLength(d),1));
    }
    foreach(double height in new[]{2.5,3.5,250.0,0.025}){
     var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(100,0,0),new Point3d(50,30,0),"",db.Dimstyle);
     ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
     d.Annotative=AnnotativeStates.False;d.Dimscale=1;d.Dimtxt=height;d.Dimlfac=10;d.RecomputeDimensionBlock(true);
     NormalizePaperDimension(d,tr,stats);VerifyPaperDimension(d,tr);
     double wanted=PaperDimHeightOK(height)?height:DefaultPaperDimHeight;
     if(!DimNear(d.Dimtxt,wanted)||!DimNear(RawDimLength(d).Value*d.Dimlfac,1000))throw new System.Exception("Native paper DIM normalization fixture failed | "+height);
    }
    // Tick size and text gap are in paper units, including negative DIMGAP
    // (boxed text). Test both actual tick mode and arrow-block mode.
    foreach(double tick in new[]{0.0,125.0,2500.0}){
     foreach(double gap in new[]{62.5,-62.5,2500.0,-2500.0,0.0}){
      var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,300,0),"",db.Dimstyle);
      ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
      d.Annotative=AnnotativeStates.False;d.Dimscale=1;d.Dimtxt=250;d.Dimasz=187.5;d.Dimtsz=tick;d.Dimgap=gap;d.Dimexe=2500;d.Dimexo=100;d.Dimdle=2500;d.Dimlfac=1;d.RecomputeDimensionBlock(true);
      EditTransform(d,Matrix3d.Scaling(0.01,Point3d.Origin),tr);
      NormalizePaperDimension(d,tr,stats);
      double wantArrow=tick==0?1.875:1.25,wantGap=Math.Abs(gap)==62.5?Math.Sign(gap)*0.625:(gap<0?-0.75:0.75);
      if(!DimNear(d.Dimtsz,0)||!DimNear(d.Dimgap,wantGap)||!DimNear(d.Dimasz,wantArrow)||!DimNear(d.Dimexe,1.125)||!DimNear(d.Dimexo,1)||!DimNear(d.Dimdle,1.125)||!DimNear(RawDimLength(d).Value*d.Dimlfac,1000)||
         (tick!=0&&!ArrowSignature(d,tr).Contains(ArchTickName)))
       throw new System.Exception("Paper tick/gap fixture failed | tick="+DimNum(d.Dimtsz)+" | gap="+DimNum(d.Dimgap)+" | exe="+DimNum(d.Dimexe)+" | dle="+DimNum(d.Dimdle));
     }
    }
    tr.Abort(); // fixture never changes project drawings
   }});
   // Model C Revit DIMLFAC=304.8 & root DimStyle normalization regression:
   // normalize DIMLFAC BEFORE viewport projection, project at 1:100, then
   // normalize root DimStyleTableRecord to paper mm (Dimscale=1, Dimlfac=1, _ArchTick).
   using(var cdb=new Database(true,true)){
    cdb.Insunits=UnitsValue.Millimeters;
    InDb(cdb,()=>{using(var ctr=cdb.TransactionManager.StartTransaction()){
     var ctt=(TextStyleTable)ctr.GetObject(cdb.TextStyleTableId,OpenMode.ForWrite);
     var cfont=new TextStyleTableRecord{Name="AP_C_FIXED_250",FileName="txt.shx",TextSize=250};
     var cfontId=ctt.Add(cfont);ctr.AddNewlyCreatedDBObject(cfont,true);
     var cdst=(DimStyleTable)ctr.GetObject(cdb.DimStyleTableId,OpenMode.ForWrite);
     var cds=new DimStyleTableRecord{Name="AP_C_REVIT_3048",Dimlfac=304.8,Dimtxt=250,Dimscale=304.8,Dimtsz=0.3937,Dimexe=0.0,Dimdle=0.0,Dimgap=0.0,Dimtxsty=cfontId};
     var cdsid=cdst.Add(cds);ctr.AddNewlyCreatedDBObject(cds,true);
     var cbt=(BlockTable)ctr.GetObject(cdb.BlockTableId,OpenMode.ForRead);
     var cms=(BlockTableRecord)ctr.GetObject(cbt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     var cd=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(6050,0,0),new Point3d(3025,400,0),"",cdsid);
     cms.AppendEntity(cd);ctr.AddNewlyCreatedDBObject(cd,true);
     cd.Annotative=AnnotativeStates.False;cd.RecomputeDimensionBlock(true);
     NormalizeRevitUnitDimLfac(cdb,ctr,say);
     EditTransform(cd,Matrix3d.Scaling(0.01,Point3d.Origin),ctr);
     NormalizePaperDimension(cd,ctr,new EditStats());
     NormalizePaperDimStyles(cdb,ctr,null,null,1.0,say);
     var cdsCheck=(DimStyleTableRecord)ctr.GetObject(cdsid,OpenMode.ForRead);
     var cfontCheck=(TextStyleTableRecord)ctr.GetObject(cdsCheck.Dimtxsty,OpenMode.ForRead);
     var archBtr=(BlockTableRecord)ctr.GetObject(cdsCheck.Dimblk,OpenMode.ForRead);
     if(!DimNear(cdsCheck.Dimlfac,1)||!DimNear(cdsCheck.Dimscale,1)||!DimNear(cdsCheck.Dimtxt,2.5)||
        !DimNear(cdsCheck.Dimexe,cdsCheck.Dimdle)||!DimNear(cdsCheck.Dimgap,0.75)||!DimNear(cdsCheck.Dimasz,1.25)||
        cfontCheck.TextSize!=0||DimArrowName(cdsCheck.Dimblk,ctr)!=ArchTickName||!IsBoldSolidArchTick(archBtr,ctr)||
        !DimNear(RawDimLength(cd).Value,60.5)||!DimNear(cd.Dimlfac,100)||!DimNear(RawDimLength(cd).Value*cd.Dimlfac,6050))
      throw new System.Exception("Model C Revit DIMLFAC/DimStyle projection fixture failed | styleScale="+DimNum(cdsCheck.Dimscale)+" | styleLfac="+DimNum(cdsCheck.Dimlfac)+" | raw="+DimNum(RawDimLength(cd).Value)+" | lfac="+DimNum(cd.Dimlfac));
     ctr.Abort();
    }});
   }
   // True-scale 1:75 Model C regression fixture (KC-01.11 pattern: TextSize=150, Dimscale=304.8,
   // beam=300mm, VP 1:75 scaled to sheet true scale 75 -> net 1:1): new dim must read 300 with bold Solid _ArchTick.
   using(var tdb=new Database(true,true)){
    tdb.Insunits=UnitsValue.Millimeters;
    InDb(tdb,()=>{using(var ttr=tdb.TransactionManager.StartTransaction()){
     var ttt=(TextStyleTable)ttr.GetObject(tdb.TextStyleTableId,OpenMode.ForWrite);
     var tfont=new TextStyleTableRecord{Name="AP_C_TRUE_150",FileName="txt.shx",TextSize=150};
     var tfontId=ttt.Add(tfont);ttr.AddNewlyCreatedDBObject(tfont,true);
     var tdst=(DimStyleTable)ttr.GetObject(tdb.DimStyleTableId,OpenMode.ForWrite);
     var tds=new DimStyleTableRecord{Name="AP_C_TRUE_3048",Dimlfac=304.8,Dimtxt=159.87,Dimscale=304.8,Dimtsz=0.3937,Dimasz=0.1969,Dimexe=0.1969,Dimdle=0.1969,Dimgap=0.0,Dimtxsty=tfontId};
     var tdsId=tdst.Add(tds);ttr.AddNewlyCreatedDBObject(tds,true);
     var tbt=(BlockTable)ttr.GetObject(tdb.BlockTableId,OpenMode.ForRead);
     var tms=(BlockTableRecord)ttr.GetObject(tbt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     var td=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(300,0,0),new Point3d(150,400,0),"",tdsId);
     tms.AppendEntity(td);ttr.AddNewlyCreatedDBObject(td,true);
     td.Annotative=AnnotativeStates.False;td.RecomputeDimensionBlock(true);
     NormalizeRevitUnitDimLfac(tdb,ttr,say);
     var tStats=new EditStats{SheetScale=75.0};
     NormalizePaperDimension(td,ttr,tStats);
     VerifyPaperDimension(td,ttr,75.0);
     var shMap=new Dictionary<ObjectId,double>{{tdsId,td.Dimtxt}};
     var skMap=new Dictionary<ObjectId,double>{{tdsId,75.0}};
     NormalizePaperDimStyles(tdb,ttr,shMap,skMap,75.0,say);
     var tdsCheck=(DimStyleTableRecord)ttr.GetObject(tdsId,OpenMode.ForRead);
     var archTrue=(BlockTableRecord)ttr.GetObject(tdsCheck.Dimblk,OpenMode.ForRead);
     var tdNew=new RotatedDimension(0,new Point3d(0,-500,0),new Point3d(300,-500,0),new Point3d(150,-900,0),"",tdsId);
     tms.AppendEntity(tdNew);ttr.AddNewlyCreatedDBObject(tdNew,true);
     tdNew.RecomputeDimensionBlock(true);
     if(!DimNear(td.Dimlfac,1)||!DimNear(td.Dimtxt,150)||!DimNear(tdsCheck.Dimscale,1)||!DimNear(tdsCheck.Dimlfac,1)||
        !DimNear(tdsCheck.Dimtxt,150)||!DimNear(tdsCheck.Dimexe,tdsCheck.Dimdle)||!IsBoldSolidArchTick(archTrue,ttr)||
        !DimNear(RawDimLength(tdNew).Value,300)||!DimNear(tdNew.Measurement,300))
      throw new System.Exception("True-scale 1:75 Model C fixture failed | tdLfac="+DimNum(td.Dimlfac)+" | tdTxt="+DimNum(td.Dimtxt)+" | newMeas="+DimNum(tdNew.Measurement));
     ttr.Abort();
    }});
   }
   say("PASS: physical line trim, native crossing MText, uniform grid and dimension appearance/value fixtures");
   PersistedDimProbe(say);
   RelativeOrderProbe(say);
   say("PASS: paper bold tick geometry, witness line sizes, arrow size and signed text gap fixtures");
  }
 }
}
