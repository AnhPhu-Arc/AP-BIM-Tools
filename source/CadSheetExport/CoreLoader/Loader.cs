using System;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.Runtime;
[assembly: CommandClass(typeof(CadSheetExport.HeadlessLoader))]
[assembly: ExtensionApplication(typeof(CadSheetExport.HeadlessLoader))]
namespace CadSheetExport {
  public class HeadlessLoader : IExtensionApplication {
  public void Initialize(){
   try{
    string path=Environment.GetEnvironmentVariable("CSE_JOB");
    if(string.IsNullOrWhiteSpace(path))return;
    string work=Path.GetDirectoryName(Path.GetFullPath(path));
    if(!Directory.Exists(work))return;
    File.AppendAllText(Path.Combine(work,"headless_loader.log"),DateTime.Now.ToString("o")+" | INIT | "+typeof(HeadlessLoader).Assembly.Location+" | CLR="+Environment.Version+Environment.NewLine);
   }catch(System.Exception ex){System.Console.WriteLine("CSE loader initialization log: "+ex.Message);}
  }
  public void Terminate(){}
  [CommandMethod("CSEHEADLESS")]
  public void Execute(){
   string path=Environment.GetEnvironmentVariable("CSE_JOB");
   if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
   string work=Path.GetDirectoryName(Path.GetFullPath(path)),state=Path.Combine(work,"state.txt"),log=Path.Combine(work,"headless_loader.log");
   string dir=Path.GetDirectoryName(typeof(HeadlessLoader).Assembly.Location);
   Action<string> say=s=>File.AppendAllText(log,DateTime.Now.ToString("o")+" | "+s+Environment.NewLine);
   ResolveEventHandler resolver=(sender,e)=>{
    var name=new AssemblyName(e.Name).Name;
    if(name!="CadSso"&&name!="AxDbInterop"&&name!="AcadActiveXInterop")return null;
    string file=Path.Combine(dir,name+".dll");say("RESOLVE "+e.Name+" | "+file);return File.Exists(file)?Assembly.LoadFrom(file):null;
   };
   try{
    File.WriteAllText(state,"LOADER_READY");say("Loader entered | CLR="+Environment.Version+" | "+dir);
    AppDomain.CurrentDomain.AssemblyResolve+=resolver;
    var engine=Assembly.LoadFrom(Path.Combine(dir,"CadSheetExport.HeadlessEngine.dll"));
    foreach(var r in engine.GetReferencedAssemblies())say("ENGINE REFERENCE "+r.FullName);
    var type=engine.GetType("CadSheetExport.Processor",true);
    string method=string.Equals(Environment.GetEnvironmentVariable("CSE_ACTIVE_LAYOUT_PLAN"),path,StringComparison.OrdinalIgnoreCase)?"RunActiveLayout":"RunHeadless";type.GetMethod(method,BindingFlags.Public|BindingFlags.Static).Invoke(null,new object[]{path});
   }catch(System.Exception ex){say(ex.ToString());File.WriteAllText(state,"FAILED | Headless loader: "+ex);}
   finally{AppDomain.CurrentDomain.AssemblyResolve-=resolver;}
  }
 }
}