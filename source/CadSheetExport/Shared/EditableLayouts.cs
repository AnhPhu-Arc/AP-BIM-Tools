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
   public HashSet<ObjectId> Frozen;
  }
  // A/B do NOT project dimensions to paper millimetres. Preserve the
  // source effective DimStyle, overrides, text style and annotation scale.
  sealed class NativeABDimState {
   public double[] Values;
   public double? Raw;
   public string Text,Style,TextStyle;
   public AnnotativeStates Annotative;
   public double Tick,Arrow,Glyph;
  }
  static NativeABDimState CaptureNativeABDim(Dimension d,Transaction tr){
   using(var data=d.GetDimstyleData()){
    var font=data.Dimtxsty.IsNull?null:tr.GetObject(data.Dimtxsty,OpenMode.ForRead) as TextStyleTableRecord;
    return new NativeABDimState{
     Values=new[]{d.Dimscale,d.Dimtxt,d.Dimlfac,d.Dimexe,d.Dimexo,d.Dimdle,d.Dimgap,d.Dimdli,d.Dimcen,font==null?0:font.TextSize,d.Dimfxlen},
     Raw=RawDimLength(d),Text=d.DimensionText??"",Style=d.DimensionStyle.Handle.ToString(),
     TextStyle=data.Dimtxsty.IsNull?"":data.Dimtxsty.Handle.ToString(),Annotative=d.Annotative,
     Tick=d.Dimtsz,Arrow=d.Dimasz,Glyph=DimGlyphHeight(d,tr)
    };
   }
  }
  static NativeABDimState AssertNativeABDim(Dimension d,Transaction tr,NativeABDimState before,bool tickChanged){
   var after=CaptureNativeABDim(d,tr);
   if(before.Values.Where((v,i)=>!DimNear(v,after.Values[i])).Any()||
      before.Raw.HasValue&&(!after.Raw.HasValue||!DimNear(before.Raw.Value,after.Raw.Value))||
      before.Text!=after.Text||before.Style!=after.Style||before.TextStyle!=after.TextStyle||before.Annotative!=after.Annotative)
    throw new System.Exception("AB source DIM style/measurement changed | "+d.Handle+" | DIMSCALE="+DimNum(before.Values[0])+" -> "+DimNum(after.Values[0])+" | DIMTXT="+DimNum(before.Values[1])+" -> "+DimNum(after.Values[1]));
   if(tickChanged){
    if(!DimNear(after.Tick,0)||!DimNear(after.Arrow,before.Arrow)||
       !ArrowSignature(d,tr).Contains(ArchTickName))
     throw new System.Exception("AB bold tick size/style changed | "+d.Handle);
   }else if(!DimNear(before.Tick,after.Tick)||!DimNear(before.Arrow,after.Arrow))
    throw new System.Exception("AB original arrow size changed | "+d.Handle);
   if(before.Glyph>0&&after.Glyph>0&&!DimNear(before.Glyph,after.Glyph))
    throw new System.Exception("AB original DIM glyph height changed | "+d.Handle+" | "+DimNum(before.Glyph)+" -> "+DimNum(after.Glyph));
   return after;
  }
  static bool NativeABNeedsBoldTick(Dimension d,Transaction tr){
   if(!(d is RotatedDimension||d is AlignedDimension))return false;
   using(var data=d.GetDimstyleData()){
    if(d.Dimtsz>0)return true;
    if(d.Dimasz<=0)return false;
    return IsTickArrow(data.Dimsah?data.Dimblk1:data.Dimblk,tr)||IsTickArrow(data.Dimsah?data.Dimblk2:data.Dimblk,tr);
   }
  }
  // DIMGAP is a pre-DIMSCALE variable, not a distance in model units.
  // Revit exports can use fixed-height TextStyle=250 with DIMSCALE=304.8.
  // Clamp cleanly into [0.25, 0.45] * modelHeight (default 0.30 * modelHeight).
  static double NativeABGap(double original,double scale,double modelGlyph,double fixedHeight,double nominal,bool annotative){
   if(annotative||scale<=0||double.IsNaN(scale)||double.IsInfinity(scale))return original;
   double modelHeight=fixedHeight>0?fixedHeight:(modelGlyph>0?modelGlyph:nominal*scale);
   if(modelHeight<=0||double.IsNaN(modelHeight)||double.IsInfinity(modelHeight))return original;
   double clamped=ClampDimProportion(original*scale,modelHeight,0.25,0.45,0.30,true,false);
   return clamped/scale;
  }
  static bool NativeABBothTicks(Dimension d,Transaction tr){
   using(var data=d.GetDimstyleData()){
    return d.Dimtsz>0||(IsTickArrow(data.Dimsah?data.Dimblk1:data.Dimblk,tr)&&IsTickArrow(data.Dimsah?data.Dimblk2:data.Dimblk,tr));
   }
  }
  static bool IsAngularDimension(Dimension d){
   return d is LineAngularDimension2||d is Point3AngularDimension;
  }
  static bool NeedsRevitUnitDimLfacReset(double lfac){
   return lfac>1.0+1e-6||DimNear(Math.Abs(lfac),304.8);
  }
  // Revit often exports mm drawings (INSUNITS=Millimeters) with feet-to-mm
  // DIMLFAC=304.8 on DimStyles while baking mm text into cached *D blocks.
  // Recomputing those blocks without resetting DIMLFAC multiplies values by 304.8.
  // Guard genuine Feet/Inch drawings so their unit conversions remain intact.
  static void NormalizeRevitUnitDimLfac(Database db,Transaction tr,Action<string> say=null,bool includeAllBlocks=true){
   if(db.Insunits==UnitsValue.Feet||db.Insunits==UnitsValue.Inches)return;
   var fixedStyles=new HashSet<ObjectId>();
   var dst=(DimStyleTable)tr.GetObject(db.DimStyleTableId,OpenMode.ForRead);
   foreach(ObjectId id in dst){
    if(id.IsErased)continue;
    var ds=tr.GetObject(id,OpenMode.ForRead) as DimStyleTableRecord;
    if(ds==null||ds.IsDependent)continue;
    if(NeedsRevitUnitDimLfacReset(ds.Dimlfac)){
     double old=ds.Dimlfac;
     if(!ds.IsWriteEnabled)ds.UpgradeOpen();
     ds.Dimlfac=1.0;
     fixedStyles.Add(id);
     if(say!=null)say("DIMLFAC STYLE FIX | "+ds.Name+" | "+DimNum(old)+" -> 1");
    }
   }
   var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
   var modelSpaceId=bt[BlockTableRecord.ModelSpace];
   var blocks=new List<BlockTableRecord>();
   var visited=new HashSet<ObjectId>();
   void AddBlock(ObjectId bid){
    if(bid.IsNull||bid.IsErased||!visited.Add(bid))return;
    var btr=tr.GetObject(bid,OpenMode.ForRead) as BlockTableRecord;
    if(btr==null||btr.IsFromExternalReference||btr.IsFromOverlayReference)return;
    blocks.Add(btr);
   }
   AddBlock(modelSpaceId);
   var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
   foreach(DBDictionaryEntry entry in ld){
    var layout=tr.GetObject(entry.Value,OpenMode.ForRead) as Layout;
    if(layout!=null)AddBlock(layout.BlockTableRecordId);
   }
   if(includeAllBlocks){
    foreach(ObjectId bid in bt){
     var btr=tr.GetObject(bid,OpenMode.ForRead) as BlockTableRecord;
     if(btr==null||btr.IsFromExternalReference||btr.IsFromOverlayReference||btr.IsAnonymous)continue;
     AddBlock(bid);
    }
   }
   int fixedEntities=0,recomputed=0;
   foreach(var btr in blocks){
    foreach(ObjectId eid in btr){
     if(eid.IsErased)continue;
     var d=EditEntity(tr,eid,OpenMode.ForRead) as Dimension;
     if(d==null||IsAngularDimension(d))continue;
     bool resetEntity=NeedsRevitUnitDimLfacReset(d.Dimlfac);
     bool styleFixed=fixedStyles.Contains(d.DimensionStyle);
     if(!resetEntity&&!styleFixed)continue;
     if(!d.IsWriteEnabled)d.UpgradeOpen();
     bool defaultText=d.UsingDefaultTextPosition;
     Point3d textPos=d.TextPosition;
     if(resetEntity){d.Dimlfac=1.0;fixedEntities++;}
     if(!defaultText){d.TextPosition=textPos;d.UsingDefaultTextPosition=false;}
     d.RecomputeDimensionBlock(true);
     recomputed++;
    }
   }
   if((fixedStyles.Count>0||fixedEntities>0||recomputed>0)&&say!=null)
    say("DIMLFAC NORMALIZED | styles="+fixedStyles.Count+" | entities="+fixedEntities+" | recomputed="+recomputed);
  }
  // Standardize root DimStyleTableRecords directly in Modes A/B so drawing new
  // dimensions in AutoCAD with any exported DimStyle matches exported dims 1:1
  // (Dimscale=1, Dimlfac=1 on metric DBs, native _ArchTick, Dimexe==Dimdle, clean Dimgap).
  static void NormalizeNativeABDimStyles(Database db,Transaction tr,Action<string> say=null){
   NormalizeRevitUnitDimLfac(db,tr,say);
   var scaledStyles=new Dictionary<ObjectId,double>();
   var dst=(DimStyleTable)tr.GetObject(db.DimStyleTableId,OpenMode.ForRead);
   int updated=0;
   foreach(ObjectId id in dst){
    if(id.IsErased)continue;
    var ds=tr.GetObject(id,OpenMode.ForRead) as DimStyleTableRecord;
    if(ds==null||ds.IsDependent||ds.Annotative==AnnotativeStates.True)continue;
    double k=ds.Dimscale>0&&!double.IsNaN(ds.Dimscale)&&!double.IsInfinity(ds.Dimscale)?ds.Dimscale:1.0;
    var font=ds.Dimtxsty.IsNull?null:tr.GetObject(ds.Dimtxsty,OpenMode.ForRead) as TextStyleTableRecord;
    double fixedFont=font==null?0:font.TextSize;
    double modelTxt=fixedFont>0?fixedFont:ds.Dimtxt*k;
    if(modelTxt<=0||double.IsNaN(modelTxt)||double.IsInfinity(modelTxt))continue;
    bool nativeTick=ds.Dimtsz>0;
    bool firstTick=nativeTick||IsTickArrow(ds.Dimsah?ds.Dimblk1:ds.Dimblk,tr);
    bool secondTick=nativeTick||IsTickArrow(ds.Dimsah?ds.Dimblk2:ds.Dimblk,tr);
    bool hasTick=firstTick||secondTick;
    if(!ds.IsWriteEnabled)ds.UpgradeOpen();
    ds.Dimscale=1.0;
    ds.Dimtxt=modelTxt;
    ds.Dimdli*=k;ds.Dimcen*=k;ds.Dimfxlen*=k;
    ds.Dimexo=ClampDimProportion(ds.Dimexo*k,modelTxt,0.0,1.0,0.40,false,true);
    ds.Dimgap=ClampDimProportion(ds.Dimgap*k,modelTxt,0.25,0.45,0.30,true,false);
    if(hasTick){
     var arch=EnsureArchTick(db,tr);
     double tickRaw=(nativeTick?ds.Dimtsz:ds.Dimasz)*k;
     ds.Dimtsz=0;
     ds.Dimasz=ClampDimProportion(tickRaw,modelTxt,0.35,0.60,0.50,false,false);
     if(firstTick&&secondTick){ds.Dimsah=false;ds.Dimblk=arch;}
     else{
      var b1=ds.Dimsah?ds.Dimblk1:ds.Dimblk;
      var b2=ds.Dimsah?ds.Dimblk2:ds.Dimblk;
      ds.Dimsah=true;ds.Dimblk1=firstTick?arch:b1;ds.Dimblk2=secondTick?arch:b2;
     }
     double ext=ClampDimProportion(ds.Dimexe*k,modelTxt,0.35,0.60,0.45,false,false);
     ds.Dimexe=ext;ds.Dimdle=ext;
    }else{
     ds.Dimasz*=k;ds.Dimexe*=k;ds.Dimdle*=k;
    }
    scaledStyles[id]=k;
    updated++;
    if(say!=null)say("AB DIMSTYLE NORMALIZED | "+ds.Name+" | scale="+DimNum(k)+"->1 | txt="+DimNum(modelTxt)+" | asz="+DimNum(ds.Dimasz)+" | ext="+DimNum(ds.Dimexe)+" | gap="+DimNum(ds.Dimgap));
   }
   if(scaledStyles.Count==0)return;
   var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
   var blocks=new List<BlockTableRecord>();
   var visited=new HashSet<ObjectId>();
   void AddBlock(ObjectId bid){
    if(bid.IsNull||bid.IsErased||!visited.Add(bid))return;
    var btr=tr.GetObject(bid,OpenMode.ForRead) as BlockTableRecord;
    if(btr==null||btr.IsFromExternalReference||btr.IsFromOverlayReference)return;
    blocks.Add(btr);
   }
   AddBlock(bt[BlockTableRecord.ModelSpace]);
   var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
   foreach(DBDictionaryEntry entry in ld){
    var layout=tr.GetObject(entry.Value,OpenMode.ForRead) as Layout;
    if(layout!=null)AddBlock(layout.BlockTableRecordId);
   }
   foreach(ObjectId bid in bt){
    var btr=tr.GetObject(bid,OpenMode.ForRead) as BlockTableRecord;
    if(btr==null||btr.IsFromExternalReference||btr.IsFromOverlayReference||btr.IsAnonymous)continue;
    AddBlock(bid);
   }
   foreach(var btr in blocks){
    foreach(ObjectId eid in btr){
     if(eid.IsErased)continue;
     var d=EditEntity(tr,eid,OpenMode.ForRead) as Dimension;
     if(d==null)continue;
     double oldStyleScale;
     if(!scaledStyles.TryGetValue(d.DimensionStyle,out oldStyleScale))continue;
     if(!d.IsWriteEnabled)d.UpgradeOpen();
     bool defaultText=d.UsingDefaultTextPosition;Point3d textPos=d.TextPosition;
     if(oldStyleScale>1.0+1e-6&&DimNear(d.Dimscale,1.0)){
      var ds=(DimStyleTableRecord)tr.GetObject(d.DimensionStyle,OpenMode.ForRead);
      if(d.Dimtxt>0&&d.Dimtxt<ds.Dimtxt*0.1)d.Dimtxt=ds.Dimtxt;
     }
     if(!defaultText){d.TextPosition=textPos;d.UsingDefaultTextPosition=false;}
     d.RecomputeDimensionBlock(true);
    }
   }
   if(say!=null)say("AB DIMSTYLES UPDATED | count="+updated);
  }
  static NativeABDimState PreserveNativeABDim(Dimension d,Transaction tr,EditStats stats){
   var before=CaptureNativeABDim(d,tr);
   bool linear=d is RotatedDimension||d is AlignedDimension;
   bool hasTick=NativeABNeedsBoldTick(d,tr);
   bool bothTicks=linear&&NativeABBothTicks(d,tr);
   double scale=before.Values[0];
   bool known=linear&&before.Annotative!=AnnotativeStates.True&&scale>0&&!double.IsInfinity(scale)&&!double.IsNaN(scale);
   bool normalize=known&&!DimNear(scale,1);
   double k=normalize?scale:1;
   double modelTxt=before.Values[9]>0?before.Values[9]:before.Values[1]*k;
   double wantGap=before.Values[6]*k;
   if(known&&d.DimensionText!=" "&&modelTxt>0)wantGap=ClampDimProportion(before.Values[6]*k,modelTxt,0.25,0.45,0.30,true,false);
   double wantTickSize=before.Tick>0?before.Tick*k:before.Arrow*k;
   if(known&&hasTick&&modelTxt>0)wantTickSize=ClampDimProportion(wantTickSize,modelTxt,0.35,0.60,0.50,false,false);
   double wantExt=before.Values[3]*k;
   if(known&&bothTicks&&modelTxt>0)wantExt=ClampDimProportion(before.Values[3]*k,modelTxt,0.35,0.60,0.45,false,false);
   bool tickNeedsUpdate=hasTick&&(!DimNear(before.Tick,0)||!DimNear(before.Arrow*k,wantTickSize)||!ArrowSignature(d,tr).Contains(ArchTickName));
   bool extNeedsUpdate=known&&bothTicks&&(!DimNear(before.Values[3]*k,wantExt)||!DimNear(before.Values[5]*k,wantExt));
   bool gapChanged=known&&!DimNear(wantGap,before.Values[6]*k);
   if(tickNeedsUpdate||gapChanged||normalize||extNeedsUpdate){
    if(!d.IsWriteEnabled)d.UpgradeOpen();
    bool defaultText=d.UsingDefaultTextPosition;Point3d textPosition=d.TextPosition;
    if(normalize){
     // Materialize all length-valued graphics in model units, not paper.
     // Fixed-height font already specifies model height and must NOT scale.
     d.Dimscale=1;
     d.Dimtxt=modelTxt;
     d.Dimexe=before.Values[3]*k;d.Dimexo=before.Values[4]*k;
     d.Dimdle=before.Values[5]*k;d.Dimdli=before.Values[7]*k;
     d.Dimcen=before.Values[8]*k;d.Dimfxlen=before.Values[10]*k;
     d.Dimasz*=k;d.Dimtsz*=k;
     before.Values[0]=1;before.Values[1]=d.Dimtxt;
     foreach(int index in new[]{3,4,5,7,8,10})before.Values[index]*=k;
     before.Tick*=k;before.Arrow*=k;
    }
    if(tickNeedsUpdate){
     ApplyBoldTick(d,tr,modelTxt>0?modelTxt:d.Dimtxt);
     d.Dimtsz=0;d.Dimasz=wantTickSize;
     before.Tick=0;before.Arrow=wantTickSize;
    }
    if(known&&d.DimensionText!=" "){
     d.Dimgap=wantGap;before.Values[6]=wantGap;
    }else if(normalize){
     d.Dimgap=before.Values[6]*k;before.Values[6]=d.Dimgap;
    }
    if(extNeedsUpdate){
     // Native _ArchTick honors DIMDLE directly, making horizontal and
     // witness overhangs equal without custom extended tick blocks.
     d.Dimexe=wantExt;d.Dimdle=wantExt;
     before.Values[3]=wantExt;before.Values[5]=wantExt;
    }
    // Preserve measurement scale factor as captured.
    d.Dimlfac=before.Values[2];
    if(!defaultText){d.TextPosition=textPosition;d.UsingDefaultTextPosition=false;}
    d.RecomputeDimensionBlock(true);
   }
   var verified=tickNeedsUpdate||gapChanged||normalize||extNeedsUpdate?AssertNativeABDim(d,tr,before,tickNeedsUpdate):before;
   stats.DimNormalized++;
   return verified;
  }
  static List<Dimension> NativeABReachableDims(Transaction tr,params BlockTableRecord[] roots){
   var visited=new HashSet<ObjectId>();
   var todo=new Stack<ObjectId>(roots.Select(x=>x.ObjectId));
   var dims=new List<Dimension>();
   while(todo.Count>0){
    var id=todo.Pop();if(!visited.Add(id))continue;
    var block=tr.GetObject(id,OpenMode.ForRead) as BlockTableRecord;
    if(block==null||block.IsFromExternalReference||block.IsFromOverlayReference)continue;
    foreach(ObjectId eid in block){
     if(eid.IsErased)continue;
     var e=EditEntity(tr,eid,OpenMode.ForRead);
     if(e is Dimension d)dims.Add(d);
     else if(e is BlockReference br)todo.Push(br.BlockTableRecord);
    }
   }
   return dims;
  }
  // B only: preserve coordinates as well as the scalar DIM properties.
  // Moving a DIM between owners may leave its anonymous display block or
  // user-positioned MText at stale coordinates. Rebuild after the move.
  sealed class NativeABPlacement {
   public Point3d Text;
   public bool Default;
   public Point3d[] Points;
   public Extents3d Bounds;
   public double Glyph;
  }
  static Point3d[] NativeABLinearPoints(Dimension d){
   if(d is RotatedDimension r)return new[]{r.XLine1Point,r.XLine2Point,r.DimLinePoint};
   if(d is AlignedDimension a)return new[]{a.XLine1Point,a.XLine2Point,a.DimLinePoint};
   return new Point3d[0];
  }
  static NativeABPlacement CaptureNativeABPlacement(Dimension d,Transaction tr){
   return new NativeABPlacement{Text=d.TextPosition,Default=d.UsingDefaultTextPosition,
    Points=NativeABLinearPoints(d),Bounds=EditBounds(d),Glyph=DimGlyphHeight(d,tr)};
  }
  static double NativeABPositionTolerance(NativeABPlacement p){
   return Math.Max(1e-4,Math.Max(0,p.Glyph)*0.05);
  }
  static void AssertNativeABPlacement(Dimension d,Transaction tr,NativeABPlacement expected,string stage){
   var actual=CaptureNativeABPlacement(d,tr);
   double tol=NativeABPositionTolerance(expected);
   // Definition points must move exactly with the measured geometry.
   if(actual.Points.Length!=expected.Points.Length||actual.Points.Where((p,i)=>p.DistanceTo(expected.Points[i])>1e-4).Any())
    throw new System.Exception("AB B DIM definition points changed | "+stage+" | "+d.Handle);
   if(actual.Default!=expected.Default||actual.Text.DistanceTo(expected.Text)>tol)
    throw new System.Exception("AB B DIM text position mismatch | "+stage+" | "+d.Handle+" | expected="+expected.Text+" | actual="+actual.Text);
   // Also compare the actual rendered entity envelope. A stale anonymous
   // *D block can be wrong even if TextPosition itself is correct.
   double visualTol=Math.Max(tol,Math.Max(0,expected.Glyph)*0.5);
   if(actual.Bounds.MinPoint.DistanceTo(expected.Bounds.MinPoint)>visualTol||
      actual.Bounds.MaxPoint.DistanceTo(expected.Bounds.MaxPoint)>visualTol)
    throw new System.Exception("AB B DIM display bounds mismatch | "+stage+" | "+d.Handle+" | expected="+expected.Bounds+" | actual="+actual.Bounds);
  }
  static void TransformNativeABMergedDimension(Dimension d,Dimension source,Matrix3d xf,Transaction tr,Action<string> say){
   // Merge wrappers are translations. Keep a strict check rather than
   // silently approximating a rotated/scaled dimension envelope.
   if((Vector3d.XAxis.TransformBy(xf)-Vector3d.XAxis).Length>1e-9||
      (Vector3d.YAxis.TransformBy(xf)-Vector3d.YAxis).Length>1e-9||
      (Vector3d.ZAxis.TransformBy(xf)-Vector3d.ZAxis).Length>1e-9)
    throw new System.Exception("AB B unexpected non-translation sheet transform");
   var before=CaptureNativeABPlacement(source,tr);
   var expected=new NativeABPlacement{
    Text=before.Text.TransformBy(xf),Default=before.Default,
    Points=before.Points.Select(p=>p.TransformBy(xf)).ToArray(),
    Bounds=new Extents3d(before.Bounds.MinPoint.TransformBy(xf),before.Bounds.MaxPoint.TransformBy(xf)),Glyph=before.Glyph
   };
   d.TransformBy(xf);
   if(expected.Default){
    d.UsingDefaultTextPosition=true;
   }else{
    // Absolute WCS target calculated from source, not an incremental
    // offset. Prevent both missing translation and double translation.
    d.TextPosition=expected.Text;
    d.UsingDefaultTextPosition=false;
   }
   d.RecomputeDimensionBlock(true);
   if(expected.Default&&d.TextPosition.DistanceTo(expected.Text)>NativeABPositionTolerance(expected)){
    // Some Revit DIMs have a source position which the target engine
    // cannot recreate in default mode. Preserve the actual source
    // position as a manual override rather than letting the text jump.
    d.TextPosition=expected.Text;d.UsingDefaultTextPosition=false;
    d.RecomputeDimensionBlock(true);expected.Default=false;
    if(say!=null)say("AB B DIM DEFAULT POSITION RETAINED AS EXPLICIT | "+d.Handle);
   }
   AssertNativeABPlacement(d,tr,expected,"translated");
  }
  static void VerifyNativeABMergedDimPositions(Database db,Dictionary<string,NativeABPlacement> expected,Action<string> say){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    int count=0;
    foreach(ObjectId id in ms){
     if(id.IsErased)continue;
     var d=EditEntity(tr,id,OpenMode.ForRead) as Dimension;
     if(d==null)continue;
     NativeABPlacement state;
     if(!expected.TryGetValue(d.Handle.ToString(),out state))throw new System.Exception("AB B unexpected direct DIM on reopen | "+d.Handle);
     AssertNativeABPlacement(d,tr,state,"merged DWG reopen");count++;
     if(count%2000==0)say("AB B DIM POSITION REOPEN | "+count+"/"+expected.Count);
    }
    if(count!=expected.Count)throw new System.Exception("AB B merged DIM count mismatch | "+count+"/"+expected.Count);
    say("AB B DIM POSITION REOPEN OK | count="+count);
   }
  }
  // A/B-specific expansion: do not use Model C's DIM projection transform.
  // A scaled source block containing native DIM is retained as a block;
  // translating/rotating unit-scale DIM is allowed only with identical style.
  static List<ObjectId> ExpandNativeABBlock(Database db,Transaction tr,BlockTableRecord model,BlockReference br,EditStats stats,bool mergedB=false,Action<string> say=null){
   var definition=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
   if(definition.IsFromExternalReference||definition.IsFromOverlayReference)throw new System.Exception("AB cannot expand unbound Xref "+definition.Name);
   var source=EditDrawOrder(definition,tr);
   var output=new List<ObjectId>();
   if(source.Count>0){
    var map=new IdMapping();db.DeepCloneObjects(new ObjectIdCollection(source.ToArray()),model.ObjectId,map,false);
    var mapped=EditMap(map);
    foreach(ObjectId old in source){
     ObjectId id;if(!mapped.TryGetValue(old,out id))throw new System.Exception("AB block child clone failed");
     var e=EditEntity(tr,id,OpenMode.ForWrite);
     if(e==null||e.OwnerId!=model.ObjectId)throw new System.Exception("AB invalid cloned entity");
     InheritBlockStyle(e,br);
     if(e is Dimension d){
      var sourceDim=EditEntity(tr,old,OpenMode.ForRead) as Dimension;
      if(sourceDim==null||!DimNear(Vector3d.XAxis.TransformBy(br.BlockTransform).Length,1))
       throw new System.Exception("AB scaled DIM must remain in source block");
      var before=CaptureNativeABDim(sourceDim,tr);
      if(mergedB)TransformNativeABMergedDimension(d,sourceDim,br.BlockTransform,tr,say);
      else d.TransformBy(br.BlockTransform);
      AssertNativeABDim(d,tr,before,false);
     }else EditTransform(e,br.BlockTransform,tr);
     RepairEditableRaster(e,tr);output.Add(id);
    }
   }
   if(!br.IsWriteEnabled)br.UpgradeOpen();br.Erase();stats.Expanded++;
   return output;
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
   if(!DimNear(Vector3d.XAxis.TransformBy(br.BlockTransform).Length,1)&&b.Cast<ObjectId>().Any(id=>!id.IsErased&&tr.GetObject(id,OpenMode.ForRead) is Dimension)){
    say("AB RETAIN SCALED DIM BLOCK | "+br.Handle+" | "+b.Name);
    return true;
   }
   return false;
  }
  static void NativeABEntity(Database db,Transaction tr,BlockTableRecord ms,ObjectId id,List<NativeView> views,EditStats stats,Action<string> say,int depth,bool preserveBlocks=false){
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
     try{children=ExpandNativeABBlock(db,tr,ms,br,stats);}
     catch(Autodesk.AutoCAD.Runtime.Exception ex){
      throw new System.Exception("AB expansion rejected | "+label+" | "+ex.ErrorStatus,ex);
     }
     foreach(var child in children)NativeABEntity(db,tr,ms,child,views,stats,say,depth+1);
     return;
    }else say("AB RETAIN HIDDEN/FROZEN BLOCK | "+br.Handle+" | layer="+br.Layer);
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
   var dimStates=new Dictionary<string,NativeABDimState>(StringComparer.OrdinalIgnoreCase);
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
     foreach(ObjectId id in paper){
      var vp=tr.GetObject(id,OpenMode.ForRead) as Viewport;
      if(vp!=null&&id!=overall&&vp.Number!=1&&vp.Height>0&&vp.ViewHeight>0)views.Add(new NativeView{Vp=vp,Frozen=new HashSet<ObjectId>(vp.GetFrozenLayers().Cast<ObjectId>())});
     }
     foreach(ObjectId id in EditDrawOrder(ms,tr))NativeABEntity(db,tr,ms,id,views,stats,say,0,preserveBlocks);
     expected=NativeABHandles(stats.Order,tr,true);
     NativeABAssertInventory(expected,NativeABHandles(ms.Cast<ObjectId>(),tr),"before save model");
     if(preserveBlocks)NativeABAssertInventory(original.Model,expected,"safe retry original model");
     if(stats.Order.Count>0){
      var order=(DrawOrderTable)tr.GetObject(ms.DrawOrderTableId,OpenMode.ForRead);
      var groups=new List<List<ObjectId>>{stats.Order};
      if(FindOrderMismatches(order.GetFullDrawOrder(0),groups).Count!=0){
       order.UpgradeOpen();
       order.SetRelativeDrawOrder(new ObjectIdCollection(stats.Order.ToArray()));
       if(FindOrderMismatches(order.GetFullDrawOrder(0),groups).Count!=0)
        throw new System.Exception("AB relative draw order repair failed | "+layoutName);
      }
     }
     // Standardize root DimStyleTableRecords directly (Dimscale=1, Dimlfac=1 on
     // metric DBs, native _ArchTick, Dimexe==Dimdle, clean Dimgap) before
     // capturing/preserving native dimensions.
     NormalizeNativeABDimStyles(db,tr,say);
     // Include dimensions inside retained source blocks, not just direct
     // Model/Paper entities. Do not edit external Xrefs or global styles.
     foreach(var d in NativeABReachableDims(tr,ms,paper)){
      dimStates.Add(d.Handle.ToString(),PreserveNativeABDim(d,tr,stats));
     }
     NativeABAssertInventory(original.Paper,NativeABHandles(paper.Cast<ObjectId>(),tr),"before save paper");
     tr.Commit();
    }});
    db.SaveAs(temp,version);
   }
   // Verify inventory and DIM in the same independently reopened database.
   // No reduction in the checks, only one fewer native DWG read.
   using(var check=Open(temp))using(var tr=check.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(check.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var ld=(DBDictionary)tr.GetObject(check.LayoutDictionaryId,OpenMode.ForRead);
    var layout=(Layout)tr.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
    NativeABAssertInventory(expected,NativeABHandles(ms.Cast<ObjectId>(),tr),"reopen model");
    NativeABAssertInventory(original.Paper,NativeABHandles(paper.Cast<ObjectId>(),tr),"reopen paper");
    int checkedDims=0;
    foreach(var d in NativeABReachableDims(tr,ms,paper)){
     NativeABDimState state;
     if(!dimStates.TryGetValue(d.Handle.ToString(),out state))throw new System.Exception("AB unexpected persisted DIM | "+d.Handle);
     AssertNativeABDim(d,tr,state,false);
     checkedDims++;
    }
    if(checkedDims!=dimStates.Count)throw new System.Exception("AB persisted DIM count mismatch");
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
     if(preserveBlocks)say("AB SAFE SOURCE | "+layoutName+" | retained original model blocks; native DIM style and bold ticks only");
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
  // Fast B path: a bounded session amortizes Core Console startup, but
  // each request uses a fresh side database and an independent candidate.
  // On any failure, retire the whole process before the existing isolated
  // three-attempt recovery. No parallel native API calls in one database.
#if CSE_CORE
  sealed class NativeABSession:IDisposable {
   public string Root,Plan,Trace;
   public System.Diagnostics.Process Child;
   public int Count;
   public readonly object Gate=new object();
   public NativeABSession(string dir,Action<string> say){
    Root=Directory.CreateDirectory(Path.Combine(dir,"BF"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
    Plan=Path.Combine(Root,"session.txt");Trace=Path.Combine(Root,"active_merge.log");
    string boot=Path.Combine(Root,"BOOT.dwg"),script=Path.Combine(Root,"run.scr"),console=Path.Combine(Root,"console.log");
    string exe=System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
    if(!Path.GetFileName(exe).Equals("accoreconsole.exe",StringComparison.OrdinalIgnoreCase))throw new System.Exception("Fast B worker requires Core Console");
    string appRoot=Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(typeof(Processor).Assembly.Location)).FullName).FullName;
    if(!Directory.Exists(Path.Combine(appRoot,"AP.CSE.Headless.bundle")))throw new System.Exception("Fast B AppBundle missing");
    using(var db=new Database(true,true))db.SaveAs(boot,DwgVersion.AC1032);
    File.WriteAllText(Plan,"AB_SESSION_V1");
    File.WriteAllText(script,"CSEHEADLESS\r\n_.QUIT\r\n_Y\r\n",System.Text.Encoding.ASCII);
    var psi=new System.Diagnostics.ProcessStartInfo(exe,"/i \""+boot+"\" /al \""+appRoot+"\" /s \""+script+"\""){
     UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
     StandardOutputEncoding=System.Text.Encoding.Unicode,StandardErrorEncoding=System.Text.Encoding.Unicode};
    psi.EnvironmentVariables["CSE_JOB"]=Plan;psi.EnvironmentVariables["CSE_ACTIVE_LAYOUT_PLAN"]=Plan;
    psi.EnvironmentVariables["CSE_AB_PREPARE_PLAN"]=Plan;psi.EnvironmentVariables["CSE_AB_SESSION_PLAN"]=Plan;
    psi.EnvironmentVariables["CSE_ACTIVE_PARENT_PID"]=System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
    Child=System.Diagnostics.Process.Start(psi);
    if(Child==null)throw new System.Exception("Cannot start fast B worker");
    try{
     System.Diagnostics.DataReceivedEventHandler receive=(sender,e)=>{if(e.Data!=null)lock(Gate){try{File.AppendAllText(console,e.Data+Environment.NewLine);}catch(IOException){}}};
     Child.OutputDataReceived+=receive;Child.ErrorDataReceived+=receive;Child.BeginOutputReadLine();Child.BeginErrorReadLine();
     say("AB B FAST SESSION START | "+Root);
    }catch{Dispose();throw;}
   }
   public bool Reusable(string dir){
    if(Child==null||Child.HasExited||Count>=16||!string.Equals(Path.GetDirectoryName(Root),dir,StringComparison.OrdinalIgnoreCase))return false;
    Child.Refresh();return Child.PrivateMemorySize64<1536L*1024*1024;
   }
   public bool Prepare(string path,string layout,DwgVersion version,Action<string> say,bool injectExit){
    string candidate=Path.Combine(Path.GetDirectoryName(path),"BF"+Guid.NewGuid().ToString("N").Substring(0,10)+".dwg");
    string request=Path.Combine(Root,"request.txt"),plan=Path.Combine(Root,"sheet"+(++Count).ToString("D3")+".txt");
    string result=plan+".result",localLog=plan+".log";
    bool keep=false;
    try{
     File.WriteAllLines(plan,new[]{Path.GetFullPath(path),candidate,layout,version.ToString(),"0",injectExit?"EXIT_TEST":"NORMAL"});
     File.WriteAllText(request+".tmp",plan);File.Move(request+".tmp",request);
     var clock=System.Diagnostics.Stopwatch.StartNew();var last=TimeSpan.Zero;
     while(!Child.HasExited&&clock.Elapsed<TimeSpan.FromMinutes(10)&&!File.Exists(result)){
      if(clock.Elapsed-last>=TimeSpan.FromSeconds(15)){
       last=clock.Elapsed;say("AB B FAST SESSION BUSY | "+layout+" | "+(int)clock.Elapsed.TotalSeconds+"s");
      }
      System.Threading.Thread.Sleep(100);
     }
     if(File.Exists(localLog)){
      foreach(var line in File.ReadLines(localLog).Where(x=>x.Contains("AB SAFE SOURCE | ")||x.Contains("AB EDITABLE SOURCE | ")||x.Contains("AB DIM REOPEN VERIFIED | ")))say(line);
     }
     if(!File.Exists(result)||!File.ReadAllText(result).StartsWith("SUCCESS |",StringComparison.Ordinal)||!File.Exists(candidate)){
      say("AB B FAST SESSION REJECTED | "+layout+" | "+Root);
      return false;
     }
     // Candidate was independently verified and all its CAD handles closed.
     // Leave replacement outside any native-error recovery catch.
     File.Replace(candidate,path,null);keep=true;
     say("AB B FAST SESSION PASS | "+layout+" | session sheets="+Count+" | ms="+clock.ElapsedMilliseconds);
     return true;
    }finally{
     if(!keep&&File.Exists(candidate)){
      // A timed-out worker may still be writing. Stop before cleanup.
      Dispose();File.Delete(candidate);
     }
    }
   }
   public void Dispose(){
    var p=Child;Child=null;if(p==null)return;
    try{
     if(!p.HasExited){
      File.WriteAllText(Path.Combine(Root,"stop.txt"),"STOP");
      if(!p.WaitForExit(2000)){p.Kill();if(!p.WaitForExit(10000))throw new System.Exception("Cannot stop B session | "+Root);}
     }
    }finally{p.Dispose();}
   }
  }
  static NativeABSession nativeABSession;
#endif
  static void CloseNativeABSession(){
#if CSE_CORE
   var session=nativeABSession;nativeABSession=null;if(session!=null)session.Dispose();
#endif
  }
  static string PrepareFastNativeABSheet(string path,string layout,DwgVersion version,Action<string> say,bool injectExit=false){
#if CSE_CORE
   string dir=Path.GetDirectoryName(Path.GetFullPath(path));
   if(nativeABSession==null||!nativeABSession.Reusable(dir)){
    CloseNativeABSession();
    nativeABSession=new NativeABSession(dir,say);
   }
   if(nativeABSession.Prepare(path,layout,version,say,injectExit))return path;
   CloseNativeABSession();
   say("AB B FAST RECOVERY | "+layout+" | isolated worker");
#endif
   return PrepareIsolatedNativeABSheet(path,layout,version,say);
  }
  static void RunNativeABSession(string plan,Action<string> say){
   string dir=Path.GetDirectoryName(plan),request=Path.Combine(dir,"request.txt");
   var idle=System.Diagnostics.Stopwatch.StartNew();int count=0;
   while(!File.Exists(Path.Combine(dir,"stop.txt"))&&count<16&&idle.Elapsed<TimeSpan.FromMinutes(2)){
    if(!File.Exists(request)){System.Threading.Thread.Sleep(100);continue;}
    string item=File.ReadAllText(request);File.Delete(request);
    if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(item)),dir,StringComparison.OrdinalIgnoreCase))
     throw new System.Exception("Invalid B session request");
    string result=item+".result",local=item+".log";
    Action<string> report=t=>File.AppendAllText(local,t+Environment.NewLine);
    try{
     RunNativeABSheetPlan(item,report);
     File.WriteAllText(result+".tmp","SUCCESS | AB SHEET PREPARED");File.Move(result+".tmp",result);
     count++;idle.Restart();
    }catch(System.Exception ex){
     report(ex.ToString());
     File.WriteAllText(result+".tmp","FAILED | "+ex);File.Move(result+".tmp",result);
     // Never reuse a worker that encountered a failed native operation.
     return;
    }
   }
   say("AB B FAST SESSION COMPLETE | sheets="+count);
  }
  // Model B prepares each sheet in a disposable Core Console. A native
  // crash must not terminate the parent job or corrupt the packed source.
  // All attempts work on a sibling copy so relative image paths stay valid.
  static string PrepareIsolatedNativeABSheet(string path,string layoutName,DwgVersion version,Action<string> say,bool injectExit=false){
#if CSE_CORE
   string exe=System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
   if(!Path.GetFileName(exe).Equals("accoreconsole.exe",StringComparison.OrdinalIgnoreCase))
    throw new System.Exception("Mode B sheet worker requires Core Console");
   string dir=Path.GetDirectoryName(Path.GetFullPath(path));
   string appRoot=Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(typeof(Processor).Assembly.Location)).FullName).FullName;
   if(!Directory.Exists(Path.Combine(appRoot,"AP.CSE.Headless.bundle")))throw new System.Exception("Mode B sheet worker AppBundle missing");
   for(int attempt=0;attempt<3;attempt++){
    string folder=Directory.CreateDirectory(Path.Combine(dir,"BP"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
    string boot=Path.Combine(folder,"BOOT.dwg"),plan=Path.Combine(folder,"prepare.txt"),script=Path.Combine(folder,"run.scr");
    string state=Path.Combine(folder,"state.txt"),trace=Path.Combine(folder,"active_merge.log"),console=Path.Combine(folder,"console.log");
    string candidate=Path.Combine(dir,"BP"+Guid.NewGuid().ToString("N").Substring(0,10)+".dwg");
    try{
     using(var db=new Database(true,true))db.SaveAs(boot,DwgVersion.AC1032);
     File.WriteAllLines(plan,new[]{Path.GetFullPath(path),candidate,layoutName,version.ToString(),attempt.ToString(),injectExit&&attempt==0?"EXIT_TEST":"NORMAL"});
     File.WriteAllText(script,"CSEHEADLESS\r\n_.QUIT\r\n_Y\r\n",System.Text.Encoding.ASCII);
     var psi=new System.Diagnostics.ProcessStartInfo(exe,"/i \""+boot+"\" /al \""+appRoot+"\" /s \""+script+"\""){
      UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true,
      RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.Unicode,StandardErrorEncoding=System.Text.Encoding.Unicode};
     psi.EnvironmentVariables["CSE_JOB"]=plan;
     psi.EnvironmentVariables["CSE_ACTIVE_LAYOUT_PLAN"]=plan;
     psi.EnvironmentVariables["CSE_AB_PREPARE_PLAN"]=plan;
     psi.EnvironmentVariables["CSE_ACTIVE_PARENT_PID"]=System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
     say("AB B SHEET WORKER START | "+layoutName+" | attempt="+(attempt+1)+" | "+folder);
     int exit=-1;bool timedOut=false;
     using(var child=System.Diagnostics.Process.Start(psi)){
      if(child==null)throw new System.Exception("Cannot start Mode B sheet worker");
      var gate=new object();
      System.Diagnostics.DataReceivedEventHandler receive=(sender,e)=>{if(e.Data!=null)lock(gate){try{File.AppendAllText(console,e.Data+Environment.NewLine);}catch(IOException){}}};
      child.OutputDataReceived+=receive;child.ErrorDataReceived+=receive;child.BeginOutputReadLine();child.BeginErrorReadLine();
      var clock=System.Diagnostics.Stopwatch.StartNew();var last=TimeSpan.Zero;TimeSpan? done=null;
      try{
       while(!child.WaitForExit(250)){
        string status="";try{if(File.Exists(state))status=File.ReadAllText(state);}catch(IOException){}
        if(status.StartsWith("SUCCESS |",StringComparison.Ordinal)||status.StartsWith("FAILED",StringComparison.Ordinal)){
         if(!done.HasValue)done=clock.Elapsed;
         if(clock.Elapsed-done.Value>TimeSpan.FromSeconds(10)){child.Kill();child.WaitForExit(10000);break;}
        }
        if(clock.Elapsed-last>=TimeSpan.FromSeconds(15)){
         last=clock.Elapsed;string tail="";try{if(File.Exists(trace))tail=File.ReadLines(trace).LastOrDefault()??"";}catch(IOException){}
         say("AB B SHEET WORKER BUSY | "+layoutName+" | "+(int)clock.Elapsed.TotalSeconds+"s | "+tail);
        }
        if(clock.Elapsed>TimeSpan.FromMinutes(10)){timedOut=true;break;}
       }
      }finally{if(!child.HasExited){try{child.Kill();child.WaitForExit(10000);}catch(System.Exception){}}}
      if(!child.HasExited)throw new System.Exception("Cannot close Mode B sheet worker | "+folder);
      exit=child.ExitCode;
     }
     string result=File.Exists(state)?File.ReadAllText(state):"NO RESULT";
     if(File.Exists(trace)){
      foreach(var line in File.ReadLines(trace).Where(x=>x.Contains("AB SAFE SOURCE | ")))say(line);
     }
     if(!timedOut&&result.StartsWith("SUCCESS |",StringComparison.Ordinal)&&File.Exists(candidate)){
      // Child already reopened and verified the candidate. No source change
      // occurs before this atomic replacement; publication errors propagate.
      File.Replace(candidate,path,null);
      if(attempt>0)say("AB SAFE SOURCE | "+layoutName+" | isolated recovery attempt "+(attempt+1)+"; original page setup retained"+(attempt==2?"; optional DIM/editable processing skipped":"; source blocks retained"));
      say("AB B SHEET WORKER PASS | "+layoutName+" | attempt="+(attempt+1));
      return path;
     }
     say("AB B SHEET WORKER FAILED | "+layoutName+" | attempt="+(attempt+1)+" | exit="+exit+" | timeout="+timedOut+" | "+result+" | "+folder);
    }finally{if(File.Exists(candidate))File.Delete(candidate);}
   }
   throw new System.Exception("Model B cannot normalize sheet safely after three isolated attempts | "+layoutName+" | Recovery: "+dir);
#else
   throw new System.Exception("Mode B isolated preparation requires the headless worker");
#endif
  }
  static void RunNativeABSheetPlan(string plan,Action<string> say){
   var fields=File.ReadAllLines(plan);
   if(fields.Length!=6)throw new System.Exception("Invalid Mode B sheet plan");
   string source=fields[0],candidate=fields[1],layout=fields[2];
   var version=(DwgVersion)Enum.Parse(typeof(DwgVersion),fields[3]);
   int mode=int.Parse(fields[4]);if(mode<0||mode>2)throw new System.Exception("Invalid Mode B preparation mode");
   File.Copy(source,candidate,false);
   say("AB B NORMALIZE BEGIN | "+layout+" | fit="+(mode==0));
   string normalized=Normalize(candidate,layout,version,say,mode==0);
   if(!string.Equals(Path.GetFullPath(normalized),Path.GetFullPath(candidate),StringComparison.OrdinalIgnoreCase))
    throw new System.Exception("Unexpected normalized candidate path");
   say("AB B NORMALIZE OK | "+layout);
   if(fields[5]=="EXIT_TEST"&&mode==0){
    // Controlled process exit used only by the synthetic preflight fixture.
    // Source remains unchanged and the parent must reject this candidate.
    say("AB B TEST EXIT BEFORE EDITABLE");Environment.Exit(73);
   }
   if(mode==0){
    say("AB B EDITABLE BEGIN | "+layout);
    PrepareEditableLayoutFile(candidate,layout,version,say);
   }else if(mode==1){
    say("AB B SAFE EDITABLE BEGIN | "+layout);
    string temp=Path.Combine(Path.GetDirectoryName(candidate),"BS"+Guid.NewGuid().ToString("N").Substring(0,10)+".dwg");
    try{
     var original=NativeABReadInventory(candidate,layout);
     PrepareNativeABCandidate(candidate,temp,layout,version,original,true,say);
     File.Replace(temp,candidate,null);
    }finally{if(File.Exists(temp))File.Delete(temp);}
   }
   NativeABReadInventory(candidate,layout);
   say("AB B CANDIDATE REOPEN OK | "+layout);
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
  static List<NativeABGroup> ExpandNativeLayoutMerge(Database db,List<LayerAndLayout> parts,Action<string> say,Dictionary<string,NativeABPlacement> expectedDims){
   var groups=new List<NativeABGroup>();
   // Expand after all layout tabs are created, BEFORE the sole viewport
   // activation pass. Preserve each sheet's layer ownership and draw order.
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
     foreach(var id in ExpandNativeABBlock(db,tr,ms,wrapper,stats,true,say)){
      var e=EditEntity(tr,id,OpenMode.ForWrite);
      ObjectId layerId,oldId=e.LayerId;
      if(!g.Layers.TryGetValue(oldId,out layerId)){layerId=NativeABLayer(db,tr,oldId,i+1);g.Layers.Add(oldId,layerId);}
      e.LayerId=layerId;g.Order.Add(id);
      if(e is Dimension dim)expectedDims.Add(dim.Handle.ToString(),CaptureNativeABPlacement(dim,tr));
     }
     say("AB B DIRECT MODEL "+(i+1)+"/"+parts.Count+" | "+g.Name+" | entities="+g.Order.Count+" | layers="+g.Layers.Count+" | registered layer properties verified");
    }
    if(owners.Count!=0)throw new System.Exception("Unmatched Model B wrapper");
    say("AB B EXPANSION COMMIT BEGIN | entities="+groups.Sum(g=>g.Order.Count));
    tr.Commit();
   }});
   say("AB B EXPANSION COMMIT OK");
   // Sheet envelopes are disjoint; cross-sheet stacking order has no
   // graphical meaning. Scan once and repair only incorrect local order.
   // Avoid one unconditional native sort of hundreds of thousands of IDs.
   InDb(db,()=>FixSheetDrawOrder(db,groups.Select(g=>g.Order).ToList(),say));
   return groups;
  }
  // Combine original viewport freeze and native entity isolation in a
  // single native call, while the owning layout is already current.
  static ObjectIdCollection NativeABCombinedFreeze(Transaction tr,Viewport vp,NativeABGroup group,HashSet<ObjectId> all, IEnumerable<ObjectId> original){
   var frozen=new HashSet<ObjectId>(original);
   var mine=new HashSet<ObjectId>(group.Layers.Values);
   var combined=new HashSet<ObjectId>(frozen);
   combined.UnionWith(all.Where(id=>!mine.Contains(id)));
   foreach(var pair in group.Layers){
    if(frozen.Contains(pair.Key))combined.Add(pair.Value);
    var old=(LayerTableRecord)tr.GetObject(pair.Key,OpenMode.ForRead);
    var layer=(LayerTableRecord)tr.GetObject(pair.Value,OpenMode.ForWrite);
    CopyNativeABViewportOverrides(old,layer,vp.ObjectId);
   }
   return new ObjectIdCollection(combined.ToArray());
  }
  static void VerifyNativeLayoutIsolation(Database db,Action<string> say=null){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var ranges=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);
    int count=0;
    foreach(ObjectId id in ms){
     var e=EditEntity(tr,id,OpenMode.ForRead);
     if(e==null||!e.Layer.StartsWith(NativeABLayerPrefix,StringComparison.Ordinal))throw new System.Exception("Model B entity lacks direct sheet layer ownership");
     int pos=e.Layer.IndexOf('_',NativeABLayerPrefix.Length);
     if(pos<0)throw new System.Exception("Invalid Model B sheet layer");
     string group=e.Layer.Substring(0,pos);
     Extents3d current;
     var ex=EditBounds(e);
     if(ranges.TryGetValue(group,out current)){current.AddExtents(ex);ranges[group]=current;}else ranges.Add(group,ex);
     if(++count%10000==0&&say!=null)say("AB B REOPEN ISOLATION CHECK | entities="+count);
    }
    var sorted=ranges.Values.OrderBy(x=>x.MinPoint.X).ToList();
    for(int i=1;i<sorted.Count;i++)if(sorted[i].MinPoint.X<sorted[i-1].MaxPoint.X-1e-6)throw new System.Exception("Direct Model B sheet extents overlap");
    if(say!=null)say("AB B REOPEN ISOLATION OK | entities="+count+" | groups="+ranges.Count);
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
  static void NativeABPlacementProbe(Action<string> say){
   string folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"AP_B_DIM_POS_"+Guid.NewGuid().ToString("N"))).FullName;
   string path=Path.Combine(folder,"fixture.dwg");
   var expected=new Dictionary<string,NativeABPlacement>(StringComparer.OrdinalIgnoreCase);
   try{
    using(var db=new Database(true,true)){
     InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForWrite);
      var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
      var def=new BlockTableRecord{Name="AP_B_POSITION_FIXTURE",Origin=Point3d.Origin};
      var defId=bt.Add(def);tr.AddNewlyCreatedDBObject(def,true);
      foreach(bool manual in new[]{false,true})foreach(double angle in new[]{0.0,Math.PI/2}){
       var p=new Point3d(1000,2000,0);var dir=new Vector3d(Math.Cos(angle),Math.Sin(angle),0);
       var perp=new Vector3d(-dir.Y,dir.X,0);
       var d=new RotatedDimension(angle,p,p+dir*1000,p+dir*500+perp*300,"",db.Dimstyle);
       def.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
       d.Dimscale=50;d.Dimtxt=2.5;d.Dimtad=1;d.Dimgap=0.625;d.Dimtsz=1.25;d.Dimtmove=2;
       d.RecomputeDimensionBlock(true);
       if(manual){d.TextPosition=p+dir*300+perp*600;d.UsingDefaultTextPosition=false;d.RecomputeDimensionBlock(true);}
       PreserveNativeABDim(d,tr,new EditStats());
      }
      var br=new BlockReference(new Point3d(8500000,-4300000,0),defId);
      ms.AppendEntity(br);tr.AddNewlyCreatedDBObject(br,true);
      foreach(var id in ExpandNativeABBlock(db,tr,ms,br,new EditStats(),true,say)){
       var d=(Dimension)tr.GetObject(id,OpenMode.ForRead);
       expected.Add(d.Handle.ToString(),CaptureNativeABPlacement(d,tr));
      }
      if(expected.Count!=4)throw new System.Exception("AB B placement fixture count mismatch");
      tr.Commit();
     }});
     db.SaveAs(path,DwgVersion.AC1032);
    }
    using(var check=Open(path))VerifyNativeABMergedDimPositions(check,expected,say);
    say("PASS: B large translation of horizontal/vertical automatic/manual DIM, persisted text position and display envelope");
   }finally{Directory.Delete(folder,true);}
  }
  static void NativeABDimProbe(Action<string> say){
   NativeABAffineProbe(say);
   NativeABRecoveryProbe(say);
   using(var db=new Database(true,true)){
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     // Regression values taken from the actual KC.01.02 DIMCHECK:
     // fixed Arial 250, DIMSCALE 304.8, source DIMGAP .0328084.
     double reported=NativeABGap(0.0328084,304.8,250,250,255.065,false);
     if(!DimNear(reported,75.0/304.8)||!DimNear(reported*304.8,75.0)||
        !DimNear(NativeABGap(-0.0328084,304.8,250,250,255.065,false),-75.0/304.8)||
        !DimNear(NativeABGap(0.3,304.8,250,250,255.065,false),0.3)||
        !DimNear(NativeABGap(0.0328084,0,250,250,255.065,true),0.0328084))
      throw new System.Exception("AB reported fixed-height DIMGAP fixture failed");
     foreach(double scale in new[]{1.0,10.0,20.0,25.0,50.0,100.0,200.0,304.8}){
      var d=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(1000,0,0),new Point3d(500,300,0),"<> mm",db.Dimstyle);
      ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
      d.Annotative=AnnotativeStates.False;d.Dimtxt=2.5;d.Dimscale=scale;d.Dimlfac=0.5;d.Dimtsz=1.25;d.Dimexe=1;d.Dimexo=1;d.Dimgap=0.05;d.Dimtad=1;
      d.RecomputeDimensionBlock(true);
      PreserveNativeABDim(d,tr,new EditStats());
      double modelTxt=2.5*scale;
      if(!DimNear(d.Dimgap,0.30*modelTxt)||!DimNear(d.Dimscale,1)||!DimNear(d.Dimtxt,modelTxt)||!DimNear(d.Dimlfac,0.5)||
       !DimNear(d.Dimasz,0.50*modelTxt)||!DimNear(d.Dimdle,d.Dimexe)||!DimNear(d.Dimexe,1.0*scale)||!ArrowSignature(d,tr).Contains(ArchTickName))
       throw new System.Exception("AB preserved native DIM fixture failed "+scale);
     }
     // Actual fixed-height style fixture, not just scalar arithmetic.
     var tt=(TextStyleTable)tr.GetObject(db.TextStyleTableId,OpenMode.ForWrite);
     var font=new TextStyleTableRecord{Name="AP_AB_FIXED_250",FileName="txt.shx",TextSize=250};
     var fontId=tt.Add(font);tr.AddNewlyCreatedDBObject(font,true);
     foreach(double angle in new[]{0.0,Math.PI/2}){
      var p=new Point3d(100,-18348.7,0);var dir=new Vector3d(Math.Cos(angle),Math.Sin(angle),0);
      var normal=new Vector3d(-dir.Y,dir.X,0);
      var linePoint=p+normal*400;
      var d=new RotatedDimension(angle,p,p+dir*1200,linePoint,"",db.Dimstyle);
      ms.AppendEntity(d);tr.AddNewlyCreatedDBObject(d,true);
      using(var data=d.GetDimstyleData()){data.Dimtxsty=fontId;d.SetDimstyleData(data);}
      d.Annotative=AnnotativeStates.False;d.Dimscale=304.8;d.Dimtxt=255.065;d.Dimlfac=1;
      d.Dimtsz=0.393701;d.Dimexe=0.393701;d.Dimgap=0.0328084;d.Dimtad=1;
      d.UsingDefaultTextPosition=true;d.RecomputeDimensionBlock(true);
      PreserveNativeABDim(d,tr,new EditStats());
      double distance=Math.Abs((d.TextPosition-d.DimLinePoint).DotProduct(normal));
      if(!DimNear(d.Dimgap,75.0)||!DimNear(d.Dimscale,1)||!DimNear(d.Dimtxt,250)||!DimNear(d.Dimdle,d.Dimexe)||!DimNear(d.Dimexe,0.393701*304.8)||
         !DimNear(d.Dimasz,0.393701*304.8)||!ArrowSignature(d,tr).Contains(ArchTickName)||!DimNear(RawDimLength(d).Value,1200)||distance>1000)
       throw new System.Exception("AB real reported-scale DIM position fixture failed | distance="+DimNum(distance));
     }
     tr.Abort();
    }});
   }
   // Revit mm drawing exported with DIMSCALE=304.8 & DIMLFAC=304.8 on root DimStyle:
   // verify both exported dim AND a brand-new dim drawn with that root DimStyle match cleanly.
   using(var db=new Database(true,true)){
    db.Insunits=UnitsValue.Millimeters;
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var tt=(TextStyleTable)tr.GetObject(db.TextStyleTableId,OpenMode.ForWrite);
     var font=new TextStyleTableRecord{Name="AP_REVIT_FIXED_250",FileName="txt.shx",TextSize=250};
     var fontId=tt.Add(font);tr.AddNewlyCreatedDBObject(font,true);
     var dst=(DimStyleTable)tr.GetObject(db.DimStyleTableId,OpenMode.ForWrite);
     var ds=new DimStyleTableRecord{Name="AP_REVIT_3048",Dimlfac=304.8,Dimscale=304.8,Dimtxt=255.065,Dimtsz=0.393701,Dimexe=0.393701,Dimdle=0,Dimgap=0.0328084,Dimtxsty=fontId};
     var dsid=dst.Add(ds);tr.AddNewlyCreatedDBObject(ds,true);
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
     var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     var d1=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(6050,0,0),new Point3d(3025,400,0),"",dsid);
     var d2=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(6050,0,0),new Point3d(3025,800,0),"",db.Dimstyle){Dimlfac=304.8};
     ms.AppendEntity(d1);tr.AddNewlyCreatedDBObject(d1,true);
     ms.AppendEntity(d2);tr.AddNewlyCreatedDBObject(d2,true);
     NormalizeNativeABDimStyles(db,tr,say);
     PreserveNativeABDim(d1,tr,new EditStats());
     PreserveNativeABDim(d2,tr,new EditStats());
     var dNew=new RotatedDimension(0,new Point3d(0,0,0),new Point3d(6050,0,0),new Point3d(3025,1200,0),"",dsid);
     ms.AppendEntity(dNew);tr.AddNewlyCreatedDBObject(dNew,true);
     dNew.RecomputeDimensionBlock(true);
     var dsCheck=(DimStyleTableRecord)tr.GetObject(dsid,OpenMode.ForRead);
     if(!DimNear(dsCheck.Dimscale,1)||!DimNear(dsCheck.Dimlfac,1)||!DimNear(dsCheck.Dimtxt,250)||
        !DimNear(dsCheck.Dimdle,dsCheck.Dimexe)||!DimNear(dsCheck.Dimgap,75)||DimArrowName(dsCheck.Dimblk,tr)!=ArchTickName||
        !DimNear(d1.Dimscale,1)||!DimNear(d1.Dimlfac,1)||!DimNear(d2.Dimlfac,1)||
        !DimNear(dNew.Dimscale,1)||!DimNear(dNew.Dimlfac,1)||!DimNear(dNew.Dimdle,dNew.Dimexe)||
        !ArrowSignature(dNew,tr).Contains(ArchTickName)||!DimNear(RawDimLength(dNew).Value*dNew.Dimlfac,6050))
      throw new System.Exception("AB root DimStyle normalization & new-dim parity fixture failed");
     tr.Abort();
    }});
   }
   // Genuine Feet drawing must retain DIMLFAC=304.8.
   using(var db=new Database(true,true)){
    db.Insunits=UnitsValue.Feet;
    InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
     var dst=(DimStyleTable)tr.GetObject(db.DimStyleTableId,OpenMode.ForWrite);
     var ds=new DimStyleTableRecord{Name="AP_GENUINE_FEET",Dimlfac=304.8};
     var dsid=dst.Add(ds);tr.AddNewlyCreatedDBObject(ds,true);
     NormalizeRevitUnitDimLfac(db,tr,say);
     var dsCheck=(DimStyleTableRecord)tr.GetObject(dsid,OpenMode.ForRead);
     if(!DimNear(dsCheck.Dimlfac,304.8))throw new System.Exception("Feet drawing DIMLFAC guard failed");
     tr.Abort();
    }});
   }
   say("PASS: A/B unit overall scale, fixed-height 250 / scale 304.8 gap regression, preserved measurement factor and equal tick extensions");
  }
 }
}
