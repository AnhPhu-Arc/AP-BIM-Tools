using System;
using System.IO;
using System.Collections.Generic;
using CadSheetExport;

internal static class Program {
 static int checks;
 static void Check(bool condition,string message){if(!condition)throw new Exception(message);checks++;}
 static void Main(){
  var dir=Path.Combine(Path.GetTempPath(),"ap-cad-settings-"+Guid.NewGuid().ToString("N"));
  var file=Path.Combine(dir,"last-export.xml");
  try{
   Check(LastExportSettings.Load(file).Count==0,"first run");
   var p=new Dictionary<string,string>{
    {"folder",@"D:\Hồ sơ & bản vẽ\Đợt 01"},{"rule","<Sheet Number>-<Sheet Name>"},{"mode","C - Một DWG / Model (chạy nền)"},{"columns","7"},{"gap","25.5"},{"xref","False"},{"dst","True"},{"project",@"D:\A.rvt"}
   };
   LastExportSettings.Save(file,p);
   var q=LastExportSettings.Load(file);
   Check(q.Count==p.Count,"count");
   foreach(var item in p)Check(q[item.Key]==item.Value,"roundtrip "+item.Key);
   Check(LastExportSettings.Number(q,"columns",5,1,30)==7,"columns");
   Check(LastExportSettings.Number(q,"gap",50,0,100000)==25.5m,"decimal invariant");
   Check(LastExportSettings.Flag(q,"dst",false),"bool");
   Check(LastExportSettings.Index("R2013",new[]{"R2018","R2013"})==1,"exact selection");
   Check(LastExportSettings.Index("missing",new[]{"R2018"})==-1,"missing option");
   Check(LastExportSettings.SameProject(q["project"],@"d:\a.rvt"),"same project");
   Check(!LastExportSettings.SameProject(q["project"],@"D:\B.rvt"),"different project");
   Check(!LastExportSettings.SameProject("",""),"unsaved project");
   q["columns"]="999";Check(LastExportSettings.Number(q,"columns",5,1,30)==5,"out of range");
   q["folder"]=@"D:\Đợt 02";LastExportSettings.Save(file,q);Check(LastExportSettings.Load(file)["folder"]==q["folder"],"atomic replacement");
   q["oversize"]=new string('a',70000);bool oversized=false;
   try{LastExportSettings.Save(file,q);}catch(InvalidDataException){oversized=true;}
   Check(oversized&&LastExportSettings.Load(file)["folder"]==q["folder"],"failed save preserves previous");
   File.WriteAllText(file,"<!DOCTYPE x [<!ENTITY a 'bad'>]><CadExportSettings schema='1'>&a;</CadExportSettings>");
   bool rejected=false;try{LastExportSettings.Load(file);}catch(System.Xml.XmlException){rejected=true;}
   Check(rejected,"reject DTD");
   File.WriteAllText(file,"<CadExportSettings schema='2'/>");rejected=false;
   try{LastExportSettings.Load(file);}catch(InvalidDataException){rejected=true;}
   Check(rejected,"unsupported schema");
   Check(Directory.GetFiles(dir,"*.tmp").Length==0,"temporary cleanup");
   Console.WriteLine("PASS: "+checks+" CAD settings assertions.");
  }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
 }
}
