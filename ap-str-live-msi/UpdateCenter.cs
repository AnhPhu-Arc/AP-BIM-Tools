using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;
namespace APSTR.LiveMsi {
 public class Row { public string Path {get;set;} public string SHA256 {get;set;} }
 public class Payload { public string Version {get;set;} public Row[] Files {get;set;} }
 public class SavedFile { public string Path {get;set;} public bool Exists {get;set;} public string Bytes {get;set;} }
 public class Selection { public string Active {get;set;} public string Previous {get;set;} public SavedFile[] PreviousFiles {get;set;} }
 public class Journal { public SavedFile[] Before {get;set;} public bool StateExisted {get;set;} public string StateBytes {get;set;} }
 internal static class Program {
 static readonly string Root=Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"AP-STR","LiveMsiState");
 static readonly string Bundle=Path.Combine(Environment.GetEnvironmentVariable("APPDATA"),"Autodesk","ApplicationPlugins","AP_STR_XClipCleaner.bundle");
 static readonly string Addins=Path.Combine(Environment.GetEnvironmentVariable("APPDATA"),"Autodesk","Revit","Addins");
 static readonly string Source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"payload");
 static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=16*1024*1024};
 static readonly StringComparer Cmp=StringComparer.OrdinalIgnoreCase;
 static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
 static void Version(string v){Need(v!=null&&System.Text.RegularExpressions.Regex.IsMatch(v,@"^\d{1,3}\.\d{1,3}\.\d{1,3}$"),"Invalid version");}
 static void Host(string h){Need(h=="AutoCAD"||h=="Revit","Host must be AutoCAD or Revit");}
 static string Hash(string file){using(var sha=SHA256.Create())using(var fs=File.OpenRead(file))return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-","");}
 static T Read<T>(string p){return Json.Deserialize<T>(File.ReadAllText(p));}
 static void Atomic(string p,byte[] b){
  Directory.CreateDirectory(Path.GetDirectoryName(p));string tmp=p+"."+Guid.NewGuid().ToString("N")+".tmp";string bak=tmp+".bak";
  try{File.WriteAllBytes(tmp,b);if(File.Exists(p)){File.Replace(tmp,p,bak);File.Delete(bak);}else File.Move(tmp,p);}
  finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 static void Save(string p,object o){Atomic(p,new UTF8Encoding(false).GetBytes(Json.Serialize(o)));}
 static string Base(string v){Version(v);return Path.Combine(Root,"Versions",v);}
 static string State(string h){Host(h);return Path.Combine(Root,h+".state.json");}
 static string Pending(string h){Host(h);return Path.Combine(Root,h+".pending.json");}
 static bool Running(string h){
  Host(h);string[] names=h=="AutoCAD"?new[]{"acad","acadlt","accoreconsole"}:new[]{"Revit"};
  foreach(string n in names){var processes=Process.GetProcessesByName(n);try{if(processes.Length>0)return true;}finally{foreach(var p in processes)p.Dispose();}}
  return false;
 }
 static void Idle(string h){Need(!Running(h),h+" is running. Close only this host before activation or rollback. No process was stopped.");}
 static string Deferred(string h){Host(h);return Path.Combine(Root,h+".deferred.json");}
 static void ClearDeferred(string h){if(File.Exists(Deferred(h)))File.Delete(Deferred(h));}
 static void Install(){
  Stage();
  var m=Read<Payload>(Path.Combine(Source,"payload.json"));
  foreach(string h in new[]{"AutoCAD","Revit"}){
   if(File.Exists(Pending(h))||Running(h)){
    Save(Deferred(h),new{Version=m.Version});
    Console.WriteLine(h+" activation deferred; existing registration untouched.");
    continue;
   }
   try{Activate(h,m.Version);}
   catch(InvalidOperationException){if(!Running(h))throw;Save(Deferred(h),new{Version=m.Version});}
  }
 }
 static void ApplyDeferred(){
  foreach(string h in new[]{"AutoCAD","Revit"}){
   if(!File.Exists(Deferred(h)))continue;
   if(Running(h)||File.Exists(Pending(h))){Console.WriteLine(h+" remains pending; close host or recover interrupted switch.");continue;}
   var d=Read<Payload>(Deferred(h));Activate(h,d.Version);
  }
 }
 static string[] Expected(){
  var e=new List<string>{"CAD/PackageContents.xml"};
  for(int y=2021;y<=2027;y++)e.Add("CAD/"+y+"/AP.Str.XClip.dll");
  for(int y=2023;y<=2027;y++){e.Add("RVT/"+y+"/AP.Str.SmartImport.dll");e.Add("RVT/"+y+"/AP_STR_SmartImport.addin");}
  return e.ToArray();
 }
 static void Verify(string dir,Payload m){
  Version(m.Version);Need(m.Files!=null&&m.Files.Length==18&&new HashSet<string>(m.Files.Select(f=>f.Path),Cmp).SetEquals(Expected()),"Unexpected payload inventory");
  foreach(var f in m.Files){
   string p=Path.Combine(dir,f.Path);Need(f.SHA256!=null&&Cmp.Equals(Hash(p),f.SHA256),"Checksum mismatch: "+f.Path);
   if(p.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)){var v=FileVersionInfo.GetVersionInfo(p).FileVersion;Need(v==m.Version||v==m.Version+".0","Version mismatch: "+f.Path);}
  }
 }
 static string Target(string v,string rel){
  Version(v);var a=rel.Split('/');
  Need(a.Length==3&&Expected().Contains(rel)&&rel.EndsWith(".dll",StringComparison.Ordinal),"Invalid DLL path");
  return a[0]=="CAD"?Path.Combine(Bundle,"Contents","LiveMsiVersions",v,a[1],a[2]):Path.Combine(Addins,a[1],"APSTRLiveMsiVersions",v,a[2]);
 }
 static void Immutable(string src,string dst,string hash){
  if(File.Exists(dst)){Need(Cmp.Equals(Hash(dst),hash),"Version collision: "+dst);return;}
  Directory.CreateDirectory(Path.GetDirectoryName(dst));string temp=dst+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.Copy(src,temp);Need(Cmp.Equals(Hash(temp),hash),"Copy checksum failure");File.Move(temp,dst);}
  finally{if(File.Exists(temp))File.Delete(temp);}
 }
 static void Stage(){
  var m=Read<Payload>(Path.Combine(Source,"payload.json"));Verify(Source,m);string dir=Base(m.Version);
  foreach(var f in m.Files)Immutable(Path.Combine(Source,f.Path),Path.Combine(dir,f.Path),f.SHA256);
  string manifest=Path.Combine(Source,"payload.json");Immutable(manifest,Path.Combine(dir,"payload.json"),Hash(manifest));
  Verify(dir,m);
  foreach(var f in m.Files.Where(f=>f.Path.EndsWith(".dll",StringComparison.Ordinal)))Immutable(Path.Combine(dir,f.Path),Target(m.Version,f.Path),f.SHA256);
  Save(Path.Combine(dir,"ready.json"),new{Version=m.Version});
  Console.WriteLine("STAGED "+m.Version+"; previous DLLs and loader manifests untouched.");
 }
 static string[] Paths(string h){
  Host(h);return h=="AutoCAD"?new[]{Path.Combine(Bundle,"PackageContents.xml")}:Enumerable.Range(2023,5).Select(y=>Path.Combine(Addins,y.ToString(),"AP_STR_SmartImport.addin")).ToArray();
 }
 static XmlDocument ReadXml(string p){var x=new XmlDocument();x.XmlResolver=null;using(var r=XmlReader.Create(p,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null}))x.Load(r);return x;}
 static byte[] XmlBytes(XmlDocument x){using(var ms=new MemoryStream()){using(var w=XmlWriter.Create(ms,new XmlWriterSettings{Encoding=new UTF8Encoding(false),Indent=true}))x.Save(w);return ms.ToArray();}}
 static SavedFile[] Manifests(string h,string v){
  string dir=Base(v);Need(File.Exists(Path.Combine(dir,"ready.json")),"Stage version first");
  var m=Read<Payload>(Path.Combine(dir,"payload.json"));Need(m.Version==v,"Staged version mismatch");Verify(dir,m);
  foreach(var f in m.Files.Where(f=>f.Path.EndsWith(".dll",StringComparison.Ordinal)))Need(Cmp.Equals(Hash(Target(v,f.Path)),f.SHA256),"Installed DLL checksum mismatch");
  var result=new List<SavedFile>();
  if(h=="AutoCAD"){
   var x=ReadXml(Path.Combine(dir,"CAD/PackageContents.xml"));var nodes=x.SelectNodes("/ApplicationPackage/Components/ComponentEntry");Need(nodes.Count==7,"Unexpected CAD components");
   var years=new HashSet<string>();
   foreach(XmlElement n in nodes){string p=n.GetAttribute("ModuleName");var match=System.Text.RegularExpressions.Regex.Match(p,@"^\./Contents/(202[1-7])/AP\.Str\.XClip\.dll$");Need(match.Success&&years.Add(match.Groups[1].Value),"Unexpected CAD manifest");n.SetAttribute("ModuleName","./Contents/LiveMsiVersions/"+v+"/"+match.Groups[1].Value+"/AP.Str.XClip.dll");}
   result.Add(new SavedFile{Path=Paths(h)[0],Exists=true,Bytes=Convert.ToBase64String(XmlBytes(x))});
  }else for(int y=2023;y<=2027;y++){
   var x=ReadXml(Path.Combine(dir,"RVT/"+y+"/AP_STR_SmartImport.addin"));var n=x.SelectSingleNode("/RevitAddIns/AddIn/Assembly");
   Need(n!=null&&n.InnerText=="AP.Str.SmartImport.dll","Unexpected Revit manifest");
   n.InnerText=Target(v,"RVT/"+y+"/AP.Str.SmartImport.dll");
   result.Add(new SavedFile{Path=Path.Combine(Addins,y.ToString(),"AP_STR_SmartImport.addin"),Exists=true,Bytes=Convert.ToBase64String(XmlBytes(x))});
  }
  return result.ToArray();
 }
 static SavedFile[] Snapshot(string h){return Paths(h).Select(p=>new SavedFile{Path=p,Exists=File.Exists(p),Bytes=File.Exists(p)?Convert.ToBase64String(File.ReadAllBytes(p)):""}).ToArray();}
 static void Restore(string h,SavedFile[] files){
  Need(files!=null&&files.Length==Paths(h).Length&&new HashSet<string>(files.Select(f=>f.Path),Cmp).SetEquals(Paths(h)),"Unexpected journal paths");
  foreach(var f in files){if(f.Exists)Atomic(f.Path,Convert.FromBase64String(f.Bytes));else if(File.Exists(f.Path))File.Delete(f.Path);}
 }
 static void Recover(string h){
  Idle(h);string p=Pending(h);if(!File.Exists(p)){Console.WriteLine("No interrupted operation.");return;}
  var j=Read<Journal>(p);Restore(h,j.Before);if(j.StateExisted)Atomic(State(h),Convert.FromBase64String(j.StateBytes));else if(File.Exists(State(h)))File.Delete(State(h));File.Delete(p);
 }
 static void Switch(string h,SavedFile[] files,string label){
  Idle(h);string p=Pending(h),s=State(h);Need(!File.Exists(p),"Interrupted activation: select Recover first");
  var before=Snapshot(h);bool exists=File.Exists(s);
  var prior=exists?Read<Selection>(s).Active:"Legacy / untracked";
  Save(p,new Journal{Before=before,StateExisted=exists,StateBytes=exists?Convert.ToBase64String(File.ReadAllBytes(s)):""});
  try{
   Idle(h);Restore(h,files);
   foreach(var f in files)Need(File.Exists(f.Path)==f.Exists&&(!f.Exists||Convert.ToBase64String(File.ReadAllBytes(f.Path))==f.Bytes),"Manifest switch verification failed");
   Save(s,new Selection{Active=label,Previous=prior,PreviousFiles=before});File.Delete(p);
   Console.WriteLine(h+" selected "+label+". Effective on next launch.");
  }catch{try{Recover(h);}catch(Exception e){Console.WriteLine("Recovery pending: "+e.Message);}throw;}
 }
 static void Activate(string h,string v){
  Idle(h);Need(!File.Exists(Pending(h)),"Recover interrupted switch first.");
  var files=Manifests(h,v);
  bool same=files.All(f=>File.Exists(f.Path)&&Convert.ToBase64String(File.ReadAllBytes(f.Path))==f.Bytes);
  if(!same)Switch(h,files,v);else Console.WriteLine(h+" already registered "+v+"; rollback history preserved.");
  ClearDeferred(h);
 }
 static void Rollback(string h){Idle(h);var s=Read<Selection>(State(h));Switch(h,s.PreviousFiles,s.Previous);ClearDeferred(h);}
 static void Status(){
  foreach(string h in new[]{"AutoCAD","Revit"})Console.WriteLine(h+" selected: "+(File.Exists(State(h))?Read<Selection>(State(h)).Active:"Legacy / untracked")+"; recovery pending: "+File.Exists(Pending(h)));
  string dir=Path.Combine(Root,"Versions");if(Directory.Exists(dir))foreach(string v in Directory.GetDirectories(dir))if(File.Exists(Path.Combine(v,"ready.json")))Console.WriteLine("Staged: "+Path.GetFileName(v));
  foreach(string h in new[]{"AutoCAD","Revit"})if(File.Exists(Deferred(h)))Console.WriteLine(h+" activation pending: "+Read<Payload>(Deferred(h)).Version);
  Console.WriteLine("Selected version is not necessarily loaded in an already open host.");
 }
 static void Menu(){
  while(true){Status();Console.WriteLine("1 Stage installed update | 2 Activate | 3 Rollback | 4 Recover | 5 Apply pending activations | Q Quit");var choice=Console.ReadLine();if(choice==null||choice.Equals("Q",StringComparison.OrdinalIgnoreCase))return;
   try{if(choice=="1")Stage();else if(choice=="5")ApplyDeferred();else if(choice=="2"||choice=="3"||choice=="4"){
    Console.Write("AutoCAD or Revit: ");string h=Console.ReadLine();Host(h);
    if(choice=="2"){Console.Write("Staged version: ");Activate(h,Console.ReadLine());}else if(choice=="3")Rollback(h);else Recover(h);
   }}catch(Exception e){Console.WriteLine("ERROR: "+e.Message);}
  }
 }
 static int Main(string[] args){
  try{Directory.CreateDirectory(Root);using(var l=File.Open(Path.Combine(Root,"update.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
   if(args.Length==0)Menu();else if(args[0]=="--install")Install();else if(args[0]=="--apply-pending")ApplyDeferred();else if(args[0]=="--stage")Stage();else if(args[0]=="--status")Status();else if(args[0]=="--activate"&&args.Length==3)Activate(args[1],args[2]);else if(args[0]=="--rollback"&&args.Length==2)Rollback(args[1]);else if(args[0]=="--recover"&&args.Length==2)Recover(args[1]);else throw new ArgumentException("Invalid arguments");
  }return 0;}catch(Exception e){Console.Error.WriteLine(e.ToString());if(args.Length==0){Console.WriteLine("Press Enter to exit.");Console.ReadLine();}return 1;}
 }
 }
}
