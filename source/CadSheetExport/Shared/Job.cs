using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using System.Text;
namespace CadSheetExport {
 public class Job {
  public bool DirectOutput {get;set;} public bool Silent {get;set;} public string Project {get;set;} = ""; public string Version {get;set;} = "R2018";
  public string CombinedName {get;set;} = "Combined"; public string SetName {get;set;} = "Sheet Set";
  public bool Model {get;set;} public int Columns {get;set;} = 5; public double Gap {get;set;} = 50; public string Output {get;set;} = ""; public bool Combine {get;set;} public bool CreateDst {get;set;} = true; public bool ExternalRefs {get;set;}
  public List<string> ApprovedOverwrite {get;set;} = new List<string>(); public List<SheetItem> Sheets {get;set;} = new List<SheetItem>();
  public static Job Read(string path) { using(var s=File.OpenRead(path)) return (Job)new XmlSerializer(typeof(Job)).Deserialize(s); }
  public void Write(string path) { string temp=path+".tmp."+Guid.NewGuid().ToString("N"); try { using(var s=File.Create(temp)) new XmlSerializer(typeof(Job)).Serialize(s,this); if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path); } finally {if(File.Exists(temp))File.Delete(temp);} }
 }
 public class SheetItem {
  public string Number {get;set;}=""; public string Title {get;set;}=""; public string Source {get;set;}="";
  public string FileName {get;set;}=""; public string Layout {get;set;}=""; public string FinalDwg {get;set;}=""; public string Status {get;set;}="";
  public string Detail {get;set;}="";
 }
 public static class Names {
  public static string RequestedStem(string text,string extension) {
   string n=(text??"").Trim();
   if(n.EndsWith(extension,StringComparison.OrdinalIgnoreCase))n=n.Substring(0,n.Length-extension.Length);
   if(string.IsNullOrWhiteSpace(n)||!string.Equals(n,FileStem(n),StringComparison.Ordinal))throw new System.Exception("Tên file không hợp lệ: "+text);
   return n;
  }
  public static string FileStem(string s) { var b=new StringBuilder(); foreach(char c in (s??"")) b.Append(Path.GetInvalidFileNameChars().Contains(c)||char.IsControl(c)?'_':c); string n=b.ToString().Trim().TrimEnd('.',' '); if(n.Length==0) n="Sheet"; if(System.Text.RegularExpressions.Regex.IsMatch(n.Split('.')[0],@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)) n="_"+n; return n.Length>120?n.Substring(0,120).TrimEnd('.',' '):n; }
  public static string Layout(string s) { var b=new StringBuilder(); foreach(char c in s) b.Append("<>/\\\":;?*|=,`".Contains(c.ToString())||char.IsControl(c)?'_':c); var n=b.ToString().Trim(); if(n.Length==0||n.Equals("Model",StringComparison.OrdinalIgnoreCase)) n="S_"+n; return n.Length>100?n.Substring(0,100):n; }
  public static string Unique(string name, HashSet<string> used) { string n=name; for(int i=2;!used.Add(n);i++) n=name+"_"+i; return n; }
  public static void Csv(string path,IEnumerable<SheetItem> sheets) { string Q(string x)=>"\""+(x??"").Replace("\"","\"\"")+"\""; File.WriteAllLines(path,new[]{"Sheet Number,Sheet Title,Source DWG,Final DWG,Layout,Status,Detail"}.Concat(sheets.Select(s=>string.Join(",",new[]{s.Number,s.Title,s.Source,s.FinalDwg,s.Layout,s.Status,s.Detail}.Select(Q)))),new UTF8Encoding(true)); }
 }
}
