using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
namespace CadSheetExport {
 public partial class Processor {
#if !CSE_CORE
  [Autodesk.AutoCAD.Runtime.CommandMethod("CSEPROBE",Autodesk.AutoCAD.Runtime.CommandFlags.Session)]
#endif
  public void Probe(){ProbeFor("ALL");} static void ProbeFor(string mode){
   string work=Environment.GetEnvironmentVariable("CSE_PROBE_DIR");
   if(string.IsNullOrWhiteSpace(work)||!Directory.Exists(work))return;
   string result=Path.Combine(work,"probe.result"),log=Path.Combine(work,"probe.log");
   string folder=Directory.CreateDirectory(Path.Combine(work,"PROBE_"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
   try{
    File.AppendAllText(log,DateTime.Now.ToString("o")+" | "+typeof(Processor).Assembly.Location+" | "+Environment.Version+Environment.NewLine);
    var test=new List<SheetItem>();
    for(int i=0;i<2;i++){
     string source=Path.Combine(folder,"P"+i+".dwg");
     using(var db=new Database(true,true)){
      using(var tr=db.TransactionManager.StartTransaction()){
       var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
       var ms=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
       var line=new Line(new Point3d(0,0,0),new Point3d(100+i,50+i,0));
       ms.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);tr.Commit();
      }
      db.SaveAs(source,DwgVersion.AC1032);
     }
     string packed=Path.Combine(folder,"S"+i+".dwg");
     new LinkPack(folder,DwgVersion.AC1032,t=>File.AppendAllText(log,t+Environment.NewLine)).Publish(source,packed,"P"+i);
     ValidateFlattened(packed,"PROBE-"+i);
     test.Add(new SheetItem{Number="PROBE-"+i,FinalDwg=packed});
    }
    if(mode=="C"||mode=="ALL"){string target=Path.Combine(folder,"M.dwg");
    MergeFlattened(test,target,DwgVersion.AC1032,2,10,t=>File.AppendAllText(log,t+Environment.NewLine));
    LinkPack.Check(target);}
    // Regression fixtures: one paper-only Sheet (empty Model), one Sheet with
    // Model geometry and a floating viewport. Also test single-sheet merge.
        if(mode=="A")File.AppendAllText(log,"PREFLIGHT: Mode A raster portability fixture."+Environment.NewLine);
    File.AppendAllText(log,"PREFLIGHT MODE "+mode+Environment.NewLine);
    var layoutTests=new List<SheetItem>();
    File.AppendAllText(log,"PREFLIGHT: begin mixed-layout and raster fixtures."+Environment.NewLine);string imagePath=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"Links")).FullName,"probe.png");
    File.WriteAllBytes(imagePath,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEklEQVR4nGP8z4AdMOEQH6QSAM1BAQ/oQeJvAAAAAElFTkSuQmCC"));
    for(int i=0;i<(mode=="A"?1:3);i++){
     string name="TEST-LAYOUT-"+i,source=Path.Combine(folder,"LP"+i+".dwg");
     using(var db=new Database(true,true)){
      string old=Layouts(db,false).First();
      InDb(db,()=>{var lm=LayoutManager.Current;lm.RenameLayout(old,name);lm.CurrentLayout=name;});
      using(var tr=db.TransactionManager.StartTransaction()){
       var dict=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
       var layout=(Layout)tr.GetObject(dict.GetAt(name),OpenMode.ForRead);
       var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForWrite);
       // Default floating viewports are removed so cover really has no model geometry.
       var overall=layout.GetViewports();ObjectId primary=overall.Count>0?overall[0]:ObjectId.Null;
       foreach(ObjectId id in paper.Cast<ObjectId>().ToList()){
        if(id!=primary&&tr.GetObject(id,OpenMode.ForRead) is Viewport vp&&vp.Number!=1){vp.UpgradeOpen();vp.Erase();}
       }
       var border=new Line(new Point3d(10,10,0),new Point3d(180,100,0));
       paper.AppendEntity(border);tr.AddNewlyCreatedDBObject(border,true);
       if(i==0){
        InDb(db,()=>{
         var imageDictId=RasterImageDef.GetImageDictionary(db);
         if(imageDictId.IsNull)imageDictId=RasterImageDef.CreateImageDictionary(db);
         var imageDict=(DBDictionary)tr.GetObject(imageDictId,OpenMode.ForWrite);
         File.AppendAllText(log,"PREFLIGHT: loading fixture PNG."+Environment.NewLine);var definition=new RasterImageDef{SourceFileName=imagePath};
         definition.Load();
         File.AppendAllText(log,"PREFLIGHT: fixture PNG loaded."+Environment.NewLine);var imageId=imageDict.SetAt("PROBE_LOGO",definition);tr.AddNewlyCreatedDBObject(definition,true);
         var image=new RasterImage{ImageDefId=imageId,Orientation=new CoordinateSystem3d(new Point3d(10,10,0),new Vector3d(15,0,0),new Vector3d(0,15,0)),ShowImage=true};
         paper.AppendEntity(image);tr.AddNewlyCreatedDBObject(image,true);
         RasterImage.EnableReactors(true);image.AssociateRasterDef(definition);
        });
       }
       if(i>0){
        var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
        var model=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
        var line=new Line(new Point3d(0,0,0),new Point3d(50,70,0));model.AppendEntity(line);tr.AddNewlyCreatedDBObject(line,true);
        var floating=new Viewport();
                paper.AppendEntity(floating);tr.AddNewlyCreatedDBObject(floating,true);
        InDb(db,()=>{
         floating.CenterPoint=new Point3d(90,60,0);
         floating.Width=80;floating.Height=60;
         floating.ViewDirection=Vector3d.ZAxis;floating.ViewTarget=Point3d.Origin;
         floating.ViewCenter=new Point2d(25,35);floating.ViewHeight=100;floating.TwistAngle=0;
         floating.PerspectiveOn=false;floating.FrontClipOn=false;floating.BackClipOn=false;
         floating.NonRectClipOn=false;floating.On=true;
        });
        File.AppendAllText(log,"FIXTURE VIEWPORT "+ViewportFlags(floating)+Environment.NewLine);
       }
       tr.Commit();
      }
      db.SaveAs(source,DwgVersion.AC1032);
     }
     layoutTests.Add(new SheetItem{Number=name,Layout=name,FinalDwg=source});
    }
        Action<string> report=t=>File.AppendAllText(log,t+Environment.NewLine);
    {
     // Links dedup fixture: identical PNG in two source folders, plus same-name/different-content PNG.
     string dedupRoot=Directory.CreateDirectory(Path.Combine(folder,"LinksDedup")).FullName;
     byte[] png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEklEQVR4nGP8z4AdMOEQH6QSAM1BAQ/oQeJvAAAAAElFTkSuQmCC");
     byte[] other=png.Concat(new byte[]{0}).ToArray();
     var dedupPack=new LinkPack(dedupRoot,DwgVersion.AC1032,report);
     for(int i=0;i<3;i++){
      string src=Directory.CreateDirectory(Path.Combine(dedupRoot,"src"+i)).FullName;
      string dwg=Path.Combine(src,"D"+i+".dwg");
      using(var ddb=new Database(true,true))ddb.SaveAs(dwg,DwgVersion.AC1032);
      File.WriteAllBytes(Path.Combine(src,"logo.png"),i<2?png:other);
      dedupPack.Publish(dwg,Path.Combine(dedupRoot,"DD"+i+".dwg"),"CSE_x"+i);
     }
     string linksDir=Path.Combine(dedupRoot,"Links");
     var pngs=Directory.GetFiles(linksDir,"*.png",SearchOption.AllDirectories).Select(Path.GetFileName).OrderBy(x=>x).ToArray();
     if(Directory.GetDirectories(linksDir).Length!=0||pngs.Length!=2||pngs[0]!="logo.png"||pngs[1]!="logo_2.png")
      throw new System.Exception("Links dedup regression: "+string.Join(",",pngs)+" | subdirs="+Directory.GetDirectories(linksDir).Length);
     report("PASS: Links dedup keeps identical PNG once and different-content same-name PNG as logo_2.png, no CSE_* subfolders.");
    }
    if(mode=="A"||mode=="ALL"){
     string stageA=Directory.CreateDirectory(Path.Combine(folder,"SeparateA")).FullName;
     string aDwg=Path.Combine(stageA,"A.dwg");
     new LinkPack(stageA,DwgVersion.AC1032,report).Publish(layoutTests[0].FinalDwg,aDwg,"A");
     Normalize(aDwg,layoutTests[0].Layout,DwgVersion.AC1032);PrepareEditableLayoutFile(aDwg,layoutTests[0].Layout,DwgVersion.AC1032,report);NativeABDimProbe(report);
     LinkPack.RefreshRaster(aDwg,DwgVersion.AC1032,report);
     LinkPack.Check(aDwg);
     string moved=Directory.CreateDirectory(Path.Combine(folder,"MovedA")).FullName;
     CopyTree(stageA,moved);Directory.Delete(stageA,true);
     string movedDwg=Path.Combine(moved,"A.dwg");
     LinkPack.Check(movedDwg);
     LinkPack.AssertVisibleRaster(movedDwg,1);
     report("PASS: Mode A logo survives packing, normalization, refresh and relocation.");
     if(mode=="A"){File.WriteAllText(result,"PASS");return;}
    }
    if(mode=="B"||mode=="ALL"){if(mode=="B"){NativeABDimProbe(report);NativeABPlacementProbe(report);string isolated=Path.Combine(folder,"Bisolation.dwg");File.Copy(layoutTests[0].FinalDwg,isolated);PrepareIsolatedNativeABSheet(isolated,layoutTests[0].Layout,DwgVersion.AC1032,report,true);report("PASS: B isolated sheet worker recovered from controlled child exit");string fast1=Path.Combine(folder,"Bfast1.dwg"),fast2=Path.Combine(folder,"Bfast2.dwg"),fast3=Path.Combine(folder,"Bfast3.dwg");File.Copy(layoutTests[0].FinalDwg,fast1);File.Copy(layoutTests[0].FinalDwg,fast2);File.Copy(layoutTests[0].FinalDwg,fast3);try{PrepareFastNativeABSheet(fast1,layoutTests[0].Layout,DwgVersion.AC1032,report);PrepareFastNativeABSheet(fast2,layoutTests[0].Layout,DwgVersion.AC1032,report);PrepareFastNativeABSheet(fast3,layoutTests[0].Layout,DwgVersion.AC1032,report,true);report("PASS: B reusable worker sequence and isolated recovery");}finally{CloseNativeABSession();}}CheckPersistedViewportFlagsParser();Merge(layoutTests.Take(1).ToList(),Path.Combine(folder,"Lsingle.dwg"),DwgVersion.AC1032,report);}if(mode=="C"||mode=="ALL"){
    string paperFlat=Path.Combine(folder,"Fpaper.dwg");
    FlattenProjected(layoutTests[0].FinalDwg,layoutTests[0].Layout,paperFlat,DwgVersion.AC1032,report);
    ValidateFlattened(paperFlat,layoutTests[0].Number);
    report("PREFLIGHT: projected viewport fixture");string projected=Path.Combine(folder,"Fprojected.dwg");
    var fixtureClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);FlattenProjected(layoutTests[1].FinalDwg,layoutTests[1].Layout,projected,DwgVersion.AC1032,report,fixtureClips);
    ValidateFlattened(projected,layoutTests[1].Number);
    using(var pd=Open(projected))using(var pt=pd.TransactionManager.StartTransaction()){
     var pbt=(BlockTable)pt.GetObject(pd.BlockTableId,OpenMode.ForRead);
     var pms=(BlockTableRecord)pt.GetObject(pbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
          var blocks=pms.Cast<ObjectId>().Select(id=>pt.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>().ToList();
     if(blocks.Count!=1)throw new System.Exception("Expected one projected viewport block; found "+blocks.Count);
     var projectedBlock=blocks[0];
     if(Math.Abs(projectedBlock.ScaleFactors.X-0.6)>1e-7||Math.Abs(projectedBlock.Position.X-75)>1e-6||Math.Abs(projectedBlock.Position.Y-39)>1e-6)
      throw new System.Exception("Projected fixture transform incorrect: "+projectedBlock.Position+" | "+projectedBlock.ScaleFactors);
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
    MergeEditable(new List<SheetItem>{new SheetItem{Number="CLIP-RECOVERY",FinalDwg=damagedPath},new SheetItem{Number="CLIP-SECOND",FinalDwg=second}},mergedClips,DwgVersion.AC1032,2,10,report,probeFrames,probeEnvelopes,fixtureClips);using(var physicalFixture=new Database(true,true))EditableGeometryProbe(physicalFixture,report);
    report("PASS: native editable projection after deliberate loss of staged filter; merged DWG reopened.");
    {
     string xrefDir=Directory.CreateDirectory(Path.Combine(folder,"XrefFallbackC")).FullName;
     string childDwg=Path.Combine(xrefDir,"CSE_SOURCE_0099-View.dwg");
     using(var cdb=new Database(true,true)){
      using(var ctr=cdb.TransactionManager.StartTransaction()){
       var cbt=(BlockTable)ctr.GetObject(cdb.BlockTableId,OpenMode.ForRead);
       var cms=(BlockTableRecord)ctr.GetObject(cbt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
       var cline=new Line(new Point3d(5,10,0),new Point3d(55,75,0));
       cms.AppendEntity(cline);ctr.AddNewlyCreatedDBObject(cline,true);ctr.Commit();
      }
      cdb.SaveAs(childDwg,DwgVersion.AC1032);
     }
     string hostDwg=Path.Combine(xrefDir,"CSE_SOURCE_0099.dwg");
     string xrefLayout="TEST-XREF-C";
     string prevDir=Environment.CurrentDirectory;
     try{
      Environment.CurrentDirectory=xrefDir;
      using(var hdb=new Database(true,true)){
       string oldLayout=Layouts(hdb,false).First();
       InDb(hdb,()=>{var lm=LayoutManager.Current;lm.RenameLayout(oldLayout,xrefLayout);lm.CurrentLayout=xrefLayout;});
       ObjectId xrefBtrId=ObjectId.Null;
       InDb(hdb,()=>{xrefBtrId=hdb.AttachXref(childDwg,"XREF_ELEV_01");});
       using(var htr=hdb.TransactionManager.StartTransaction()){
        var hbt=(BlockTable)htr.GetObject(hdb.BlockTableId,OpenMode.ForRead);
        var hms=(BlockTableRecord)htr.GetObject(hbt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
        var xbr=new BlockReference(Point3d.Origin,xrefBtrId);
        hms.AppendEntity(xbr);htr.AddNewlyCreatedDBObject(xbr,true);
        var hld=(DBDictionary)htr.GetObject(hdb.LayoutDictionaryId,OpenMode.ForRead);
        var hl=(Layout)htr.GetObject(hld.GetAt(xrefLayout),OpenMode.ForRead);
        var hpaper=(BlockTableRecord)htr.GetObject(hl.BlockTableRecordId,OpenMode.ForWrite);
        var hoverall=hl.GetViewports();ObjectId hprimary=hoverall.Count>0?hoverall[0]:ObjectId.Null;
        foreach(ObjectId pid in hpaper.Cast<ObjectId>().ToList()){
         if(pid!=hprimary&&htr.GetObject(pid,OpenMode.ForRead) is Viewport pvp&&pvp.Number!=1){pvp.UpgradeOpen();pvp.Erase();}
        }
        var framePoly=new Polyline(4);
        framePoly.AddVertexAt(0,new Point2d(10,10),0,0,0);
        framePoly.AddVertexAt(1,new Point2d(180,10),0,0,0);
        framePoly.AddVertexAt(2,new Point2d(180,100),0,0,0);
        framePoly.AddVertexAt(3,new Point2d(10,100),0,0,0);
        framePoly.Closed=true;
        hpaper.AppendEntity(framePoly);htr.AddNewlyCreatedDBObject(framePoly,true);
        var fvp=new Viewport();
        hpaper.AppendEntity(fvp);htr.AddNewlyCreatedDBObject(fvp,true);
        InDb(hdb,()=>{
         fvp.CenterPoint=new Point3d(90,60,0);fvp.Width=80;fvp.Height=60;
         fvp.ViewDirection=Vector3d.ZAxis;fvp.ViewTarget=Point3d.Origin;
         fvp.ViewCenter=new Point2d(25,35);fvp.ViewHeight=100;fvp.TwistAngle=0;
         fvp.PerspectiveOn=false;fvp.FrontClipOn=false;fvp.BackClipOn=false;fvp.NonRectClipOn=false;fvp.On=true;
        });
        htr.Commit();
       }
       hdb.SaveAs(hostDwg,DwgVersion.AC1032);
      }
     }finally{try{Environment.CurrentDirectory=prevDir;}catch{}}
     int boundCount=BindLocalXrefsIfNeeded(hostDwg,DwgVersion.AC1032,report,"PROBE-XREF-C");
     if(boundCount!=1)throw new System.Exception("Expected 1 bound Xref in Mode C probe; got "+boundCount);
     string flatXref=Path.Combine(xrefDir,"Fxref.dwg");
     FlattenProjected(hostDwg,xrefLayout,flatXref,DwgVersion.AC1032,report);
     ValidateFlattened(flatXref,"PROBE-XREF-C");
     LinkPack.Check(flatXref);
     report("PASS: Mode C Xref fallback fixture bound and projected without leftover external references.");
    }
    {
     // Non-uniform block fixture: Circle + Line inside block scaled (2.0, 1.0, 1.0)
     // must be retained intact without throwing eCannotScaleNonUniformly.
     using(var nudb=new Database(true,true)){
      InDb(nudb,()=>{using(var nut=nudb.TransactionManager.StartTransaction()){
       var nubt=(BlockTable)nut.GetObject(nudb.BlockTableId,OpenMode.ForWrite);
       var nublk=new BlockTableRecord{Name="PROBE_NONUNIFORM_BLK",Origin=Point3d.Origin};
       ObjectId nublkId=nubt.Add(nublk);nut.AddNewlyCreatedDBObject(nublk,true);
       var nucirc=new Circle(Point3d.Origin,Vector3d.ZAxis,10.0);
       var nuline=new Line(new Point3d(0,0,0),new Point3d(20,0,0));
       nublk.AppendEntity(nucirc);nut.AddNewlyCreatedDBObject(nucirc,true);
       nublk.AppendEntity(nuline);nut.AddNewlyCreatedDBObject(nuline,true);
       var nums=(BlockTableRecord)nut.GetObject(nubt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
       var nubr=new BlockReference(new Point3d(30,30,0),nublkId){ScaleFactors=new Scale3d(2.0,1.0,1.0)};
       ObjectId nubrId=nums.AppendEntity(nubr);nut.AddNewlyCreatedDBObject(nubr,true);
       var nuBounds=new EditBoundary(new[]{new Point2d(0,0),new Point2d(100,100)},Matrix3d.Identity);
       var nuStats=new EditStats{Sheet="PROBE-NONUNIFORM",Log=report};
       EditPhysicalEntity(nudb,nut,nums,nubrId,nuBounds,nuStats,0);
       if(nuStats.NonUniformRetained!=1||nuStats.Order.Count!=1)
        throw new System.Exception("Non-uniform block fixture count mismatch: retained="+nuStats.NonUniformRetained+" | order="+nuStats.Order.Count);
       var keptBr=nut.GetObject(nuStats.Order[0],OpenMode.ForRead) as BlockReference;
       if(keptBr==null||keptBr.IsErased||Math.Abs(keptBr.ScaleFactors.X-2.0)>1e-6||Math.Abs(keptBr.ScaleFactors.Y-1.0)>1e-6)
        throw new System.Exception("Non-uniform block was not retained intact.");
       nut.Abort();
      }});
     }
     report("PASS: Mode C non-uniform scaled block retained intact without eCannotScaleNonUniformly.");
    }
    }if(mode=="B"||mode=="ALL"){report("PREFLIGHT: mixed layout merge");string mixed=Path.Combine(folder,"Lmixed.dwg");
    Merge(layoutTests,mixed,DwgVersion.AC1032,report);
    using(var verified=Open(mixed)){
     var names=Layouts(verified,true);
     if(names.Count!=layoutTests.Count||layoutTests.Any(s=>!names.Contains(s.Layout,StringComparer.OrdinalIgnoreCase)))throw new System.Exception("Layout regression count mismatch");
    }
    LinkPack.Check(mixed);
    using(var check=Open(mixed))using(var ct=check.TransactionManager.StartTransaction()){
     var bt=(BlockTable)ct.GetObject(check.BlockTableId,OpenMode.ForRead);
     int n=0;foreach(ObjectId bid in bt){
      var btr=(BlockTableRecord)ct.GetObject(bid,OpenMode.ForRead);
      foreach(ObjectId eid in btr){if(ct.GetObject(eid,OpenMode.ForRead) is RasterImage image){
       if(image.ImageDefId.IsNull||image.ReactorId.IsNull||!image.ShowImage)throw new System.Exception("Raster fixture lost its display association");
       n++;
      }}
     }
     if(n!=1)throw new System.Exception("Raster fixture count mismatch: "+n);
    }
    File.AppendAllText(log,"PASS: cloned raster image definition and reactor survive save/reopen."+Environment.NewLine);
    File.AppendAllText(log,"PASS: Mode B paper-only + mixed Layout merge, single-sheet merge, DWG reopen."+Environment.NewLine);}
    File.AppendAllText(log,"PASS: selected preflight "+mode+"; DWG read/write and pack."+Environment.NewLine);
    File.WriteAllText(result,"PASS");
   }catch(System.Exception ex){File.AppendAllText(log,ex+Environment.NewLine);File.WriteAllText(result,"FAIL | "+ex.Message);}
  }
  static Extents3d? EntityBounds(BlockTableRecord space,Transaction tr){
   Extents3d? result=null;
   foreach(ObjectId id in space){
    if(!(tr.GetObject(id,OpenMode.ForRead) is Entity e)||e is Viewport)continue;
    try{var ext=e.GeometricExtents;if(result.HasValue){var b=result.Value;b.AddExtents(ext);result=b;}else result=ext;}
    catch(Autodesk.AutoCAD.Runtime.Exception ex){throw new System.Exception("Cannot establish entity extents: "+e.Handle,ex);}
   }
   return result;
  }
  static void VerifyModelIsolation(Database db){VerifyNativeLayoutIsolation(db);}
  static bool IsTop2D(Viewport vp){
   return vp.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis)&&Math.Abs(vp.TwistAngle)<1e-8&&!vp.PerspectiveOn;
  }
  static Point3d ViewWorldCenter(Viewport vp){
   // DCS origin is ViewTarget. For top orthographic views with zero twist,
   // the DCS horizontal axes coincide with WCS X/Y.
   return vp.ViewTarget+new Vector3d(vp.ViewCenter.X,vp.ViewCenter.Y,0);
  }
  static bool IntersectsView(Viewport vp,Extents3d b){
   if(!IsTop2D(vp))return true;
   if(vp.ViewHeight<=0||vp.Height<=0||vp.Width<=0)return false;
   var c=ViewWorldCenter(vp);double hy=vp.ViewHeight/2,hx=hy*vp.Width/vp.Height;
   return b.MaxPoint.X>=c.X-hx&&b.MinPoint.X<=c.X+hx&&b.MaxPoint.Y>=c.Y-hy&&b.MinPoint.Y<=c.Y+hy;
  }
  sealed class ViewportSnapshot {
   public readonly ObjectId Id; public readonly string LayoutName,HandleText;
   public readonly Point3d Center,Target;
   public readonly Point2d ViewCenter;
   public readonly Vector3d Direction;
   public readonly double Width,Height,ViewHeight,Twist;
   public readonly bool Enabled,Locked,Clipped;
   public ObjectId ClipId=ObjectId.Null;
   public readonly List<ObjectId> Frozen=new List<ObjectId>();
   public string[] ExpectedFrozenHandles=new string[0];public ViewportSnapshot(Viewport src,Vector3d shift,ObjectId id,string name,bool enabled){
    Id=id;LayoutName=name;HandleText=id.Handle.ToString();if(src.PerspectiveOn||src.FrontClipOn||src.BackClipOn)throw new System.Exception("Mode B viewport camera not qualified: "+name+" | "+src.Handle);
    Center=src.CenterPoint;Width=src.Width;Height=src.Height;
    ViewCenter=src.ViewCenter;Target=src.ViewTarget+shift;Direction=src.ViewDirection;
    ViewHeight=src.ViewHeight;Twist=src.TwistAngle;
    Enabled=enabled;Locked=src.Locked;Clipped=src.NonRectClipOn;
    if(Width<=0||Height<=0||ViewHeight<=0)throw new System.Exception("Invalid source viewport dimensions: "+name+" | "+src.Handle);
   }
   public void Apply(Viewport dest){
    dest.Locked=false;
    // On and clipping can initialize default camera/size. Set them before the
    // final paper-space geometry and camera, never after.
        if(dest.IsErased||dest.ObjectId.IsErased)throw new System.Exception("Cannot restore erased floating viewport: "+LayoutName+" | "+HandleText);
    // Cloning retains the persisted On flag. Do not reinitialize an already
    // enabled viewport (which caused eWasErased in 2.6.4).
        // A fresh resident viewport must have valid physical dimensions before it
    // is registered in the active layout. Reapply after activation as needed.
    dest.CenterPoint=Center;dest.Width=Width;dest.Height=Height;
    dest.ViewDirection=Direction;dest.ViewTarget=Target;dest.TwistAngle=Twist;
    dest.ViewCenter=ViewCenter;dest.ViewHeight=ViewHeight;
    if(dest.On!=Enabled)dest.On=Enabled;
        if(Clipped){
     if(ClipId.IsNull||ClipId.IsErased)throw new System.Exception("Invalid viewport clipping entity: "+LayoutName+" | "+HandleText);
     if(dest.NonRectClipEntityId!=ClipId)dest.NonRectClipEntityId=ClipId;
     if(!dest.NonRectClipOn)dest.NonRectClipOn=true;
    }else if(dest.NonRectClipOn)dest.NonRectClipOn=false;
    dest.CenterPoint=Center;dest.Width=Width;dest.Height=Height;
    dest.ViewDirection=Direction;dest.ViewTarget=Target;dest.TwistAngle=Twist;
    dest.ViewCenter=ViewCenter;dest.ViewHeight=ViewHeight;
    dest.Locked=Locked;
   }
   static bool Near(double a,double b){return Math.Abs(a-b)<=Math.Max(1e-6,Math.Max(Math.Abs(a),Math.Abs(b))*1e-9);}
      public void AssertFrozen(Viewport dest){
    var actual=new HashSet<string>(dest.GetFrozenLayers().Cast<ObjectId>().Select(f=>f.Handle.ToString()),StringComparer.OrdinalIgnoreCase);
    if(!actual.SetEquals(ExpectedFrozenHandles))throw new System.Exception("Viewport frozen-layer mapping mismatch: "+LayoutName+" | "+HandleText);
   }
   public void Assert(Viewport dest,bool activeLayout){
    bool size=Near(dest.CenterPoint.X,Center.X)&&Near(dest.CenterPoint.Y,Center.Y)&&Near(dest.CenterPoint.Z,Center.Z)&&Near(dest.Width,Width)&&Near(dest.Height,Height);
    bool camera=Near(dest.ViewTarget.X,Target.X)&&Near(dest.ViewTarget.Y,Target.Y)&&Near(dest.ViewTarget.Z,Target.Z)&&Near(dest.ViewCenter.X,ViewCenter.X)&&Near(dest.ViewCenter.Y,ViewCenter.Y)&&Near(dest.ViewHeight,ViewHeight)&&Near(dest.TwistAngle,Twist)&&dest.ViewDirection.IsEqualTo(Direction);
    bool scale=Near(dest.CustomScale,Height/ViewHeight);
    if(!size||!camera||!scale||(activeLayout&&dest.On!=Enabled)||dest.NonRectClipOn!=Clipped||dest.Locked!=Locked)
     throw new System.Exception("Viewport geometry mismatch: "+LayoutName+" | "+HandleText+" | paper="+size+" | camera="+camera+" | scale="+scale+" | activeCheck="+activeLayout+" | expected On="+Enabled+" | expected center="+Center+" size="+Width+"x"+Height+" | actual "+ViewportFlags(dest));
    if(Clipped&&dest.NonRectClipEntityId.IsNull)throw new System.Exception("Viewport lost clipping entity: "+LayoutName+" | "+HandleText);
   }
  }
  sealed class StoredViewportFlags {
   public int Flags; public int? Status; public bool Enabled{get{return (Flags&0x20000)==0;}}
  }
  static Dictionary<string,StoredViewportFlags> ParseStoredViewportFlags(TextReader reader){
   var result=new Dictionary<string,StoredViewportFlags>(StringComparer.OrdinalIgnoreCase);
   string entity="",handle=null;int? flags=null,status=null;bool subclass=false;
   Action flush=()=>{
    if(entity=="VIEWPORT"){
     if(string.IsNullOrEmpty(handle)||!flags.HasValue)throw new System.Exception("DXF viewport is missing a handle or group 90.");
     if(result.ContainsKey(handle))throw new System.Exception("Duplicate DXF viewport handle: "+handle);
     result.Add(handle,new StoredViewportFlags{Flags=flags.Value,Status=status});
    }
   };
   string codeLine;
   while((codeLine=reader.ReadLine())!=null){
    string value=reader.ReadLine();
    if(value==null)throw new System.Exception("Truncated viewport inspection DXF.");
    if(!int.TryParse(codeLine.Trim(),System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out int code))throw new System.Exception("Invalid DXF group code.");
    value=value.Trim();
    if(code==0){flush();entity=value;handle=null;flags=null;status=null;subclass=false;continue;}
    if(entity!="VIEWPORT")continue;
    if(code==100){subclass=value=="AcDbViewport";continue;}
    if(code==5&&handle==null)handle=value;
    if(subclass&&code==90)flags=int.Parse(value,System.Globalization.CultureInfo.InvariantCulture);
    if(subclass&&code==68)status=int.Parse(value,System.Globalization.CultureInfo.InvariantCulture);
   }
   flush();return result;
  }
  static Dictionary<string,StoredViewportFlags> ReadStoredViewportFlags(Database db,Action<string> say){
   string filename=db.Filename;
   string root=Path.GetDirectoryName(Path.GetFullPath(filename));
   string dxf=Path.Combine(root,"VPCHK_"+Guid.NewGuid().ToString("N").Substring(0,8)+".dxf");
   try{
    InDb(db,()=>db.DxfOut(dxf,16,DwgVersion.AC1032));
    using(var reader=new StreamReader(dxf)){
     var flags=ParseStoredViewportFlags(reader);
     say("PERSISTED VP FLAGS | "+Path.GetFileName(filename)+" | "+flags.Count);
     return flags;
    }
   }finally{if(File.Exists(dxf))File.Delete(dxf);}
  }
  static bool GetStoredViewportEnabled(Dictionary<string,StoredViewportFlags> flags,string handle){
   if(!flags.TryGetValue(handle,out var f))throw new System.Exception("Persisted viewport flags missing: "+handle);
   return f.Enabled;
  }
  static void CheckPersistedViewportFlagsParser(){
   // Both entities are inactive (status -1 or 0), but only the explicit
   // 0x20000 bit means disabled. Include a true disabled negative control.
   string sample="0\nVIEWPORT\n5\nAB\n100\nAcDbEntity\n100\nAcDbViewport\n68\n-1\n90\n32768\n0\nVIEWPORT\n5\nCD\n100\nAcDbEntity\n100\nAcDbViewport\n68\n0\n90\n163840\n0\nEOF\n";
   using(var reader=new StringReader(sample)){
    var f=ParseStoredViewportFlags(reader);
    if(f.Count!=2||!GetStoredViewportEnabled(f,"AB")||GetStoredViewportEnabled(f,"CD"))throw new System.Exception("Viewport persisted flag parser regression.");
   }
  }
  static void VerifyViewportSnapshots(Database db,List<ViewportSnapshot> expected,Action<string> say){
   if(expected.Count==0)return;
   var stored=ReadStoredViewportFlags(db,say);
   using(var tr=db.TransactionManager.StartTransaction()){
    var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
    foreach(var group in expected.GroupBy(x=>x.LayoutName,StringComparer.OrdinalIgnoreCase)){
     if(!ld.Contains(group.Key))throw new System.Exception("Layout missing on reopen: "+group.Key);
     var layout=(Layout)tr.GetObject(ld.GetAt(group.Key),OpenMode.ForRead);
     var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
     var found=new Dictionary<string,Viewport>(StringComparer.OrdinalIgnoreCase);
     foreach(ObjectId id in paper)if(tr.GetObject(id,OpenMode.ForRead) is Viewport vp)found[vp.Handle.ToString()]=vp;
          var ids=layout.GetViewports();
     if(ids.Count==0||ids[0].IsNull||ids[0].IsErased)throw new System.Exception("Overall viewport missing on reopen: "+group.Key);
     string overallHandle=ids[0].Handle.ToString();
     if(!found.ContainsKey(overallHandle)||group.Any(x=>string.Equals(x.HandleText,overallHandle,StringComparison.OrdinalIgnoreCase)))
      throw new System.Exception("Overall viewport conflicts with floating viewport: "+group.Key);
     if(found.Count!=group.Count()+1)throw new System.Exception("Unexpected floating viewport count on reopen: "+group.Key);
     foreach(var snapshot in group){
      if(!found.TryGetValue(snapshot.HandleText,out var vp))throw new System.Exception("Viewport missing on reopen: "+group.Key+" | "+snapshot.HandleText);
            snapshot.Assert(vp,false);
      snapshot.AssertFrozen(vp);
      if(!stored.TryGetValue(snapshot.HandleText,out var flags))throw new System.Exception("Missing persisted viewport on reopen: "+snapshot.LayoutName+" | "+snapshot.HandleText);
      if(flags.Enabled!=snapshot.Enabled)throw new System.Exception("Persisted viewport OFF/ON mismatch: "+snapshot.LayoutName+" | "+snapshot.HandleText+" | flags="+flags.Flags+" | status="+flags.Status+" | expected="+snapshot.Enabled);
      say("VP PERSISTED ON OK "+group.Key+" | "+snapshot.HandleText+" | enabled="+flags.Enabled+" | flags="+flags.Flags+" | status="+flags.Status+" | transient On="+vp.On);
      say("VP REOPEN OK "+group.Key+" | "+snapshot.HandleText+" | paper="+vp.CenterPoint+" | size="+vp.Width+"x"+vp.Height+" | scale="+vp.CustomScale);
     }
    }
   }
  }
  static string ViewportFlags(Viewport vp){
   return "handle="+vp.Handle+" | Number="+vp.Number+" | On="+vp.On+" | dir="+vp.ViewDirection+
    " | target="+vp.ViewTarget+" | center="+vp.ViewCenter+" | twist="+vp.TwistAngle+
    " | perspective="+vp.PerspectiveOn+" | nonRect="+vp.NonRectClipOn+" | front="+vp.FrontClipOn+
    " | back="+vp.BackClipOn+" | frozen="+vp.GetFrozenLayers().Count+" | width="+vp.Width+" | height="+vp.Height+" | viewHeight="+vp.ViewHeight;
  }
  static List<ObjectId> FloatingViewportIds(Layout layout,BlockTableRecord paper,Transaction tr,Action<string> say){
   var all=new List<ObjectId>();
   foreach(ObjectId id in paper)if(tr.GetObject(id,OpenMode.ForRead) is Viewport)all.Add(id);
   if(all.Count==0)return all;
   var ids=layout.GetViewports();
   ObjectId overall=ids.Count>0?ids[0]:ObjectId.Null;
   if(overall.IsNull||!all.Contains(overall)){
    var identified=all.Where(id=>((Viewport)tr.GetObject(id,OpenMode.ForRead)).Number==1).ToList();
    if(identified.Count!=1)throw new System.Exception("Cannot identify overall paper viewport: "+layout.LayoutName+" | GetViewports="+ids.Count+" | entities="+all.Count);
    overall=identified[0];
   }
   foreach(var id in all)say("VP SOURCE "+layout.LayoutName+" | Overall="+(id==overall)+" | "+ViewportFlags((Viewport)tr.GetObject(id,OpenMode.ForRead)));
   return all.Where(id=>id!=overall).ToList();
  }
  static List<ObjectId> VisibleViewportIds(Layout layout,BlockTableRecord paper,Transaction tr,Extents3d? modelBounds,Action<string> say){
   if(!modelBounds.HasValue){say("PAPER ONLY "+layout.LayoutName);return new List<ObjectId>();}
   var floating=FloatingViewportIds(layout,paper,tr,say);
   var selected=floating.Where(id=>((Viewport)tr.GetObject(id,OpenMode.ForRead)).On).ToList();
   if(selected.Count==0)throw new System.Exception("Model has content but no enabled floating viewport: "+layout.LayoutName);
   return selected;
  }
  static void RepairRasterMap(Database src,Database dest,Transaction st,Transaction dt,IdMapping map,Action<string> say){
   var repaired=new Dictionary<ObjectId,ObjectId>();
   string sourceRoot=Path.GetDirectoryName(Path.GetFullPath(src.Filename));
   RasterImage.EnableReactors(true);
   foreach(IdPair pair in map){
    if(!pair.IsCloned||pair.Key.IsNull||pair.Value.IsNull)continue;
    if(!(st.GetObject(pair.Key,OpenMode.ForRead) is RasterImage original))continue;
    var image=dt.GetObject(pair.Value,OpenMode.ForWrite) as RasterImage;
    if(image==null)throw new System.Exception("Raster clone missing: "+original.Handle);
    var originalDef=(RasterImageDef)st.GetObject(original.ImageDefId,OpenMode.ForRead);
    string reference=originalDef.SourceFileName;
    string absolute=Path.GetFullPath(Path.IsPathRooted(reference)?reference:Path.Combine(sourceRoot,reference));
    if(!File.Exists(absolute))throw new System.Exception("Raster source missing: "+absolute);
    ObjectId defId;
    // Reuse the correctly mapped definition and reactor if they survived
    // deep-clone. Rebuild only if the original association is missing/wrong.
    var current=image.ImageDefId.IsNull?null:dt.GetObject(image.ImageDefId,OpenMode.ForRead) as RasterImageDef;
    string mapped=current==null?"":current.SourceFileName;
    bool same=!string.IsNullOrWhiteSpace(mapped)&&string.Equals(Path.GetFullPath(Path.IsPathRooted(mapped)?mapped:Path.Combine(sourceRoot,mapped)),absolute,StringComparison.OrdinalIgnoreCase);
    if(same&&!image.ReactorId.IsNull){
     current.UpgradeOpen();current.SourceFileName=absolute;if(!current.IsLoaded)current.Load();
    }else{
     if(!repaired.TryGetValue(original.ImageDefId,out defId)){
      var dictionaryId=RasterImageDef.GetImageDictionary(dest);
      if(dictionaryId.IsNull)dictionaryId=RasterImageDef.CreateImageDictionary(dest);
      var dictionary=(DBDictionary)dt.GetObject(dictionaryId,OpenMode.ForWrite);
      var definition=new RasterImageDef{SourceFileName=absolute};
      definition.Load();
      defId=dictionary.SetAt("CSE_IMG_"+Guid.NewGuid().ToString("N"),definition);
      dt.AddNewlyCreatedDBObject(definition,true);
      repaired.Add(original.ImageDefId,defId);
     }
     image.ImageDefId=defId;
     image.AssociateRasterDef((RasterImageDef)dt.GetObject(defId,OpenMode.ForWrite));
    }
    image.ShowImage=original.ShowImage;
    if(image.ReactorId.IsNull)throw new System.Exception("Raster reactor missing: "+original.Handle);
    say("RASTER MAP "+original.Handle+" -> "+image.Handle+" | "+absolute+" | Show="+image.ShowImage);
   }
  }
  static Point2d[] AddViewportClip(BlockReference block,Transaction dt,Transaction st,Viewport vp,Point3d center,double scale,Action<string> say){
   var points=new Point2dCollection();
   if(vp.NonRectClipOn){
    if(vp.NonRectClipEntityId.IsNull)throw new System.Exception("Enabled viewport clip has no boundary");
    var polygon=st.GetObject(vp.NonRectClipEntityId,OpenMode.ForRead) as Polyline;
    if(polygon==null||!polygon.Closed||polygon.NumberOfVertices<3||!polygon.Normal.GetNormal().IsEqualTo(Vector3d.ZAxis))
     throw new System.Exception("Unsupported non-rectangular clip geometry: "+vp.Handle);
    for(int i=0;i<polygon.NumberOfVertices;i++){
     if(Math.Abs(polygon.GetBulgeAt(i))>1e-10)throw new System.Exception("Curved viewport clip not supported: "+vp.Handle);
     var p=polygon.GetPoint3dAt(i);
     points.Add(new Point2d(center.X+(p.X-vp.CenterPoint.X)/scale,center.Y+(p.Y-vp.CenterPoint.Y)/scale));
    }
    say("POLYGON CLIP "+vp.Handle+" | vertices="+points.Count);
   }else{
    double width=vp.Width/scale,height=vp.Height/scale;
    points.Add(new Point2d(center.X-width/2,center.Y-height/2));
    points.Add(new Point2d(center.X+width/2,center.Y+height/2));
   }
   var captured=points.Cast<Point2d>().ToArray();
   SetExactClip(block,dt,captured);
   return captured;
  }
  static double DetermineSheetTrueScale(string input,string layoutName,Action<string> say){
   using(var src=Open(input))using(var st=src.TransactionManager.StartTransaction()){
    var ld=(DBDictionary)st.GetObject(src.LayoutDictionaryId,OpenMode.ForRead);
    var layout=(Layout)st.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)st.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
    var sbt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);
    var model=(BlockTableRecord)st.GetObject(sbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var bounds=EntityBounds(model,st);
    var viewports=VisibleViewportIds(layout,paper,st,bounds,say);
    double bestArea=-1,bestScale=0;
    foreach(var id in viewports){
     var vp=(Viewport)st.GetObject(id,OpenMode.ForRead);
     if(vp.ViewHeight<=0||vp.Height<=0||vp.Width<=0)continue;
     double area=vp.Width*vp.Height;
     double invScale=vp.ViewHeight/vp.Height;
     if(invScale>1e-6&&invScale<1e6&&area>bestArea){bestArea=area;bestScale=invScale;}
    }
    return bestScale;
   }
  }
  static double DominantTrueScale(IEnumerable<double> scales){
   var buckets=new List<Tuple<double,int>>();
   foreach(double raw in scales){
    if(raw<=0||double.IsNaN(raw)||double.IsInfinity(raw))continue;
    int idx=buckets.FindIndex(b=>Math.Abs(b.Item1-raw)<=Math.Max(1e-4,b.Item1*1e-4));
    if(idx>=0)buckets[idx]=Tuple.Create(buckets[idx].Item1,buckets[idx].Item2+1);
    else buckets.Add(Tuple.Create(raw,1));
   }
   if(buckets.Count==0)return 1.0;
   return buckets.OrderByDescending(b=>b.Item2).ThenByDescending(b=>b.Item1).First().Item1;
  }
  static Extents3d ScaleExtents(Extents3d e,double scale){
   if(Math.Abs(scale-1.0)<=1e-9)return e;
   return new Extents3d(
    new Point3d(e.MinPoint.X*scale,e.MinPoint.Y*scale,e.MinPoint.Z*scale),
    new Point3d(e.MaxPoint.X*scale,e.MaxPoint.Y*scale,e.MaxPoint.Z*scale));
  }
  static void FlattenProjected(string input,string layoutName,string output,DwgVersion version,Action<string> say,Dictionary<string,Point2d[]> originalClips=null,double sheetScale=1.0){
   if(sheetScale<=0||double.IsNaN(sheetScale)||double.IsInfinity(sheetScale))sheetScale=1.0;
   using(var src=Open(input))using(var st=src.TransactionManager.StartTransaction())using(var dest=new Database(true,true)){
    var ld=(DBDictionary)st.GetObject(src.LayoutDictionaryId,OpenMode.ForRead);
    var layout=(Layout)st.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)st.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
    var sbt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);
    var model=(BlockTableRecord)st.GetObject(sbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var bounds=EntityBounds(model,st);
    var viewports=VisibleViewportIds(layout,paper,st,bounds,say);
    var paperIds=new ObjectIdCollection();var modelIds=new ObjectIdCollection();
    foreach(ObjectId id in paper){
     if(!(st.GetObject(id,OpenMode.ForRead) is Entity ent)||ent is Viewport)continue;
     if(ent is ProxyEntity||ent is Ole2Frame||ent is UnderlayReference)throw new System.Exception("Unsupported paper entity: "+ent.GetType().Name);
     paperIds.Add(id);
    }
    foreach(ObjectId id in model)modelIds.Add(id);
    dest.Insunits=src.Insunits;
    InDb(dest,()=>{using(var dt=dest.TransactionManager.StartTransaction()){
     var bt=(BlockTable)dt.GetObject(dest.BlockTableId,OpenMode.ForWrite);
     var ms=(BlockTableRecord)dt.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
     // First paint the model projection, then the paper-space annotations.
     foreach(var id in viewports){
      var vp=(Viewport)st.GetObject(id,OpenMode.ForRead);
      if(!IsTop2D(vp)||vp.FrontClipOn||vp.BackClipOn||vp.GetFrozenLayers().Count!=0)
       throw new System.Exception("Unsupported viewport projection: "+layoutName+" | "+ViewportFlags(vp));
      if(vp.ViewHeight<=0||vp.Height<=0||vp.Width<=0)throw new System.Exception("Invalid viewport dimensions");
      double vpScale=vp.Height/vp.ViewHeight;
      double blockScale=vpScale*sheetScale;
      var center=ViewWorldCenter(vp);
      var scaledCenter=new Point3d(vp.CenterPoint.X*sheetScale,vp.CenterPoint.Y*sheetScale,vp.CenterPoint.Z*sheetScale);
      var pos=scaledCenter-new Vector3d(center.X*blockScale,center.Y*blockScale,0);
      var btr=new BlockTableRecord{Name="CSE_VP_"+Guid.NewGuid().ToString("N"),Origin=Point3d.Origin};
      ObjectId bid=bt.Add(btr);dt.AddNewlyCreatedDBObject(btr,true);
      var map=new IdMapping();src.WblockCloneObjects(modelIds,bid,map,DuplicateRecordCloning.MangleName,false);
      RepairRasterMap(src,dest,st,dt,map,say);
      var block=new BlockReference(pos,bid){ScaleFactors=new Scale3d(blockScale)};
      ms.AppendEntity(block);dt.AddNewlyCreatedDBObject(block,true);
      var captured=AddViewportClip(block,dt,st,vp,center,vpScale,say);if(originalClips!=null)originalClips.Add(btr.Name,captured);say("VP CLIP CAPTURE "+layoutName+" | "+btr.Name+" | points="+captured.Length);
      say("PROJECT "+layoutName+" | "+vp.Handle+" | vpScale="+vpScale+" | sheetScale=1:"+DimNum(sheetScale)+" | netScale="+blockScale+" | center="+scaledCenter);
     }
     var clonedPaper=new List<ObjectId>();
     if(paperIds.Count>0){
      var map=new IdMapping();src.WblockCloneObjects(paperIds,ms.ObjectId,map,DuplicateRecordCloning.MangleName,false);
      RepairRasterMap(src,dest,st,dt,map,say);
      var mapped=EditMap(map);
      foreach(ObjectId pid in paperIds){
       if(mapped.TryGetValue(pid,out ObjectId newId))clonedPaper.Add(newId);
      }
     }
     if(paperIds.Count==0&&viewports.Count==0)throw new System.Exception("Empty projected sheet");
     NormalizeRevitUnitDimLfac(dest,dt,say);
     if(Math.Abs(sheetScale-1.0)>1e-9&&clonedPaper.Count>0){
      var xf=Matrix3d.Scaling(sheetScale,Point3d.Origin);
      foreach(var pid in clonedPaper){
       var pe=EditEntity(dt,pid,OpenMode.ForWrite);
       if(pe==null)continue;
       EditTransform(pe,xf,dt);
       if(!(pe is Dimension)&&pe.LinetypeScale>0)pe.LinetypeScale*=sheetScale;
      }
     }
     dt.Commit();
    }});
    dest.SaveAs(output,version);
   }
   ValidateFlattened(output,layoutName);
   say("PROJECTED SHEET "+layoutName);
  }
  static void InspectSourceLayouts(Job job,string work){
   string log=Path.Combine(work,"layout_inventory.log");
   foreach(var s in job.Sheets){
    if(job.AllowPartialExport&&(s.Status!="EXPORTED"||string.IsNullOrWhiteSpace(s.Source)||!File.Exists(s.Source))){
     File.AppendAllText(log,s.Number+" | SKIPPED ("+s.Status+")"+Environment.NewLine);
     continue;
    }
    try{
     using(var db=Open(s.Source))using(var tr=db.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
      var model=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
      File.AppendAllText(log,s.Number+" | model="+model.Cast<ObjectId>().Count()+" | units="+db.Insunits+Environment.NewLine);
      var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
      foreach(DBDictionaryEntry e in ld){
       var layout=(Layout)tr.GetObject(e.Value,OpenMode.ForRead);
       if(layout.ModelType)continue;
       var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
       var ids=layout.GetViewports();ObjectId overall=ids.Count>0?ids[0]:ObjectId.Null;
       File.AppendAllText(log," LAYOUT "+layout.LayoutName+" | objects="+paper.Cast<ObjectId>().Count()+Environment.NewLine);
       foreach(ObjectId id in paper){
        var obj=tr.GetObject(id,OpenMode.ForRead);
        if(obj is Viewport vp && vp.Number!=1)
         File.AppendAllText(log,"  VP "+vp.Handle+" | center="+vp.CenterPoint+" | direction="+vp.ViewDirection+" | target="+vp.ViewTarget+" | viewCenter="+vp.ViewCenter+" | viewHeight="+vp.ViewHeight+" | width="+vp.Width+" | height="+vp.Height+" | twist="+vp.TwistAngle+" | frozen="+vp.GetFrozenLayers().Count+Environment.NewLine);
       }
      }
     }
    }catch(System.Exception ex){File.AppendAllText(log,"INSPECT ERROR "+s.Number+" | "+ex+Environment.NewLine);throw;}
   }
  }
  // First qualification milestone: a paper-only Sheet can be losslessly
  // cloned at paper units. Refuse floating viewports rather than silently
  // omitting or distorting model geometry. General viewport projection is TBD.
  static void FlattenPaperOnly(string input,string layoutName,string output,DwgVersion version,Action<string> say){
   using(var src=Open(input))using(var st=src.TransactionManager.StartTransaction())using(var dest=new Database(true,true)){
    var ld=(DBDictionary)st.GetObject(src.LayoutDictionaryId,OpenMode.ForRead);
    if(!ld.Contains(layoutName))throw new System.Exception("Layout not found: "+layoutName);
    var layout=(Layout)st.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var paper=(BlockTableRecord)st.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
    var vpIds=layout.GetViewports();ObjectId overall=vpIds.Count>0?vpIds[0]:ObjectId.Null;
    var objects=new ObjectIdCollection();
    foreach(ObjectId id in paper){
     var entity=st.GetObject(id,OpenMode.ForRead) as Entity;
     if(entity==null)continue;
     if(entity is Viewport vp){
      if(vp.Number==1)continue;
      throw new System.Exception("FULL HEADLESS MODE C NOT YET QUALIFIED FOR FLOATING VIEWPORT: "+layoutName+" | "+vp.Handle+" | see layout_inventory.log");
     }
     if(entity is ProxyEntity||entity is Ole2Frame||entity is UnderlayReference)throw new System.Exception("Unsupported paper entity "+entity.GetType().Name+" in "+layoutName);
     objects.Add(id);
    }
    if(objects.Count==0)throw new System.Exception("Empty paper layout: "+layoutName);
    dest.Insunits=src.Insunits;
    using(var dt=dest.TransactionManager.StartTransaction()){
     var bt=(BlockTable)dt.GetObject(dest.BlockTableId,OpenMode.ForRead);
     src.WblockCloneObjects(objects,bt[BlockTableRecord.ModelSpace],new IdMapping(),DuplicateRecordCloning.MangleName,false);
     NormalizeRevitUnitDimLfac(dest,dt,say);
     dt.Commit();
    }
    dest.SaveAs(output,version);
   }
   ValidateFlattened(output,layoutName);say("PAPER-ONLY FLAT "+layoutName);
  }
  static void ValidateFlattened(string flat,string number){
   using(var check=Open(flat))using(var tr=check.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(check.BlockTableId,OpenMode.ForRead);
    var model=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    if(!model.Cast<ObjectId>().Any())throw new System.Exception("Empty flattened Model: "+number);
   }
  }
  // Frame geometry is read in the original paper coordinate system, before
  // projecting viewports. A clipped model block's extents must never set a grid cell.
  sealed class FrameEdge {
   public double X1,Y1,X2,Y2;
   public double Length{get{return Math.Max(Math.Abs(X2-X1),Math.Abs(Y2-Y1));}}
  }
  static void CollectFrameEdge(Point3d a,Point3d b,Matrix3d xf,List<FrameEdge> hs,List<FrameEdge> vs){
   a=a.TransformBy(xf);b=b.TransformBy(xf);
   double dx=Math.Abs(a.X-b.X),dy=Math.Abs(a.Y-b.Y),tol=Math.Max(1e-7,Math.Max(dx,dy)*1e-6);
   if(dx>tol&&dy<=tol)hs.Add(new FrameEdge{X1=Math.Min(a.X,b.X),X2=Math.Max(a.X,b.X),Y1=(a.Y+b.Y)/2,Y2=(a.Y+b.Y)/2});
   else if(dy>tol&&dx<=tol)vs.Add(new FrameEdge{Y1=Math.Min(a.Y,b.Y),Y2=Math.Max(a.Y,b.Y),X1=(a.X+b.X)/2,X2=(a.X+b.X)/2});
  }
  static void CollectFrameEdges(BlockTableRecord b,Transaction tr,Matrix3d xf,List<FrameEdge> hs,List<FrameEdge> vs,HashSet<ObjectId> chain,int depth,ref int budget){
   if(depth>12||!chain.Add(b.ObjectId))return;
   try{
    foreach(ObjectId id in b){
     if(--budget<0)return;
     if(!(tr.GetObject(id,OpenMode.ForRead) is Entity e)||!e.Visible||e is Viewport)continue;
     if(e is Line line)CollectFrameEdge(line.StartPoint,line.EndPoint,xf,hs,vs);
     else if(e is Polyline pl){
      int n=pl.NumberOfVertices,limit=pl.Closed?n:n-1;
      for(int i=0;i<limit;i++)if(Math.Abs(pl.GetBulgeAt(i))<1e-9)CollectFrameEdge(pl.GetPoint3dAt(i),pl.GetPoint3dAt((i+1)%n),xf,hs,vs);
     }else if(e is BlockReference br&&!br.BlockTableRecord.IsNull){
      var child=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
      if(!child.IsFromExternalReference&&!child.IsFromOverlayReference)CollectFrameEdges(child,tr,xf*br.BlockTransform,hs,vs,chain,depth+1,ref budget);
     }
    }
   }finally{chain.Remove(b.ObjectId);}
  }
  static Extents3d? FindPaperRectangle(BlockTableRecord paper,Transaction tr){
   var hs=new List<FrameEdge>();var vs=new List<FrameEdge>();int budget=25000;
   CollectFrameEdges(paper,tr,Matrix3d.Identity,hs,vs,new HashSet<ObjectId>(),0,ref budget);
   // Longest edges first; a title-border rectangle must have all four edges.
   // Scan only paper geometry and nested title blocks, never viewport contents.
   var h=hs.OrderByDescending(e=>e.Length).Take(180).ToArray();
   var v=vs.OrderByDescending(e=>e.Length).Take(180).ToArray();
   Extents3d? best=null;double area=0;
   for(int i=0;i<h.Length;i++)for(int j=i+1;j<h.Length;j++){
    double x0=h[i].X1,x1=h[i].X2,y0=Math.Min(h[i].Y1,h[j].Y1),y1=Math.Max(h[i].Y1,h[j].Y1),w=x1-x0,z=y1-y0;
    if(w<=1e-7||z<=1e-7||w*z<=area||w/z>4||z/w>4)continue;
    double t=Math.Max(1e-6,Math.Max(w,z)*1e-5);
    if(Math.Abs(h[j].X1-x0)>t||Math.Abs(h[j].X2-x1)>t)continue;
    bool left=v.Any(e=>Math.Abs(e.X1-x0)<=t&&Math.Abs(e.Y1-y0)<=t&&Math.Abs(e.Y2-y1)<=t);
    if(!left)continue;
    bool right=v.Any(e=>Math.Abs(e.X1-x1)<=t&&Math.Abs(e.Y1-y0)<=t&&Math.Abs(e.Y2-y1)<=t);
    if(right){area=w*z;best=new Extents3d(new Point3d(x0,y0,0),new Point3d(x1,y1,0));}
   }
   return best;
  }
  static Extents3d? PaperContentBounds(BlockTableRecord paper,Transaction tr){
   Extents3d? all=null;
   foreach(ObjectId id in paper){
    if(!(tr.GetObject(id,OpenMode.ForRead) is Entity e)||e is Viewport||!e.Visible)continue;
    try{var ext=e.GeometricExtents;if(all.HasValue){var b=all.Value;b.AddExtents(ext);all=b;}else all=ext;}catch(Autodesk.AutoCAD.Runtime.Exception){}
   }
   return all;
  }
  static bool ValidFrame(Extents3d e){
   double w=e.MaxPoint.X-e.MinPoint.X,h=e.MaxPoint.Y-e.MinPoint.Y;
   return w>1e-7&&h>1e-7&&!double.IsInfinity(w)&&!double.IsInfinity(h)&&!double.IsNaN(w)&&!double.IsNaN(h);
  }
  static Extents3d ReadPaperFrame(string path,string layoutName,Action<string> say,out Extents3d envelope){
   using(var db=Open(path))using(var tr=db.TransactionManager.StartTransaction()){
    var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
    var l=(Layout)tr.GetObject(ld.GetAt(layoutName),OpenMode.ForRead);
    var p=(BlockTableRecord)tr.GetObject(l.BlockTableRecordId,OpenMode.ForRead);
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
   }
  }
  sealed class FrameGrid {
   public double[] X,Y;public Extents3d[] Frames,Envelopes;
   public FrameGrid(Extents3d[] frames,int columns,double gap,Extents3d[] envelopes=null){
    if(frames.Length==0||columns<1||gap<0||double.IsNaN(gap)||double.IsInfinity(gap))throw new System.Exception("Invalid frame grid");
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
   }
   public Point3d Insert(int i){return new Point3d(X[i]-Frames[i].MinPoint.X,Y[i]-Frames[i].MaxPoint.Y,0);}
  }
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
  static void VerifyGridPlacement(Database db,FrameGrid grid,Action<string> say){
   using(var tr=db.TransactionManager.StartTransaction()){
    var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
    var model=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
    var byName=new Dictionary<string,BlockReference>(StringComparer.OrdinalIgnoreCase);
    foreach(ObjectId id in model){
     var br=tr.GetObject(id,OpenMode.ForRead) as BlockReference;
     if(br==null)throw new System.Exception("Unexpected ungrouped sheet entity");
     var def=(BlockTableRecord)tr.GetObject(br.BlockTableRecord,OpenMode.ForRead);
     byName.Add(def.Name,br);
    }
    if(byName.Count!=grid.Frames.Length)throw new System.Exception("Sheet grid count mismatch");
    for(int i=0;i<grid.Frames.Length;i++){
     if(!byName.TryGetValue("CSE_SHEET_"+(i+1).ToString("D4"),out var br))throw new System.Exception("Missing grid sheet "+(i+1));
     VerifySheetClip(br,tr,grid.Envelopes[i]);var expected=grid.Insert(i);
     double tol=Math.Max(1e-6,Math.Max(Math.Abs(expected.X),Math.Abs(expected.Y))*1e-9);
     if(Math.Abs(br.Position.X-expected.X)>tol||Math.Abs(br.Position.Y-expected.Y)>tol||Math.Abs(br.ScaleFactors.X-1)>1e-9||Math.Abs(br.ScaleFactors.Y-1)>1e-9||Math.Abs(br.Rotation)>1e-9)throw new System.Exception("Persisted grid placement mismatch "+(i+1));
    }
   }
   say("GRID FRAME + CONTENT CLIP REOPEN OK | "+grid.Frames.Length);
  }
  static void CheckGridMath(){
   var frames=Enumerable.Range(0,13).Select(i=>new Extents3d(new Point3d(100*i,-30*i,0),new Point3d(100*i+420+(i%3)*100,-30*i+297+(i%4)*40,0))).ToArray();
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
   foreach(int columns in new[]{1,5,6,10,20}){
    var g=new FrameGrid(frames,columns,25);
    for(int i=0;i<frames.Length;i++){
     var ins=g.Insert(i);if(Math.Abs(ins.X+frames[i].MinPoint.X-g.X[i])>1e-6||Math.Abs(ins.Y+frames[i].MaxPoint.Y-g.Y[i])>1e-6)throw new System.Exception("Frame anchor regression");
     if(i>=columns&&Math.Abs(g.X[i]-g.X[i-columns])>1e-6)throw new System.Exception("Frame column regression");
     if(i%columns!=0){int prev=i-1;if(g.Y[i]!=g.Y[prev]||g.X[i]<g.X[prev]+frames[prev].MaxPoint.X-frames[prev].MinPoint.X+25-1e-6)throw new System.Exception("Frame row regression");}
     for(int j=0;j<i;j++){
      var a=frames[i];var b=frames[j];double ax=g.X[i]+a.MaxPoint.X-a.MinPoint.X,ay=g.Y[i]-(a.MaxPoint.Y-a.MinPoint.Y),bx=g.X[j]+b.MaxPoint.X-b.MinPoint.X,by=g.Y[j]-(b.MaxPoint.Y-b.MinPoint.Y);
      if(Math.Min(ax,bx)-Math.Max(g.X[i],g.X[j])>1e-6&&Math.Min(g.Y[i],g.Y[j])-Math.Max(ay,by)>1e-6)throw new System.Exception("Frame overlap regression");
     }
    }
   }
  }
  // Plot setup is separate from floating viewport camera/scale. Use exact
  // title-border window, a compatible device/media and paper 1:1.
  static void FitSheetPlot(Database db,string name,Action<string> say){
   if(say==null)say=_=>{};
   try{
    using(var tr=db.TransactionManager.StartTransaction()){
     var ld=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
     var layout=(Layout)tr.GetObject(ld.GetAt(name),OpenMode.ForRead);
     var paper=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
     var frame=FindPaperRectangle(paper,tr);
     if(!frame.HasValue||!ValidFrame(frame.Value)){say("PLOT FRAME SKIP | "+name+" | no closed outer rectangle");return;}
     var f=frame.Value;double w=f.MaxPoint.X-f.MinPoint.X,h=f.MaxPoint.Y-f.MinPoint.Y;
     // Revit DWG paper coordinates are normally millimetres. Only accept
     // plausible paper dimensions; preserve explicitly inch-based paper units.
     var units=layout.PlotPaperUnits;
     double factor=units==PlotPaperUnit.Inches&&Math.Max(w,h)<100?25.4:1;
     if(factor==1)units=PlotPaperUnit.Millimeters;
     double mmw=w*factor,mmh=h*factor;
     if(Math.Min(mmw,mmh)<70||Math.Max(mmw,mmh)>2500){say("PLOT FRAME SKIP | "+name+" | unqualified paper units");return;}
     var validator=PlotSettingsValidator.Current;
     string current=layout.PlotConfigurationName;
     string bestDevice=null,bestMedia=null;PlotRotation bestRotation=PlotRotation.Degrees000;double bestScore=double.PositiveInfinity;
     var devices=new[]{current,"DWG To PDF.pc3"}.Where(s=>!string.IsNullOrWhiteSpace(s)&&!s.Equals("None",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
     foreach(string device in devices){
      using(var trial=new PlotSettings(false)){
       try{
        trial.CopyFrom(layout);validator.SetPlotConfigurationName(trial,device,null);validator.RefreshLists(trial);
        var media=validator.GetCanonicalMediaNameList(trial).Cast<string>().ToArray();
        foreach(string medium in media){
         try{
          validator.SetCanonicalMediaName(trial,medium);
          var size=trial.PlotPaperSize;var margin=trial.PlotPaperMargins;
          double pw=size.X-margin.MinPoint.X-margin.MaxPoint.X,ph=size.Y-margin.MinPoint.Y-margin.MaxPoint.Y;
          for(int rot=0;rot<2;rot++){
           double aw=rot==0?pw:ph,ah=rot==0?ph:pw,sw=rot==0?size.X:size.Y,sh=rot==0?size.Y:size.X;
           if(aw+0.001<mmw||ah+0.001<mmh||sw>mmw*1.20+10||sh>mmh*1.20+10)continue;
           double score=Math.Abs(sw-mmw)/mmw+Math.Abs(sh-mmh)/mmh+(device.Equals(current,StringComparison.OrdinalIgnoreCase)?0:0.015);
           if(score<bestScore){bestScore=score;bestDevice=device;bestMedia=medium;bestRotation=rot==0?PlotRotation.Degrees000:PlotRotation.Degrees090;}
          }
         }catch(Autodesk.AutoCAD.Runtime.Exception){}
        }
       }catch(Autodesk.AutoCAD.Runtime.Exception ex){say("PLOT DEVICE SKIP | "+name+" | "+device+" | "+ex.Message);}
      }
     }
     if(bestDevice==null){say("PLOT FRAME SKIP | "+name+" | no compatible 1:1 media "+mmw+"x"+mmh);return;}
     using(var ps=new PlotSettings(false)){
      ps.CopyFrom(layout);
      validator.SetPlotConfigurationName(ps,bestDevice,bestMedia);validator.RefreshLists(ps);
      validator.SetPlotPaperUnits(ps,units);validator.SetPlotRotation(ps,bestRotation);
      validator.SetPlotType(ps,Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
      validator.SetPlotWindowArea(ps,new Extents2d(f.MinPoint.X,f.MinPoint.Y,f.MaxPoint.X,f.MaxPoint.Y));
      validator.SetUseStandardScale(ps,false);validator.SetCustomPrintScale(ps,new CustomScale(1.0,1.0));
      validator.SetPlotCentered(ps,true);validator.SetZoomToPaperOnUpdate(ps,true);
      layout.UpgradeOpen();layout.CopyFrom(ps);layout.PlotSettingsName="";
      var win=layout.PlotWindowArea;double eps=Math.Max(1e-6,Math.Max(w,h)*1e-8);
      if(layout.PlotType!=Autodesk.AutoCAD.DatabaseServices.PlotType.Window||!layout.PlotCentered||Math.Abs(win.MinPoint.X-f.MinPoint.X)>eps||Math.Abs(win.MinPoint.Y-f.MinPoint.Y)>eps||Math.Abs(win.MaxPoint.X-f.MaxPoint.X)>eps||Math.Abs(win.MaxPoint.Y-f.MaxPoint.Y)>eps)throw new System.Exception("Plot window verification failed");
      tr.Commit();
      say("PLOT FRAME 1:1 OK | "+name+" | "+bestDevice+" | "+bestMedia+" | "+bestRotation+" | "+f);
     }
    }
   }catch(System.Exception ex){say("PLOT FRAME WARNING | "+name+" | "+ex.Message+" | source page setup retained");}
  }
  static void MergeFlattened(List<SheetItem> sheets,string path,DwgVersion version,int columns,double gap,Action<string> say,Dictionary<string,Extents3d> paperFrames=null,Dictionary<string,Extents3d> paperEnvelopes=null,Dictionary<string,Point2d[]> originalClips=null){
   if(columns<1||gap<0||sheets.Count==0)throw new System.Exception("Invalid model grid");
   string stage="CLONE";
   var flats=sheets.Select(s=>s.FinalDwg).ToList();
   try{
    foreach(var s in sheets)ValidateFlattened(s.FinalDwg,s.Number);
   CheckGridMath();
   var frameList=new List<Extents3d>();
   foreach(string flat in flats){
    if(paperFrames!=null){
     if(!paperFrames.TryGetValue(flat,out var paperFrame))throw new System.Exception("Missing original paper frame "+flat);
     frameList.Add(paperFrame);
    }else{
     using(var fdb=Open(flat))using(var ft=fdb.TransactionManager.StartTransaction()){
      var fbt=(BlockTable)ft.GetObject(fdb.BlockTableId,OpenMode.ForRead);
      var fm=(BlockTableRecord)ft.GetObject(fbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
      var f=FindPaperRectangle(fm,ft)??PaperContentBounds(fm,ft);
      if(!f.HasValue||!ValidFrame(f.Value))throw new System.Exception("Invalid direct flattened fixture frame");
      frameList.Add(f.Value);
     }
    }
   }
   var envelopeList=new List<Extents3d>();
   for(int i=0;i<flats.Count;i++){
    Extents3d e;
    if(paperEnvelopes!=null){if(!paperEnvelopes.TryGetValue(flats[i],out e))throw new System.Exception("Missing paper content envelope "+flats[i]);}
    else e=frameList[i]; // direct synthetic fixture; no paper viewport projection
    envelopeList.Add(e);
   }
   var grid=new FrameGrid(frameList.ToArray(),columns,gap,envelopeList.ToArray());var finalClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);var restored=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   using(var target=new Database(true,true)){using(var dt=target.TransactionManager.StartTransaction()){var bt=(BlockTable)dt.GetObject(target.BlockTableId,OpenMode.ForWrite);var model=(BlockTableRecord)dt.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);for(int i=0;i<flats.Count;i++){stage="CLONE "+sheets[i].Number;say(stage);using(var src=Open(flats[i]))using(var st=src.TransactionManager.StartTransaction()){if(i==0)target.Insunits=src.Insunits;else if(src.Insunits!=target.Insunits)throw new System.Exception("Model paper units differ");var sbt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);var sm=(BlockTableRecord)st.GetObject(sbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);var ids=new ObjectIdCollection();foreach(ObjectId id in sm)if(st.GetObject(id,OpenMode.ForRead) is Entity)ids.Add(id);if(ids.Count==0)throw new System.Exception("Empty flattened model: "+sheets[i].Number);var block=new BlockTableRecord{Name="CSE_SHEET_"+(i+1).ToString("D4"),Origin=Point3d.Origin};var bid=bt.Add(block);dt.AddNewlyCreatedDBObject(block,true);var cloneMap=new IdMapping();src.WblockCloneObjects(ids,bid,cloneMap,DuplicateRecordCloning.MangleName,false);InDb(target,()=>{RepairRasterMap(src,target,st,dt,cloneMap,say);RestoreViewportClips(src,st,target,dt,cloneMap,bid,originalClips,finalClips,restored,say);});var br=new BlockReference(grid.Insert(i),bid);model.AppendEntity(br);dt.AddNewlyCreatedDBObject(br,true);say("GRID FRAME "+sheets[i].Number+" | row="+(i/columns+1)+" | col="+(i%columns+1)+" | anchor="+grid.X[i]+","+grid.Y[i]+" | frame="+grid.Frames[i]);}}dt.Commit();}stage="SAVE merged Model";say(stage);if(originalClips!=null&&restored.Count!=originalClips.Count)throw new System.Exception("Captured viewport count mismatch: "+restored.Count+" / "+originalClips.Count);InDb(target,()=>{ProtectMergedSheets(target,grid,say);VerifyFinalViewportClips(target,finalClips,say);});target.SaveAs(path,version);}using(var check=Open(path))using(var tr=check.TransactionManager.StartTransaction()){var bt=(BlockTable)tr.GetObject(check.BlockTableId,OpenMode.ForRead);var b=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);if(b.Cast<ObjectId>().Count()!=sheets.Count)throw new System.Exception("Model sheet count mismatch");}
   

    using(var gridCheck=Open(path)){VerifyGridPlacement(gridCheck,grid,say);VerifyFinalViewportClips(gridCheck,finalClips,say);}say("MODEL VERIFIED: "+sheets.Count+" sheets");
   }catch(System.Exception ex){say("MODEL FAILED AT "+stage+" | "+ex);throw new System.Exception(stage+": "+ex.Message,ex);}
  }
 }
}