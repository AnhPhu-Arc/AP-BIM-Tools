using System;
using System.IO;
using System.Xml;
using System.Collections.Generic;
using System.Globalization;

namespace CadSheetExport {
 internal static class LastExportSettings {
  const int Limit=65536;
  internal static string DefaultPath {
   get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AP-BIM Tools","CAD Export","last-export.xml"); }
  }
  internal static Dictionary<string,string> Load(string path) {
   var values=new Dictionary<string,string>(StringComparer.Ordinal);
   if(!File.Exists(path))return values;
   using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
    if(stream.Length>Limit)throw new InvalidDataException("Settings file exceeds size limit.");
    var opts=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=Limit};
    using(var reader=XmlReader.Create(stream,opts)){
     var xml=new XmlDocument{XmlResolver=null};xml.Load(reader);
     var root=xml.DocumentElement;
     if(root==null||root.Name!="CadExportSettings"||root.GetAttribute("schema")!="1")throw new InvalidDataException("Unsupported settings schema.");
     foreach(XmlNode n in root.ChildNodes){
      var entry=n as XmlElement;if(entry==null)continue;
      if(entry.Name!="Option")throw new InvalidDataException("Invalid option.");
      string key=entry.GetAttribute("key");
      if(string.IsNullOrEmpty(key)||values.ContainsKey(key))throw new InvalidDataException("Invalid or duplicate option.");
      values.Add(key,entry.GetAttribute("value"));
     }
    }
   }
   return values;
  }
  internal static void Save(string path,IDictionary<string,string> values){
   var full=Path.GetFullPath(path);
   Directory.CreateDirectory(Path.GetDirectoryName(full));
   string temp=full+"."+Guid.NewGuid().ToString("N")+".tmp";
   try{
    using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
     using(var writer=XmlWriter.Create(file,new XmlWriterSettings{Encoding=new System.Text.UTF8Encoding(false),Indent=true,CloseOutput=false})){
      writer.WriteStartDocument();writer.WriteStartElement("CadExportSettings");writer.WriteAttributeString("schema","1");
      foreach(var p in values){
       writer.WriteStartElement("Option");writer.WriteAttributeString("key",p.Key);writer.WriteAttributeString("value",p.Value??"");writer.WriteEndElement();
      }
      writer.WriteEndElement();writer.WriteEndDocument();
     }
     if(file.Length>Limit)throw new InvalidDataException("Settings file exceeds size limit.");
     file.Flush(true);
    }
    if(File.Exists(full))File.Replace(temp,full,null);else File.Move(temp,full);
   }finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
  }
  internal static string Get(IDictionary<string,string> values,string key,string fallback){
   string v;return values.TryGetValue(key,out v)?v:fallback;
  }
  internal static int Index(string saved,IList<string> items){
   if(string.IsNullOrEmpty(saved))return -1;
   for(int i=0;i<items.Count;i++)if(string.Equals(items[i],saved,StringComparison.Ordinal))return i;
   return -1;
  }
  internal static decimal Number(IDictionary<string,string> values,string key,decimal fallback,decimal min,decimal max){
   decimal n;return decimal.TryParse(Get(values,key,""),NumberStyles.Number,CultureInfo.InvariantCulture,out n)&&n>=min&&n<=max?n:fallback;
  }
  internal static bool Flag(IDictionary<string,string> values,string key,bool fallback){
   bool b;return bool.TryParse(Get(values,key,""),out b)?b:fallback;
  }
  internal static bool SameProject(string saved,string current){
   return !string.IsNullOrWhiteSpace(saved)&&!string.IsNullOrWhiteSpace(current)&&string.Equals(saved,current,StringComparison.OrdinalIgnoreCase);
  }
 }
}
