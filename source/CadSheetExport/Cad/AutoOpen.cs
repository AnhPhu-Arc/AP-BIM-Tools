using System;
using System.IO;
using System.Collections.Generic;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.ApplicationServices;
using CadSso;
using Acad=Autodesk.AutoCAD.ApplicationServices.Application;
[assembly: ExtensionApplication(typeof(CadSheetExport.AutoOpen))]
[assembly: CommandClass(typeof(CadSheetExport.AutoOpen))]
namespace CadSheetExport {
 public class AutoOpen:IExtensionApplication {
  static readonly HashSet<Document> attempted=new HashSet<Document>();
  public void Initialize(){Acad.Idle+=OnIdle;Acad.DocumentManager.DocumentToBeDestroyed+=OnDestroy;}
  public void Terminate(){Acad.Idle-=OnIdle;Acad.DocumentManager.DocumentToBeDestroyed-=OnDestroy;attempted.Clear();}
  static void OnDestroy(object sender,DocumentCollectionEventArgs e){attempted.Remove(e.Document);}
  static void OnIdle(object sender,EventArgs args){if(Environment.GetEnvironmentVariable("CSE_OWN_WORKER")=="1")return;var d=Acad.DocumentManager.MdiActiveDocument;if(d==null||attempted.Contains(d))return;try{if(!d.Editor.IsQuiescent)return;attempted.Add(d);if(Resolve(d)!=null)d.SendStringToExecute("CSEOPENSET\n",true,false,false);}catch(System.Exception ex){d.Editor.WriteMessage("\nCSE auto-open: "+ex.Message);}}
  static string Resolve(Document d){string name=Processor.ReadAssociation(d.Database);if(string.IsNullOrWhiteSpace(name)||name!=Path.GetFileName(name)||!name.EndsWith(".dst",StringComparison.OrdinalIgnoreCase)||!Path.IsPathRooted(d.Name))return null;string file=Path.Combine(Path.GetDirectoryName(d.Name),name);return File.Exists(file)?file:null;}
  [CommandMethod("CSEOPENSET")]
  public void OpenSet(){var d=Acad.DocumentManager.MdiActiveDocument;if(d==null)return;try{string file=Resolve(d);if(file==null){d.Editor.WriteMessage("\nCSE: no sibling DST association.");return;}Acad.SetSystemVariable("SSMAUTOOPEN",1);Acad.SetSystemVariable("SSLOCATE",1);int old=Convert.ToInt32(Acad.GetSystemVariable("FILEDIA"));try{Acad.SetSystemVariable("FILEDIA",0);d.Editor.Command("_.-OPENSHEETSET",file);}finally{Acad.SetSystemVariable("FILEDIA",old);}d.Editor.Command("_.SHEETSET");try{IAcSmSheetSetMgr mgr=new AcSmSheetSetMgr();var db=mgr.FindOpenDatabase(file);if(db!=null)db.GetSheetSet().UpdateInMemoryDwgHints();}catch(System.Exception ex){d.Editor.WriteMessage("\nCSE native hint: "+ex.Message);}d.Editor.WriteMessage("\nCSE Sheet Set: "+file);}catch(System.Exception ex){d.Editor.WriteMessage("\nCSEOPENSET failed: "+ex.Message);}}
 }
}
