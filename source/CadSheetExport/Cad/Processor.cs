using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.EditorInput;
#if CSE_CORE
using Acad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using Acad=Autodesk.AutoCAD.ApplicationServices.Application;
#endif
using CadSso;
#if !CSE_CORE
[assembly: CommandClass(typeof(CadSheetExport.Processor))]
#endif
namespace CadSheetExport {
 public partial class Processor {
#if CSE_CORE
  public static void RunHeadless(string path){
   string work=Path.GetDirectoryName(Path.GetFullPath(path));
   try{
    File.WriteAllText(Path.Combine(work,"state.txt"),"PROCESSING");
    File.WriteAllText(Path.Combine(work,"phase.txt"),"INVENTORY");InspectSourceLayouts(Job.Read(path),work);File.WriteAllText(Path.Combine(work,"phase.txt"),"PREFLIGHT");
    Environment.SetEnvironmentVariable("CSE_PROBE_DIR",work);
    var probeJob=Job.Read(path);ProbeFor(probeJob.Model?"C":probeJob.Combine?"B":"A");
    string probe=Path.Combine(work,"probe.result");
    if(!File.Exists(probe)||File.ReadAllText(probe)!="PASS")throw new System.Exception("Headless engine preflight failed: "+(File.Exists(probe)?File.ReadAllText(probe):"no probe result")+" | See probe.log");
    File.WriteAllText(Path.Combine(work,"phase.txt"),"PACK / NORMALIZE");Run(path,null,false).GetAwaiter().GetResult();
   }catch(System.Exception ex){File.WriteAllText(Path.Combine(work,"state.txt"),"FAILED | "+ex);System.Console.WriteLine("CSE ERROR: "+ex);}
  }
#else
  [CommandMethod("CSEHEALTH",CommandFlags.Session)]
  public void Health(){var ed=Acad.DocumentManager.MdiActiveDocument?.Editor;if(ed==null)return;
   string root=Path.Combine(Path.GetTempPath(),"CSE_HEALTH_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
   try{ed.WriteMessage("\nCSE 1.3 | CLR="+Environment.Version+" | ACADVER="+Acad.GetSystemVariable("ACADVER")+" | DLL="+typeof(Processor).Assembly.Location);string dwg=Path.Combine(root,"smoke.dwg");string layoutName;
    using(var db=new Database(true,true)){layoutName=Layouts(db,false).First();InDb(db,()=>LayoutManager.Current.CurrentLayout=layoutName);db.SaveAs(dwg,DwgVersion.AC1032);}
    MakeDst(Path.Combine(root,"smoke.dst"),"CSE smoke",new List<SheetItem>{new SheetItem{Number="TEST-01",Title="Smoke test",FinalDwg=dwg,Layout=layoutName}});StampAssociation(new SheetItem{FinalDwg=dwg,Layout=layoutName},Path.Combine(root,"smoke.dst"),DwgVersion.AC1032);ed.WriteMessage("\nCSEHEALTH PASS: DWG + SSO create/import/reopen + association marker. "+root);
   }catch(System.Exception ex){ed.WriteMessage("\nCSEHEALTH FAIL: "+ex+"\n"+root);}}

  [CommandMethod("CSEAUTO",CommandFlags.Session)]
  public async void AutoRun(){var ed=Acad.DocumentManager.MdiActiveDocument?.Editor;if(ed==null)return;string path=Environment.GetEnvironmentVariable("CSE_JOB");Environment.SetEnvironmentVariable("CSE_JOB",null);if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)){ed.WriteMessage("\nCSEAUTO: no valid job in startup environment. Use CSEPROCESS for recovery.");return;}string probe=Path.Combine(Path.GetDirectoryName(path),"probe.result");if(Environment.GetEnvironmentVariable("CSE_OWN_WORKER")=="1"&&(!File.Exists(probe)||File.ReadAllText(probe)!="PASS")){File.WriteAllText(Path.Combine(Path.GetDirectoryName(path),"state.txt"),"FAILED | AutoCAD DWG engine preflight failed | "+(File.Exists(probe)?File.ReadAllText(probe):"CSEPROBE not loaded"));}else await SafeRun(path,ed,false);if(Environment.GetEnvironmentVariable("CSE_OWN_WORKER")=="1"){var d=Acad.DocumentManager.MdiActiveDocument;try{d?.SendStringToExecute(Convert.ToInt32(Acad.GetSystemVariable("DBMOD"))==0?"_.QUIT\n":"_.QUIT\n_N\n",true,false,false);}catch(System.Exception){}}}
  [CommandMethod("CSEPROCESS",CommandFlags.Session)]
  public async void Process(){var ed=Acad.DocumentManager.MdiActiveDocument?.Editor;if(ed==null)return;var opt=new PromptOpenFileOptions("\nChọn job.xml để phục hồi"){Filter="CAD Sheet Export job (*.xml)|*.xml"};var p=ed.GetFileNameForOpen(opt);if(p.Status==PromptStatus.OK)await SafeRun(p.StringResult,ed,true);}
  static bool busy;
  static async System.Threading.Tasks.Task SafeRun(string path,Editor ed,bool recovery){if(busy){ed.WriteMessage("\nCSE: job already running.");return;}busy=true;string work=Path.GetDirectoryName(Path.GetFullPath(path));try{File.WriteAllText(Path.Combine(work,"state.txt"),"PROCESSING");await Run(path,ed,recovery);}catch(System.Exception e){File.WriteAllText(Path.Combine(work,"state.txt"),"FAILED\r\n"+e);ed.WriteMessage("\nCSE ERROR: "+e);if(Environment.GetEnvironmentVariable("CSE_OWN_WORKER")!="1")Acad.ShowAlertDialog("CAD Sheet Export: FAILED. See state.txt and log in "+work);}finally{busy=false;}}
#endif
  static async System.Threading.Tasks.Task Run(string path,Editor ed,bool recovery){
   var j=Job.Read(path);string work=Path.GetDirectoryName(Path.GetFullPath(path));
   void Say(string t){
    File.AppendAllText(Path.Combine(work,"cad_process.log"),DateTime.Now.ToString("HH:mm:ss")+" "+t+Environment.NewLine);
    try{if(ed!=null)ed.WriteMessage("\n"+t);else System.Console.WriteLine(t);}catch(System.Exception){}
   }
   string rawRoot=Path.GetFullPath(Path.Combine(work,"DWG"))+Path.DirectorySeparatorChar;
   if(j.Sheets==null||j.Sheets.Count==0)throw new System.Exception("Job không có Sheet.");
   if(j.Sheets.GroupBy(x=>x.Layout,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))throw new System.Exception("Layout trùng trong job.");
   var ok=j.Sheets.Where(s=>s.Status=="EXPORTED"&&!string.IsNullOrWhiteSpace(s.Source)&&File.Exists(s.Source)).ToList();
   if(!j.AllowPartialExport&&ok.Count!=j.Sheets.Count)throw new System.Exception("Thiếu DWG nguồn; không ghi đè hồ sơ hiện hữu.");
   if(ok.Count==0)throw new System.Exception("Không có DWG nguồn hợp lệ để xử lý.");
   if(ok.Any(s=>!Path.GetFullPath(s.Source).StartsWith(rawRoot,StringComparison.OrdinalIgnoreCase)))throw new System.Exception("Job có đường dẫn ngoài thư mục DWG.");
   string output=string.IsNullOrWhiteSpace(j.Output)?Directory.CreateDirectory(Path.Combine(work,"RECOVER_"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName:Path.GetFullPath(j.Output);
   if(!Directory.Exists(output))throw new System.Exception("Output directory missing.");
   if(!j.DirectOutput&&!string.IsNullOrWhiteSpace(j.Output)&&!string.Equals(Path.GetDirectoryName(work),output,StringComparison.OrdinalIgnoreCase))throw new System.Exception("Invalid output root.");
   string runId="CSE_"+Guid.NewGuid().ToString("N").Substring(0,16);
   string stage=Directory.CreateDirectory(Path.Combine(work,"S")).FullName;
   var success=new List<SheetItem>();DwgVersion v=Version(j.Version);var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var pack=new LinkPack(stage,v,Say,Path.Combine(output,"Links"));
   var planned=(j.Combine||j.Model?new[]{Names.RequestedStem(j.CombinedName,".dwg")+".dwg"}:ok.Select(s=>Names.RequestedStem(s.FileName,".dwg")+".dwg").ToArray()).ToList();
   if(j.CreateDst&&!j.Model)planned.Add(Names.RequestedStem(j.SetName,".dst")+".dst");
   if(planned.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=planned.Count)throw new System.Exception("Duplicate output filenames.");
   var approvals=new HashSet<string>(j.ApprovedOverwrite??new List<string>(),StringComparer.OrdinalIgnoreCase);
   void CheckDestination(string name){
    if(!planned.Contains(name,StringComparer.OrdinalIgnoreCase))throw new System.Exception("Unplanned output: "+name);
    string dest=Path.Combine(output,name);
    if(File.Exists(dest)){
     if(!approvals.Contains(name))throw new System.Exception("File tồn tại nhưng chưa được xác nhận ghi đè: "+name);
     using(var probe=new FileStream(dest,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
    }
   }
   foreach(string n in planned)CheckDestination(n);
   bool combined=false,dstOk=false,complete=false;
   var published=new List<KeyValuePair<string,string>>();
   string installedLinks=null;FileStream publishGate=null;var installedLinkFiles=new List<string>();bool linksDirCreated=false;
   try{
    foreach(var s in ok){
     File.WriteAllText(Path.Combine(work,"phase.txt"),"PACK "+(success.Count+1)+"/"+ok.Count+" "+s.Number);Say("Kiểm tra "+s.Number);
     string stem="S"+(success.Count+1).ToString("D4");
     if(!used.Add(stem))throw new System.Exception("Duplicate staged name: "+stem);
     string final=Path.Combine(stage,stem+".dwg");
     try{
      bool strategyKnownMerged=!string.IsNullOrWhiteSpace(s.ExportStrategy)&&s.ExportStrategy.IndexOf("XREF",StringComparison.OrdinalIgnoreCase)<0;
      if(!j.ExternalRefs){
       if(strategyKnownMerged)Say("XREF SKIP (MERGED) | "+s.Number);
       else BindLocalXrefsIfNeeded(s.Source,v,Say,s.Number);
      }
      Say("PACK SOURCE "+s.Number+" | "+s.Source+" -> "+final);
      string linkStem=Path.Combine(runId,"L"+(success.Count+1).ToString("D4"));
      bool hasExternalLinks,unexpectedXref;
      pack.Publish(s.Source,final,linkStem,out hasExternalLinks,!j.ExternalRefs&&strategyKnownMerged,out unexpectedXref);
      if(unexpectedXref){
       Say("XREF UNEXPECTED IN MERGED SHEET | "+s.Number+" | binding fallback");
       BindLocalXrefsIfNeeded(s.Source,v,Say,s.Number);
       pack.Publish(s.Source,final,linkStem,out hasExternalLinks);
      }
      Say("NORMALIZE "+s.Number+" | "+final);if(!j.Model&&j.Combine)s.FinalDwg=PrepareFastNativeABSheet(final,s.Layout,v,Say);else{s.FinalDwg=Normalize(final,s.Layout,v,Say,!j.Model);if(!j.Model)PrepareEditableLayoutFile(s.FinalDwg,s.Layout,v,Say);}
      if(hasExternalLinks){
       Say("CHECK LINKS "+s.Number);if(!j.Combine&&!j.Model)LinkPack.RefreshRaster(final,v,Say);LinkPack.Check(final);
      }
      s.Status="LAYOUT_OK";success.Add(s);
     }catch(System.Exception ex){s.Status="LAYOUT_ERROR";s.Detail=ex.ToString();throw new System.Exception("Sheet "+s.Number+" | "+ex.Message,ex);}
    }
    if(j.Combine||j.Model){
     File.WriteAllText(Path.Combine(work,"phase.txt"),j.Model?"PROJECT / MERGE MODEL":"MERGE LAYOUTS");if(!j.Model)CloseNativeABSession();string merged=Path.Combine(stage,"M.dwg");
     if(j.Model){
      var sheetFrames=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);var sheetEnvelopes=new Dictionary<string,Extents3d>(StringComparer.OrdinalIgnoreCase);var originalClips=new Dictionary<string,Point2d[]>(StringComparer.OrdinalIgnoreCase);var sheetScales=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
      var detectedScales=success.Select(s=>DetermineSheetTrueScale(s.FinalDwg,s.Layout,Say)).ToArray();
      double fallbackScale=DominantTrueScale(detectedScales);
      for(int idx=0;idx<success.Count;idx++){
       var s=success[idx];
       double sheetScale=detectedScales[idx]>0?detectedScales[idx]:fallbackScale;
       string flat=Path.Combine(stage,"F"+(idx+1).ToString("D4")+".dwg");
       Extents3d envelope;Extents3d frame=ReadPaperFrame(s.FinalDwg,s.Layout,Say,out envelope);
       sheetFrames.Add(flat,ScaleExtents(frame,sheetScale));sheetEnvelopes.Add(flat,ScaleExtents(envelope,sheetScale));sheetScales.Add(flat,sheetScale);
       Say("MODEL TRUE SCALE | "+s.Number+" | scale=1:"+DimNum(sheetScale));
       FlattenProjected(s.FinalDwg,s.Layout,flat,v,Say,originalClips,sheetScale);
       s.FinalDwg=flat;
      }
      double verticalGap=j.Gap;string gapPath=Path.Combine(work,"model-gap-y.txt");
       if(File.Exists(gapPath)&&(!double.TryParse(File.ReadAllText(gapPath),System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out verticalGap)||verticalGap<0||verticalGap>100000))throw new System.Exception("Invalid Model C vertical gap in mm");
       MergeEditable(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips,verticalGap,sheetScales);
     }else Merge(success,merged,v,Say);
     Say("CHECK MERGED LINKS "+merged);LinkPack.MakePortable(merged,v,Say);LinkPack.Check(merged);
     foreach(var s in success){s.FinalDwg=merged;s.Status=j.Model?"MODEL_BETA":"MERGED_BETA";}
     combined=true;
    }
    // Assets use a unique per-run namespace. Existing asset folders are never overwritten.
        // Acquire a gate shared with the Revit watchdog before any output mutation.
    publishGate=new FileStream(Path.Combine(work,"publish.gate"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    if(File.Exists(Path.Combine(work,"cancel.request")))throw new System.OperationCanceledException("Cancelled before publishing");
    File.WriteAllText(Path.Combine(work,"publish.started"),DateTime.UtcNow.ToString("o"));
    File.WriteAllText(Path.Combine(work,"phase.txt"),"PUBLISH DWG / LINKS");
    Say("PUBLISH BEGIN");
    string stagedLinks=Path.Combine(stage,"Links");
    if(Directory.Exists(stagedLinks)){
     installedLinks=Path.Combine(output,"Links");
     if(!Directory.Exists(installedLinks)){Directory.CreateDirectory(installedLinks);linksDirCreated=true;}
     InstallLinksDeduped(stagedLinks,installedLinks,installedLinkFiles,Say);
    }
    foreach(var group in success.GroupBy(x=>x.FinalDwg,StringComparer.OrdinalIgnoreCase)){
     string src=group.Key,name=j.Combine||j.Model?Names.RequestedStem(j.CombinedName,".dwg")+".dwg":Names.RequestedStem(group.First().FileName,".dwg")+".dwg",dest=Path.Combine(output,name);
     CheckDestination(name);
     string pending=Path.Combine(output,".cse_"+Guid.NewGuid().ToString("N").Substring(0,12)+".tmp");
     try{
      File.Copy(src,pending,false);
      if(File.Exists(dest)){
       if(!approvals.Contains(name))throw new System.Exception("Unapproved overwrite: "+name);
       string bak=Path.Combine(output,".cse_"+Guid.NewGuid().ToString("N")+".backup");
       File.Replace(pending,dest,bak);
       published.Add(new KeyValuePair<string,string>(dest,bak));
      }else{
       File.Move(pending,dest);published.Add(new KeyValuePair<string,string>(dest,null));
      }
     }finally{if(File.Exists(pending))File.Delete(pending);}
     LinkPack.Check(dest);
     foreach(var s in group)s.FinalDwg=dest;
    }
    if(j.CreateDst&&!j.Model){
     string name=Names.RequestedStem(j.SetName,".dst")+".dst",dest=Path.Combine(output,name);
     CheckDestination(name);
     // Create DST in the destination directory under a unique temporary name.
     // Relative sheet references remain valid after the file is renamed.
     string pendingDst=Path.Combine(output,"_CSE_DST_"+Guid.NewGuid().ToString("N")+".dst");
     try{
      File.WriteAllText(Path.Combine(work,"phase.txt"),"CREATE DST / COM");Say("DST BEGIN "+pendingDst);MakeDst(pendingDst,j.SetName,success);Say("DST CREATE OK "+pendingDst);
      CheckDestination(name);
      if(File.Exists(dest)){
       if(!approvals.Contains(name))throw new System.Exception("Unapproved overwrite: "+name);
       string bak=Path.Combine(output,".cse_"+Guid.NewGuid().ToString("N")+".backup");
       File.Replace(pendingDst,dest,bak);published.Add(new KeyValuePair<string,string>(dest,bak));
      }else{
       File.Move(pendingDst,dest);published.Add(new KeyValuePair<string,string>(dest,null));
      }
     }finally{if(File.Exists(pendingDst))File.Delete(pendingDst);}
     foreach(var group in success.GroupBy(s=>s.FinalDwg,StringComparer.OrdinalIgnoreCase)){
      File.WriteAllText(Path.Combine(work,"phase.txt"),"STAMP DST ASSOCIATION");Say("DST STAMP "+group.Key);StampAssociation(group.First(),dest,v);LinkPack.Check(group.Key);
     }
     dstOk=true;
    }
    complete=true;
   }catch(System.Exception ex){
    File.WriteAllText(Path.Combine(work,"phase.txt"),"ROLLBACK");Say("EXPORT FAILED: "+ex);
    bool rollbackOk=true;
    foreach(var pair in published.AsEnumerable().Reverse()){
     try{
      if(pair.Value==null){if(File.Exists(pair.Key))File.Delete(pair.Key);}
      else if(File.Exists(pair.Value)){if(File.Exists(pair.Key))File.Replace(pair.Value,pair.Key,null);else File.Move(pair.Value,pair.Key);}
      else throw new System.Exception("Rollback backup missing: "+pair.Key);
     }catch(System.Exception rollback){rollbackOk=false;Say("ROLLBACK ERROR: "+rollback+" | backup="+pair.Value);}
    }
    if(rollbackOk&&installedLinks!=null){
     // Remove only files this run created; never touch pre-existing Links content.
     foreach(string lf in installedLinkFiles)try{if(File.Exists(lf))File.Delete(lf);}catch(System.Exception cleanup){Say("Links cleanup warning: "+cleanup.Message);}
     try{if(linksDirCreated&&Directory.Exists(installedLinks)&&!Directory.EnumerateFileSystemEntries(installedLinks).Any())Directory.Delete(installedLinks);}catch(System.Exception cleanup){Say("Links cleanup warning: "+cleanup.Message);}
    }
    File.WriteAllText(Path.Combine(work,"merge_error.txt"),ex.ToString());
    string first=ex.Message;string state="FAILED | Layout "+success.Count+"/"+j.Sheets.Count+" | "+first+" | Recovery: "+stage;
    File.WriteAllText(Path.Combine(work,"state.txt"),state);
    Names.Csv(Path.Combine(work,"sheet_index.csv"),j.Sheets);return;
   }
   finally{try{if(publishGate!=null)publishGate.Dispose();}finally{CloseNativeABSession();}}
   if(complete){
    foreach(var pair in published)if(pair.Value!=null)try{File.Delete(pair.Value);}catch(System.Exception ex){Say("Backup cleanup warning: "+pair.Value+" | "+ex.Message);}
    Names.Csv(Path.Combine(work,"sheet_index.csv"),j.Sheets);j.Write(Path.Combine(work,"processed_job.xml"));
    string result="SUCCESS | Layout "+success.Count+"/"+j.Sheets.Count+" | Merge="+(combined?"BETA_OK":"NOT_REQUESTED")+" | DST="+(dstOk?"OK":"NOT_REQUESTED")+" | Output: "+output;
    Say(result);File.WriteAllText(Path.Combine(work,"state.txt"),result);
   }
  }
  static DwgVersion Version(string s){switch(s){case "R2007":return DwgVersion.AC1021;case "R2010":return DwgVersion.AC1024;case "R2013":return DwgVersion.AC1027;case "R2018":return DwgVersion.AC1032;default:throw new System.Exception("Không hỗ trợ version: "+s);}}
  static void CopyTree(string from,string to){foreach(var f in Directory.GetFiles(from))File.Copy(f,Path.Combine(to,Path.GetFileName(f)),false);foreach(var d in Directory.GetDirectories(from))CopyTree(d,Directory.CreateDirectory(Path.Combine(to,Path.GetFileName(d))).FullName);}
  static void InstallLinksDeduped(string from,string to,List<string> installed,Action<string> say){
   from=Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar);
   foreach(var f in Directory.GetFiles(from,"*",SearchOption.AllDirectories)){
    string rel=Path.GetFullPath(f).Substring(from.Length+1);
    string dest=Path.Combine(to,rel);
    Directory.CreateDirectory(Path.GetDirectoryName(dest));
    if(File.Exists(dest)){
     if(!string.Equals(LinkPack.ComputeSha256(f),LinkPack.ComputeSha256(dest),StringComparison.OrdinalIgnoreCase))throw new System.Exception("Links file collision with different content: "+dest);
     say("LINK REUSE | "+rel);continue;
    }
    File.Copy(f,dest,false);installed.Add(dest);
   }
  }
  static Database Open(string p){
   p=Path.GetFullPath(p);
   var db=new Database(false,true);
   try{
    if(!File.Exists(p))throw new FileNotFoundException("DWG not found",p);
    db.ReadDwgFile(p,FileOpenMode.OpenForReadAndAllShare,true,"");
    db.CloseInput(true);return db;
   }catch(System.Exception ex){db.Dispose();throw new System.Exception("READ DWG: "+p+" | "+ex.Message,ex);}
  }
  static List<string> Layouts(Database db,bool contentOnly){using(var tr=db.TransactionManager.StartTransaction()){var dict=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);var names=new List<string>();foreach(DBDictionaryEntry e in dict){var l=(Layout)tr.GetObject(e.Value,OpenMode.ForRead);if(l.ModelType)continue;var b=(BlockTableRecord)tr.GetObject(l.BlockTableRecordId,OpenMode.ForRead);var vps=l.GetViewports();ObjectId overall=vps.Count>0?vps[0]:ObjectId.Null;bool content=false;foreach(ObjectId id in b){if(id==overall)continue;if(tr.GetObject(id,OpenMode.ForRead) is Viewport vp&&vp.Number==1)continue;content=true;break;}if(!contentOnly||content)names.Add(l.LayoutName);}return names;}}
  static void InDb(Database db,Action a){var old=HostApplicationServices.WorkingDatabase;try{HostApplicationServices.WorkingDatabase=db;a();}finally{HostApplicationServices.WorkingDatabase=old;}}
  static string ResolveLocalXrefPath(string ownerDwgPath,string rawPath,string blockName,string sheetLabel){
   if(string.IsNullOrWhiteSpace(rawPath))throw new System.Exception("Xref '"+blockName+"' trên Sheet "+sheetLabel+" có đường dẫn rỗng.");
   string dir=Path.GetDirectoryName(Path.GetFullPath(ownerDwgPath));
   string candidate=Path.GetFullPath(Path.IsPathRooted(rawPath)?rawPath:Path.Combine(dir,rawPath));
   if(File.Exists(candidate))return candidate;
   string sameFolder=Path.GetFullPath(Path.Combine(dir,Path.GetFileName(rawPath)));
   if(File.Exists(sameFolder))return sameFolder;
   throw new System.Exception("Không tìm thấy file Xref '"+blockName+"' ("+rawPath+") cho Sheet "+sheetLabel+" tại "+dir);
  }
  internal static int BindLocalXrefsIfNeeded(string dwgPath,DwgVersion version,Action<string> log,string sheetLabel=null){
   if(log==null)log=_=>{};
   string label=string.IsNullOrWhiteSpace(sheetLabel)?Path.GetFileNameWithoutExtension(dwgPath):sheetLabel;
   return BindLocalXrefsRecursive(Path.GetFullPath(dwgPath),version,log,label,new HashSet<string>(StringComparer.OrdinalIgnoreCase),new HashSet<string>(StringComparer.OrdinalIgnoreCase));
  }
  static int BindLocalXrefsRecursive(string dwgPath,DwgVersion version,Action<string> log,string label,HashSet<string> activeChain,HashSet<string> completed){
   if(completed.Contains(dwgPath))return 0;
   if(!activeChain.Add(dwgPath))throw new System.Exception("Phát hiện vòng lặp Xref trong "+dwgPath);
   try{
    var directXrefs=new List<KeyValuePair<string,string>>();
    using(var scan=Open(dwgPath))using(var tr=scan.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(scan.BlockTableId,OpenMode.ForRead);
     foreach(ObjectId bid in bt){
      var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
      if(b.IsDependent)continue;
      if(b.IsFromExternalReference||b.IsFromOverlayReference)
       directXrefs.Add(new KeyValuePair<string,string>(b.Name,b.PathName));
     }
    }
    if(directXrefs.Count==0){completed.Add(dwgPath);return 0;}
    var resolvedByBlock=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    foreach(var kv in directXrefs){
     resolvedByBlock[kv.Key]=ResolveLocalXrefPath(dwgPath,kv.Value,kv.Key,label);
    }
    int nestedBound=0;
    foreach(string childPath in resolvedByBlock.Values.Distinct(StringComparer.OrdinalIgnoreCase)){
     nestedBound+=BindLocalXrefsRecursive(childPath,version,log,label+"/"+Path.GetFileNameWithoutExtension(childPath),activeChain,completed);
    }
    string dir=Path.GetDirectoryName(dwgPath);
    string temp=Path.Combine(dir,"XB"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");
    string prevCwd=Environment.CurrentDirectory;
    try{
     Environment.CurrentDirectory=dir;
     using(var db=Open(dwgPath)){
      InDb(db,()=>{
       using(var tr=db.TransactionManager.StartTransaction()){
        var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
        foreach(ObjectId bid in bt){
         var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
         if(b.IsDependent||(!b.IsFromExternalReference&&!b.IsFromOverlayReference))continue;
         string absPath;
         if(!resolvedByBlock.TryGetValue(b.Name,out absPath))absPath=ResolveLocalXrefPath(dwgPath,b.PathName,b.Name,label);
         b.UpgradeOpen();
         b.PathName=absPath;
         if(b.IsFromOverlayReference)b.IsFromOverlayReference=false;
        }
        tr.Commit();
       }
       db.ResolveXrefs(true,false);
       var xrefIds=new ObjectIdCollection();
       using(var tr=db.TransactionManager.StartTransaction()){
        var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
        foreach(ObjectId bid in bt){
         var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
         if(b.IsDependent||(!b.IsFromExternalReference&&!b.IsFromOverlayReference))continue;
         if(b.XrefStatus!=XrefStatus.Resolved)
          throw new System.Exception("Xref '"+b.Name+"' không ở trạng thái Resolved ("+b.XrefStatus+") trên Sheet "+label);
         xrefIds.Add(bid);
        }
       }
       if(xrefIds.Count>0)db.BindXrefs(xrefIds,true);
       db.SaveAs(temp,version);
      });
     }
     using(var verify=Open(temp))using(var tr=verify.TransactionManager.StartTransaction()){
      var bt=(BlockTable)tr.GetObject(verify.BlockTableId,OpenMode.ForRead);
      var remaining=new List<string>();
      foreach(ObjectId bid in bt){
       var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
       if(!b.IsDependent&&(b.IsFromExternalReference||b.IsFromOverlayReference))remaining.Add(b.Name);
      }
      if(remaining.Count>0)
       throw new System.Exception("Bind Xref chưa hoàn tất cho Sheet "+label+"; còn sót Xref: "+string.Join(", ",remaining));
     }
     File.SetAttributes(dwgPath,FileAttributes.Normal);
     File.Replace(temp,dwgPath,null);
    }catch(System.Exception ex){
     log("XREF BIND ERROR | "+label+" | "+ex.Message);
     throw;
    }finally{
     try{Environment.CurrentDirectory=prevCwd;}catch{}
     if(File.Exists(temp)){try{File.Delete(temp);}catch{}}
    }
    int total=directXrefs.Count+nestedBound;
    log("XREF BOUND | "+label+" | count="+directXrefs.Count+(nestedBound>0?" | nested="+nestedBound:""));
    completed.Add(dwgPath);
    return total;
   }finally{
    activeChain.Remove(dwgPath);
   }
  }
  static string Normalize(string path,string newName,DwgVersion version,Action<string> report=null,bool fitPlot=false){string temp=Path.Combine(Path.GetDirectoryName(path),"N"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");try{using(var db=Open(path)){var paper=Layouts(db,true);if(paper.Count!=1)throw new System.Exception("Yêu cầu đúng một Layout có nội dung; tìm thấy "+paper.Count);string old=paper[0];InDb(db,()=>{var lm=LayoutManager.Current;if(!old.Equals(newName,StringComparison.OrdinalIgnoreCase)){if(Layouts(db,false).Contains(newName,StringComparer.OrdinalIgnoreCase))throw new System.Exception("Tên Layout đã tồn tại.");lm.RenameLayout(old,newName);}lm.CurrentLayout=newName;});if(fitPlot)InDb(db,()=>FitSheetPlot(db,newName,report));try{db.SaveAs(temp,version);}catch(System.Exception ex){throw new System.Exception("NORMALIZE SAVE: "+temp+" | "+ex.Message,ex);}}using(var check=Open(temp)){if(!Layouts(check,true).Contains(newName,StringComparer.OrdinalIgnoreCase))throw new System.Exception("Không xác nhận Layout đã đổi tên.");}File.Replace(temp,path,null);return path;}finally{if(File.Exists(temp))File.Delete(temp);}}
  sealed class LayerAndLayout {public ObjectId Layer; public ObjectId Layout; public List<ObjectId> Viewports; public List<ViewportSnapshot> ViewportStates; public int Entities;}
  static ObjectId MapViewportSymbol(Database src,ObjectId owner,ObjectId old,Dictionary<ObjectId,ObjectId> pairs){
   if(pairs.TryGetValue(old,out var mapped)&&!mapped.IsNull&&!mapped.IsErased)return mapped;
   var ids=new ObjectIdCollection();ids.Add(old);
   var map=new IdMapping();src.WblockCloneObjects(ids,owner,map,DuplicateRecordCloning.MangleName,false);
   foreach(IdPair pair in map)if(!pair.Value.IsNull)pairs[pair.Key]=pair.Value;
   if(!pairs.TryGetValue(old,out mapped)||mapped.IsNull||mapped.IsErased)throw new System.Exception("Cannot map viewport symbol: "+old.Handle);
   return mapped;
  }
  static void Merge(List<SheetItem> sheets,string path,DwgVersion v,Action<string> say=null){
   if(say==null)say=_=>{};
   if(sheets==null||sheets.Count==0)throw new System.Exception("No sheets to merge.");
   if(File.Exists(path))throw new System.Exception("Merged DWG already exists: "+path);
#if CSE_CORE
   string exe=System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
   if(!Path.GetFileName(exe).Equals("accoreconsole.exe",StringComparison.OrdinalIgnoreCase))throw new System.Exception("Active Layout worker requires Core Console.");
   string folder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path),"B"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
   string boot=Path.Combine(folder,"BOOT.dwg"),plan=Path.Combine(folder,"plan.xml"),script=Path.Combine(folder,"run.scr"),state=Path.Combine(folder,"state.txt"),trace=Path.Combine(folder,"active_merge.log"),console=Path.Combine(folder,"console.log");
   using(var db=new Database(true,true))db.SaveAs(boot,DwgVersion.AC1032);
   new Job{Combine=true,Silent=true,CreateDst=false,Version=v.ToString(),Output=Path.GetFullPath(path),Sheets=sheets}.Write(plan);
   string appRoot=Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(typeof(Processor).Assembly.Location)).FullName).FullName;
   if(!Directory.Exists(Path.Combine(appRoot,"AP.CSE.Headless.bundle")))throw new System.Exception("Active worker AppBundle missing: "+appRoot);
   File.WriteAllText(script,"CSEHEADLESS\r\n_.QUIT\r\n_Y\r\n",System.Text.Encoding.ASCII);
   var psi=new System.Diagnostics.ProcessStartInfo(exe,"/i \""+boot+"\" /al \""+appRoot+"\" /s \""+script+"\""){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.Unicode,StandardErrorEncoding=System.Text.Encoding.Unicode};
   psi.EnvironmentVariables["CSE_JOB"]=plan;psi.EnvironmentVariables["CSE_ACTIVE_LAYOUT_PLAN"]=plan;
   psi.EnvironmentVariables["CSE_ACTIVE_PARENT_PID"]=System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
   say("ACTIVE LAYOUT WORKER START | "+folder);
   using(var child=System.Diagnostics.Process.Start(psi)){
    if(child==null)throw new System.Exception("Cannot start active Layout worker.");
    var gate=new object();
    System.Diagnostics.DataReceivedEventHandler receive=(sender,e)=>{if(e.Data!=null)lock(gate){try{File.AppendAllText(console,e.Data+Environment.NewLine);}catch(IOException){}}};
    child.OutputDataReceived+=receive;child.ErrorDataReceived+=receive;child.BeginOutputReadLine();child.BeginErrorReadLine();
    var clock=System.Diagnostics.Stopwatch.StartNew();long lastLength=0;var lastProgress=clock.Elapsed;TimeSpan? done=null;
    // Native CAD sort, layout activation, DWG/DXF writes can spend minutes
    // inside unmanaged code without a managed log callback. CPU activity is
    // evidence of liveness, not proof of forward progress: bound both.
    TimeSpan lastCpu=TimeSpan.Zero,lastCpuActive=clock.Elapsed,lastCpuPoll=TimeSpan.Zero,lastCpuReport=TimeSpan.Zero;
    try{lastCpu=child.TotalProcessorTime;}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
    try{
     while(!child.WaitForExit(250)){
      string status="";try{if(File.Exists(state))status=File.ReadAllText(state);}catch(IOException){}
      if(File.Exists(trace)){
       long size=new FileInfo(trace).Length;
       if(size!=lastLength){lastLength=size;lastProgress=clock.Elapsed;say("ACTIVE LAYOUT PROGRESS | "+size+" bytes | "+folder);}
      }
      if(status.StartsWith("SUCCESS |",StringComparison.Ordinal)||status.StartsWith("FAILED",StringComparison.Ordinal)){
       if(!done.HasValue)done=clock.Elapsed;
       if(clock.Elapsed-done.Value>TimeSpan.FromSeconds(5)){child.Kill();child.WaitForExit(10000);break;}
      }else{
       if(clock.Elapsed-lastCpuPoll>=TimeSpan.FromSeconds(2)){
        lastCpuPoll=clock.Elapsed;
        try{
         child.Refresh();var cpu=child.TotalProcessorTime;
         if(cpu-lastCpu>=TimeSpan.FromMilliseconds(100)){
          lastCpuActive=clock.Elapsed;
          if(clock.Elapsed-lastCpuReport>=TimeSpan.FromSeconds(15)&&clock.Elapsed-lastProgress>=TimeSpan.FromSeconds(15)){
           lastCpuReport=clock.Elapsed;
           say("ACTIVE LAYOUT BUSY | child CPU="+cpu.TotalSeconds.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)+" s | no trace update="+(int)(clock.Elapsed-lastProgress).TotalSeconds+" s | "+folder);
          }
         }
         lastCpu=cpu;
        }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
       }
       bool silent=clock.Elapsed-lastProgress>TimeSpan.FromMinutes(2);
       bool inactive=clock.Elapsed-lastCpuActive>TimeSpan.FromMinutes(2);
       bool stageLimit=clock.Elapsed-lastProgress>TimeSpan.FromMinutes(30);
       bool jobLimit=clock.Elapsed>TimeSpan.FromMinutes(110);
       if((silent&&inactive)||stageLimit||jobLimit){
        string tail="";try{if(File.Exists(trace))tail=File.ReadLines(trace).LastOrDefault()??"";}catch(IOException){}
        say("ACTIVE LAYOUT WATCHDOG | silent="+silent+" | inactive="+inactive+" | stageLimit="+stageLimit+" | jobLimit="+jobLimit+" | last="+tail);
        throw new System.Exception("Active Layout worker stalled or exceeded safety limit | last="+tail+" | Recovery: "+folder);
       }
      }
     }
    }finally{if(!child.HasExited){try{child.Kill();child.WaitForExit(10000);}catch(System.Exception){}}}
   }
   string result=File.Exists(state)?File.ReadAllText(state):"FAILED | no active worker result";
   if(!result.StartsWith("SUCCESS |",StringComparison.Ordinal)||!File.Exists(path))throw new System.Exception("Active Layout merge: "+result+" | "+folder);
   // Reopen in the original worker only after the editor process has exited.
   say("ACTIVE LAYOUT PARENT REOPEN BEGIN | "+path);
   using(var verify=Open(path)){
    say("ACTIVE LAYOUT PARENT ISOLATION BEGIN");
    VerifyNativeLayoutIsolation(verify,say);
    say("ACTIVE LAYOUT PARENT ISOLATION OK");
    var names=Layouts(verify,true);
    if(names.Count!=sheets.Count||sheets.Any(s=>!names.Contains(s.Layout,StringComparer.OrdinalIgnoreCase)))throw new System.Exception("Active Layout output count mismatch.");
   }
   say("ACTIVE LAYOUT WORKER PASS | "+path);
#else
   throw new System.Exception("Use the headless Layout worker for Mode B.");
#endif
  }
  public static void RunActiveLayout(string plan){
   string folder=Path.GetDirectoryName(Path.GetFullPath(plan)),state=Path.Combine(folder,"state.txt"),trace=Path.Combine(folder,"active_merge.log");
   Action<string> say=t=>File.AppendAllText(trace,DateTime.Now.ToString("o")+" "+t+Environment.NewLine);
   // If Revit cancels the parent worker, this owned child must not remain alive.
   System.Threading.Timer parentWatch=null;
   try{
    int parentPid;if(!int.TryParse(Environment.GetEnvironmentVariable("CSE_ACTIVE_PARENT_PID"),out parentPid))throw new System.Exception("Missing active worker parent");
    parentWatch=new System.Threading.Timer(_=>{
     try{using(var parent=System.Diagnostics.Process.GetProcessById(parentPid)){if(parent.HasExited)System.Diagnostics.Process.GetCurrentProcess().Kill();}}
     catch(ArgumentException){System.Diagnostics.Process.GetCurrentProcess().Kill();}
     catch(InvalidOperationException){}
    },null,1000,1000);
    if(string.Equals(Environment.GetEnvironmentVariable("CSE_AB_PREPARE_PLAN"),plan,StringComparison.OrdinalIgnoreCase)){
     File.WriteAllText(state,"PROCESSING");
     if(string.Equals(Environment.GetEnvironmentVariable("CSE_AB_SESSION_PLAN"),plan,StringComparison.OrdinalIgnoreCase))RunNativeABSession(plan,say);
     else RunNativeABSheetPlan(plan,say);
     File.WriteAllText(state,"SUCCESS | AB SHEET PREPARED");
     return;
    }
    var job=Job.Read(plan);
    if(job.Sheets.Count==0||job.Model||!job.Combine)throw new System.Exception("Invalid active Layout plan.");
    File.WriteAllText(state,"PROCESSING");say("ACTIVE DOCUMENT "+Acad.DocumentManager.MdiActiveDocument?.Database.Filename);
    MergeActive(job.Sheets,job.Output,(DwgVersion)Enum.Parse(typeof(DwgVersion),job.Version),say);
    File.WriteAllText(state,"SUCCESS | ACTIVE LAYOUT "+job.Sheets.Count+"/"+job.Sheets.Count);
   }catch(System.Exception ex){say(ex.ToString());File.WriteAllText(state,"FAILED | "+ex);}
   finally{if(parentWatch!=null)parentWatch.Dispose();}
  }
  static void MergeActive(List<SheetItem> sheets,string path,DwgVersion v,Action<string> say=null){if(say==null)say=_=>{};if(sheets==null||sheets.Count==0)throw new System.Exception("No sheets to merge.");if(File.Exists(path))throw new System.Exception("DWG gộp đã tồn tại.");string temp=path+".tmp.dwg";var expectedViewports=new List<ViewportSnapshot>();var expectedNativeDims=new Dictionary<string,NativeABPlacement>(StringComparer.OrdinalIgnoreCase);try{{var target=Acad.DocumentManager.MdiActiveDocument?.Database;if(target==null||!target.Filename.EndsWith("BOOT.dwg",StringComparison.OrdinalIgnoreCase))throw new System.Exception("Layout merge requires its own active bootstrap DWG.");var defaultLayouts=Layouts(target,false);InDb(target,()=>{for(int d=0;d<defaultLayouts.Count;d++){string fresh="CSE_TEMP_"+Guid.NewGuid().ToString("N");LayoutManager.Current.RenameLayout(defaultLayouts[d],fresh);defaultLayouts[d]=fresh;}});var parts=new List<LayerAndLayout>();double nextModelX=0;foreach(var s in sheets){using(var src=Open(s.FinalDwg)){if(src.Insunits!=target.Insunits&&parts.Count>0)throw new System.Exception("Đơn vị DWG không đồng nhất.");if(parts.Count==0){target.Insunits=src.Insunits;InDb(target,()=>{using(var btTr=target.TransactionManager.StartTransaction()){NormalizeNativeABDimStyles(target,btTr,say);btTr.Commit();}});}say("CLONE LAYOUT "+s.Number+" | "+s.Layout);try{parts.Add(CloneSheet(src,target,s.Layout,parts.Count+1,ref nextModelX,say));}catch(System.Exception ex){throw new System.Exception("CLONE LAYOUT "+s.Number+" ["+s.Layout+"] | "+ex.Message,ex);}}}InDb(target,()=>{var lm=LayoutManager.Current;lm.CurrentLayout=sheets[0].Layout;foreach(string n in defaultLayouts)lm.DeleteLayout(n);});   say("AB B MERGE EXPAND BEGIN");var nativeGroups=ExpandNativeLayoutMerge(target,parts,say,expectedNativeDims);var nativeLayers=new HashSet<ObjectId>(nativeGroups.SelectMany(g=>g.Layers.Values));say("AB B SINGLE VIEWPORT PASS BEGIN | sheets="+parts.Count+" | layers="+nativeLayers.Count);
   for(int i=0;i<parts.Count;i++){
    string sheetLayout=sheets[i].Layout;
    InDb(target,()=>LayoutManager.Current.CurrentLayout=sheetLayout);
    using(var tr=target.TransactionManager.StartTransaction()){
     var l=(Layout)tr.GetObject(parts[i].Layout,OpenMode.ForWrite);l.TabOrder=i+1;var b=(BlockTableRecord)tr.GetObject(l.BlockTableRecordId,OpenMode.ForRead);var freeze=new ObjectIdCollection();for(int j=0;j<parts.Count;j++)if(j!=i&&!parts[j].Layer.IsNull)freeze.Add(parts[j].Layer);int cnt=0;int entities=0;foreach(ObjectId id in b){entities++;if(parts[i].Viewports.Contains(id)&&tr.GetObject(id,OpenMode.ForRead) is Viewport vp){cnt++;vp.UpgradeOpen();var snapshot=parts[i].ViewportStates.Single(x=>x.Id==id);
    InDb(target,()=>{
     say("ACTIVE VP APPLY "+l.LayoutName+" | "+vp.Handle+" | current="+LayoutManager.Current.CurrentLayout);snapshot.Apply(vp);
     var allFrozen=new ObjectIdCollection();
     foreach(ObjectId f in snapshot.Frozen)if(!allFrozen.Contains(f))allFrozen.Add(f);
     foreach(ObjectId f in freeze)if(!allFrozen.Contains(f))allFrozen.Add(f);
     allFrozen=NativeABCombinedFreeze(tr,vp,nativeGroups[i],nativeLayers,allFrozen.Cast<ObjectId>());if(allFrozen.Count>0)vp.FreezeLayersInViewport(allFrozen.GetEnumerator());
     vp.Locked=snapshot.Locked;
     snapshot.Assert(vp,true);
     snapshot.ExpectedFrozenHandles=allFrozen.Cast<ObjectId>().Select(f=>f.Handle.ToString()).ToArray();
     snapshot.AssertFrozen(vp);
    });
    say("VP RESTORED "+l.LayoutName+" | "+vp.Handle+" | "+ViewportFlags(vp));}}     if(cnt!=parts[i].Viewports.Count||entities!=parts[i].Entities)throw new System.Exception("Sai số lượng entity/viewport: "+l.LayoutName+" | "+entities+"/"+parts[i].Entities+" | floating="+cnt+"/"+parts[i].Viewports.Count);
     tr.Commit();
    }
   }
   say("AB B SINGLE VIEWPORT PASS COMPLETE");expectedViewports.AddRange(parts.SelectMany(x=>x.ViewportStates));InDb(target,()=>LayoutManager.Current.CurrentLayout="Model");say("AB B SAVE BEGIN | "+temp);target.SaveAs(temp,v);say("AB B SAVE OK | "+temp);}
    using(var verify=Open(temp)){VerifyModelIsolation(verify);VerifyNativeABMergedDimPositions(verify,expectedNativeDims,say);VerifyViewportSnapshots(verify,expectedViewports,say);var found=Layouts(verify,true);if(found.Count!=sheets.Count||sheets.Any(x=>!found.Contains(x.Layout,StringComparer.OrdinalIgnoreCase)))throw new System.Exception("DWG gộp không đủ Layout.");}File.Move(temp,path);}finally{if(File.Exists(temp))File.Delete(temp);}}
  static LayerAndLayout CloneSheet(Database src,Database target,string name,int index,ref double nextModelX,Action<string> say){
   var sourceFlags=ReadStoredViewportFlags(src,say);ObjectId layoutId=ObjectId.Null;
   InDb(target,()=>{layoutId=LayoutManager.Current.CreateLayout(name);});
   if(layoutId.IsNull)throw new System.Exception("LayoutManager did not create "+name);
   using(var st=src.TransactionManager.StartTransaction())using(var dt=target.TransactionManager.StartTransaction()){var sourceNod=(DBDictionary)st.GetObject(src.NamedObjectsDictionaryId,OpenMode.ForRead);if(sourceNod.Contains("ACAD_DATALINK")&&((DBDictionary)st.GetObject(sourceNod.GetAt("ACAD_DATALINK"),OpenMode.ForRead)).Count>0)throw new System.Exception("Live Excel DataLink: use separate DWG mode for fidelity: "+name);var sbt=(BlockTable)st.GetObject(src.BlockTableId,OpenMode.ForRead);foreach(ObjectId bid in sbt){var b=(BlockTableRecord)st.GetObject(bid,OpenMode.ForRead);if(b.IsFromExternalReference||b.IsFromOverlayReference)throw new System.Exception("DWG có Xref: "+name+". Tắt Xref khi xuất để gộp.");foreach(ObjectId eid in b){var obj=st.GetObject(eid,OpenMode.ForRead);if(obj is Ole2Frame||obj is ProxyEntity||obj is UnderlayReference)throw new System.Exception("DWG có OLE/underlay/proxy; không gộp tự động: "+name);}}
   var sd=(DBDictionary)st.GetObject(src.LayoutDictionaryId,OpenMode.ForRead);var sl=(Layout)st.GetObject(sd.GetAt(name),OpenMode.ForRead);var sp=(BlockTableRecord)st.GetObject(sl.BlockTableRecordId,OpenMode.ForRead);var sm=(BlockTableRecord)st.GetObject(sbt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
   var dl=(LayerTable)dt.GetObject(target.LayerTableId,OpenMode.ForWrite);string ln="CSE_SHEET_"+index.ToString("D4");var lr=new LayerTableRecord{Name=ln};ObjectId lid=dl.Add(lr);dt.AddNewlyCreatedDBObject(lr,true);
   var dbt=(BlockTable)dt.GetObject(target.BlockTableId,OpenMode.ForWrite);var container=new BlockTableRecord{Name="CSE_CONTENT_"+index.ToString("D4"),Origin=Point3d.Origin};ObjectId modelBlock=dbt.Add(container);dt.AddNewlyCreatedDBObject(container,true);
   var destModel=(BlockTableRecord)dt.GetObject(dbt[BlockTableRecord.ModelSpace],OpenMode.ForWrite);   Extents3d? modelBounds=EntityBounds(sm,st);
   Vector3d shift=new Vector3d(0.0,0.0,0.0);
   if(modelBounds.HasValue){
    var e=modelBounds.Value;
    shift=new Vector3d(nextModelX-e.MinPoint.X,-e.MinPoint.Y,0);
    nextModelX+=Math.Max(1,e.MaxPoint.X-e.MinPoint.X)+1000;
    var br=new BlockReference(Point3d.Origin+shift,modelBlock){LayerId=lid};
    destModel.AppendEntity(br);dt.AddNewlyCreatedDBObject(br,true);
   }
   say("MODEL OFFSET "+name+" | "+shift);
      var layout=(Layout)dt.GetObject(layoutId,OpenMode.ForWrite);
   layout.CopyFrom(sl);
   layout.TabOrder=index+2;
   ObjectId overallId=ObjectId.Null;
   InDb(target,()=>{overallId=layout.Initialize();});
   ObjectId pid=layout.BlockTableRecordId;
   var targetPaper=(BlockTableRecord)dt.GetObject(pid,OpenMode.ForRead);
   if(overallId.IsNull){
    var primary=layout.GetViewports();
    if(primary.Count>0)overallId=primary[0];
   }
   if(overallId.IsNull||overallId.IsErased||!targetPaper.Cast<ObjectId>().Contains(overallId))
    throw new System.Exception("Missing initialized overall Paper Space viewport: "+name);
   // A profile may create an additional default floating viewport.
   // Remove only these default floating viewport entities, never the overall.
   foreach(ObjectId id in targetPaper.Cast<ObjectId>().ToList()){
    if(id==overallId)continue;
    var obj=dt.GetObject(id,OpenMode.ForRead);
    if(!(obj is Viewport))throw new System.Exception("New layout contains unexpected entity: "+name);
    obj.UpgradeOpen();obj.Erase();
   }
   say("LAYOUT INITIALIZED "+name+" | overall="+overallId.Handle+" | paper="+pid.Handle);
      var modelIds=new ObjectIdCollection();foreach(ObjectId id in sm)modelIds.Add(id);
   var floating=FloatingViewportIds(sl,sp,st,say);
   // Do not use the Number property to identify inactive viewports in side DBs.
   // Keep the original overall viewport in the cloned layout, but never freeze or
   // shift its paper-space camera. Restore the floating camera after clone.
      var paperIds=new ObjectIdCollection();
   
   foreach(ObjectId id in sp){
    if(st.GetObject(id,OpenMode.ForRead) is Viewport)continue;
    paperIds.Add(id);
   }say("CLONE INPUT "+name+" | MODEL="+modelIds.Count+" | PAPER="+paperIds.Count);if(paperIds.Count==0&&floating.Count==0)throw new System.Exception("Layout rỗng: "+name);var map=new IdMapping();if(modelIds.Count>0)src.WblockCloneObjects(modelIds,modelBlock,map,DuplicateRecordCloning.MangleName,paperIds.Count>0);if(paperIds.Count>0)src.WblockCloneObjects(paperIds,pid,map,DuplicateRecordCloning.MangleName,false);
   
   // Copy the named page setup under an independent name if present.
   if(!string.IsNullOrEmpty(sl.PlotSettingsName)){var spd=(DBDictionary)st.GetObject(src.PlotSettingsDictionaryId,OpenMode.ForRead);if(spd.Contains(sl.PlotSettingsName)){var ps=new PlotSettings(false);ps.CopyFrom((PlotSettings)st.GetObject(spd.GetAt(sl.PlotSettingsName),OpenMode.ForRead));ps.PlotSettingsName="CSE_PAGE_"+index.ToString("D4");dt.GetObject(target.PlotSettingsDictionaryId,OpenMode.ForWrite);ps.AddToPlotSettingsDictionary(target);dt.AddNewlyCreatedDBObject(ps,true);layout.PlotSettingsName=ps.PlotSettingsName;}}
   say("VIEWPORTS "+name+" | FLOATING="+floating.Count);var viewIds=new List<ObjectId>();var snapshots=new List<ViewportSnapshot>();var pairs=new Dictionary<ObjectId,ObjectId>();foreach(IdPair pair in map)if(!pair.Value.IsNull)pairs[pair.Key]=pair.Value;foreach(ObjectId oldId in floating){var oldVp=(Viewport)st.GetObject(oldId,OpenMode.ForRead);var destPaper=(BlockTableRecord)dt.GetObject(pid,OpenMode.ForWrite);
   var cloned=new Viewport();
   ObjectId clonedId=destPaper.AppendEntity(cloned);dt.AddNewlyCreatedDBObject(cloned,true);
   // Only ordinary entity properties cross the source/target database boundary.
   // Map symbol records explicitly; do not copy native viewport registration.
   cloned.LayerId=MapViewportSymbol(src,target.LayerTableId,oldVp.LayerId,pairs);
   cloned.LinetypeId=MapViewportSymbol(src,target.LinetypeTableId,oldVp.LinetypeId,pairs);
   cloned.Color=oldVp.Color;cloned.LineWeight=oldVp.LineWeight;cloned.LinetypeScale=oldVp.LinetypeScale;
   cloned.Transparency=oldVp.Transparency;cloned.Visible=oldVp.Visible;
   viewIds.Add(clonedId);
   if(cloned.OwnerId!=pid)throw new System.Exception("New viewport owner mismatch: "+name);
   say("FRESH VIEWPORT "+name+" | "+oldVp.Handle+" -> "+cloned.Handle);
   var snapshot=new ViewportSnapshot(oldVp,shift,clonedId,name,GetStoredViewportEnabled(sourceFlags,oldVp.Handle.ToString()));
   if(snapshot.Clipped){
    if(!pairs.TryGetValue(oldVp.NonRectClipEntityId,out var clipId)||clipId.IsNull)
     throw new System.Exception("Cannot map viewport clipping boundary: "+name+" | "+oldVp.Handle);
    snapshot.ClipId=clipId;
   }
   snapshots.Add(snapshot);
   say("VP EXPECTED "+name+" | "+oldVp.Handle+" -> "+cloned.Handle+" | paper="+snapshot.Center+" | width="+snapshot.Width+" | height="+snapshot.Height+" | viewHeight="+snapshot.ViewHeight+" | target="+snapshot.Target);
   var frozen=new ObjectIdCollection();foreach(ObjectId oldLayer in oldVp.GetFrozenLayers()){frozen.Add(MapViewportSymbol(src,target.LayerTableId,oldLayer,pairs));}foreach(ObjectId layerId in frozen)snapshot.Frozen.Add(layerId);}InDb(target,()=>RepairRasterMap(src,target,st,dt,map,say));var result=new LayerAndLayout{Layer=lid,Layout=layout.ObjectId,Viewports=viewIds,ViewportStates=snapshots,Entities=paperIds.Count+viewIds.Count+1};dt.Commit();return result;}}
  static void MakeDst(string path,string name,List<SheetItem> sheets){if(File.Exists(path))throw new System.Exception("DST đã tồn tại.");IAcSmSheetSetMgr manager=new AcSmSheetSetMgr();var db=manager.CreateDatabase(path,"",false);bool locked=false,commit=false;try{db.LockDb(db);locked=true;var set=db.GetSheetSet();set.SetName(name);set.SetDesc("Generated by CAD Sheet Export Manager V1.3 beta");IAcSmComponent previous=null;foreach(var s in sheets){var reference=new AcSmAcDbLayoutReference();reference.InitNew(db);reference.SetFileName(Path.GetFullPath(s.FinalDwg));reference.SetName(s.Layout);var sheet=set.ImportSheet(reference);set.InsertComponentAfter(sheet,previous);sheet.SetNumber(s.Number);sheet.SetTitle(s.Title);previous=sheet;}commit=true;}finally{try{if(locked)db.UnlockDb(db,commit);}finally{manager.Close(db);}}if(!File.Exists(path)||new FileInfo(path).Length==0)throw new System.Exception("DST không được ghi.");var verified=manager.OpenDatabase(path,false);try{var en=verified.GetEnumerator();int count=0;for(var obj=en.Next();obj!=null;obj=en.Next())if(obj.GetTypeName()=="AcSmSheet")count++;if(count!=sheets.Count)throw new System.Exception("DST không đủ sheet: "+count);}finally{manager.Close(verified);}}
 }
}
