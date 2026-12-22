using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
namespace CadSheetExport {
 public partial class Processor {
  // A private DWG marker is portable with the sibling DST. Do not forge undocumented native SSM records.
  internal const string AssociationKey="CSE_SHEETSET_V1";
  internal static string ReadAssociation(Database db){using(var tr=db.TransactionManager.StartTransaction()){var nod=(DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);if(!nod.Contains(AssociationKey))return null;var rec=tr.GetObject(nod.GetAt(AssociationKey),OpenMode.ForRead) as Xrecord;if(rec==null)return null;using(var rb=rec.Data){return rb==null?null:rb.AsArray().Where(t=>t.TypeCode==1).Select(t=>t.Value as string).FirstOrDefault();}}}
  static void StampAssociation(SheetItem s,string dst,DwgVersion v){string dwg=s.FinalDwg;string name=Path.GetFileName(dst);if(!File.Exists(dst)||!string.Equals(Path.GetDirectoryName(dwg),Path.GetDirectoryName(dst),StringComparison.OrdinalIgnoreCase))throw new System.Exception("DST must be beside DWG");string temp=Path.Combine(Path.GetDirectoryName(dwg),"_CSE_ASSOC_"+Guid.NewGuid().ToString("N")+".dwg");try{using(var db=Open(dwg)){using(var tr=db.TransactionManager.StartTransaction()){var nod=(DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForWrite);Xrecord rec;if(nod.Contains(AssociationKey))rec=(Xrecord)tr.GetObject(nod.GetAt(AssociationKey),OpenMode.ForWrite);else{rec=new Xrecord();nod.SetAt(AssociationKey,rec);tr.AddNewlyCreatedDBObject(rec,true);}using(var rb=new ResultBuffer(new TypedValue(1,name)))rec.Data=rb;tr.Commit();}db.SaveAs(temp,v);}using(var db=Open(temp)){if(!string.Equals(ReadAssociation(db),name,StringComparison.OrdinalIgnoreCase))throw new System.Exception("Cannot verify DWG association");}File.Replace(temp,dwg,null);}finally{if(File.Exists(temp))File.Delete(temp);}}
 }
}
