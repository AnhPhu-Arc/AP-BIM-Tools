using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
namespace CadSheetExport {
 public partial class Processor {
  sealed class LinkPack {
   readonly string root;readonly DwgVersion version;readonly Action<string> say;readonly string existingLinks;
   readonly Dictionary<string,string> hashMap=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   readonly HashSet<string> usedDestPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   public static string ComputeSha256(string filePath){using(var sha=System.Security.Cryptography.SHA256.Create())using(var fs=new FileStream(filePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,81920)){return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-","");}}
   public LinkPack(string root,DwgVersion version,Action<string> say,string existingLinks=null){this.root=root;this.version=version;this.say=say;this.existingLinks=existingLinks;}
   static string Relative(string from,string to){var a=new Uri(Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar);return Uri.UnescapeDataString(a.MakeRelativeUri(new Uri(Path.GetFullPath(to))).ToString()).Replace('/','\\');}
   static string Resolve(string owner,string reference){if(string.IsNullOrWhiteSpace(reference))throw new System.Exception("Empty external reference in "+owner);string p=Path.IsPathRooted(reference)?reference:Path.Combine(Path.GetDirectoryName(owner),reference);p=Path.GetFullPath(p);if(File.Exists(p))return p;string alt=Path.Combine(Path.GetDirectoryName(owner),Path.GetFileName(reference));if(File.Exists(alt))return Path.GetFullPath(alt);throw new System.Exception("Unresolved reference: "+reference+" | "+owner);}
   // Reopen published DWG and validate resolved resource paths, including nested xrefs.
   public static void Check(string path){Check(path,Path.GetDirectoryName(Path.GetFullPath(path)),new HashSet<string>(StringComparer.OrdinalIgnoreCase));}
   static string CheckRef(string owner,string reference,string deliverable){if(string.IsNullOrWhiteSpace(reference))throw new System.Exception("Empty published reference: "+owner);string p=Path.GetFullPath(Path.IsPathRooted(reference)?reference:Path.Combine(Path.GetDirectoryName(owner),reference));string prefix=Path.GetFullPath(Path.Combine(deliverable,"Links"))+Path.DirectorySeparatorChar;if(!File.Exists(p)||!p.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new System.Exception("Published reference is missing or outside Links: "+reference+" | "+owner);return p;}
   static void Check(string path,string deliverable,HashSet<string> seen){path=Path.GetFullPath(path);if(!seen.Add(path))return;using(var db=Open(path))using(var tr=db.TransactionManager.StartTransaction()){var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);var images=new HashSet<ObjectId>();var underlays=new HashSet<ObjectId>();foreach(ObjectId id in bt){var b=(BlockTableRecord)tr.GetObject(id,OpenMode.ForRead);if(b.IsDependent)continue;if(b.IsFromExternalReference||b.IsFromOverlayReference){Check(CheckRef(path,b.PathName,deliverable),deliverable,seen);continue;}foreach(ObjectId eid in b){var ent=tr.GetObject(eid,OpenMode.ForRead);if(ent is RasterImage im)images.Add(im.ImageDefId);if(ent is UnderlayReference u)underlays.Add(u.DefinitionId);}}foreach(var id in images){
     if(id.IsNull)throw new System.Exception("Raster definition missing: "+path);
     var def=(RasterImageDef)tr.GetObject(id,OpenMode.ForWrite);
     string absolute=CheckRef(path,def.SourceFileName,deliverable);
     InDb(db,()=>{def.ActiveFileName=absolute;if(!def.IsLoaded)def.Load();});
     if(!def.IsLoaded)throw new System.Exception("Raster could not be loaded from packed Links: "+absolute);
    }foreach(var id in underlays)CheckRef(path,((UnderlayDefinition)tr.GetObject(id,OpenMode.ForRead)).SourceFileName,deliverable);var nod=(DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);if(nod.Contains("ACAD_DATALINK")){var dict=(DBDictionary)tr.GetObject(nod.GetAt("ACAD_DATALINK"),OpenMode.ForRead);foreach(DBDictionaryEntry e in dict){var obj=tr.GetObject(e.Value,OpenMode.ForRead);var p=obj.GetType().GetProperty("ConnectionString");var m=Regex.Match((string)p?.GetValue(obj)??"",@"^(?<path>.+?\.(?:xlsx|xlsm|xls|xlsb|csv))(?<suffix>.*)$",RegexOptions.IgnoreCase);if(!m.Success)throw new System.Exception("Unverified Excel connection: "+e.Key);CheckRef(path,m.Groups["path"].Value.Trim('"'),deliverable);}}}}
   public static void MakePortable(string path,DwgVersion version,Action<string> say){
    string root=Path.GetDirectoryName(Path.GetFullPath(path));
    string tmp=Path.Combine(root,"R"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");
    bool changed=false;
    try{
     using(var db=Open(path)){
      InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
       var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
       var images=new HashSet<ObjectId>();var underlays=new HashSet<ObjectId>();
       string ConvertRef(string value){
        string resolved=CheckRef(path,value,root);
        string rel=Relative(root,resolved);
        if(!string.Equals(value,rel,StringComparison.OrdinalIgnoreCase)){changed=true;say("REBASE "+value+" -> "+rel);}
        return rel;
       }
       foreach(ObjectId bid in bt){
        var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);if(b.IsDependent)continue;
        if(b.IsFromExternalReference||b.IsFromOverlayReference){string rel=ConvertRef(b.PathName);if(rel!=b.PathName){b.UpgradeOpen();b.PathName=rel;}continue;}
        foreach(ObjectId id in b){var obj=tr.GetObject(id,OpenMode.ForRead);if(obj is RasterImage im)images.Add(im.ImageDefId);if(obj is UnderlayReference u)underlays.Add(u.DefinitionId);}
       }
       foreach(var id in images){var def=(RasterImageDef)tr.GetObject(id,OpenMode.ForRead);string rel=ConvertRef(def.SourceFileName);if(rel!=def.SourceFileName){def.UpgradeOpen();def.SourceFileName=rel;}}
       foreach(var id in underlays){var def=(UnderlayDefinition)tr.GetObject(id,OpenMode.ForRead);string rel=ConvertRef(def.SourceFileName);if(rel!=def.SourceFileName){def.UpgradeOpen();var prop=def.GetType().GetProperty("SourceFileName");if(prop==null||!prop.CanWrite)throw new System.Exception("Underlay path cannot be rebased");prop.SetValue(def,rel);}}
       var nod=(DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
       if(nod.Contains("ACAD_DATALINK")){var dict=(DBDictionary)tr.GetObject(nod.GetAt("ACAD_DATALINK"),OpenMode.ForRead);foreach(DBDictionaryEntry e in dict){var obj=tr.GetObject(e.Value,OpenMode.ForRead);var prop=obj.GetType().GetProperty("ConnectionString");string val=(string)prop?.GetValue(obj);var m=Regex.Match(val??"",@"^(?<path>.+?\.(?:xlsx|xlsm|xls|xlsb|csv))(?<suffix>.*)$",RegexOptions.IgnoreCase);if(!m.Success)throw new System.Exception("Unverified data link "+e.Key);string rel=ConvertRef(m.Groups["path"].Value.Trim('"'))+m.Groups["suffix"].Value;if(rel!=val){obj.UpgradeOpen();prop.SetValue(obj,rel);}}}
       tr.Commit();
      }});
      if(changed)db.SaveAs(tmp,version);
     }
     if(changed)File.Replace(tmp,path,null);
    }finally{if(File.Exists(tmp))File.Delete(tmp);}
   }
   static string PortableRasterPath(string owner,string absolute){
    string rel=Relative(Path.GetDirectoryName(owner),absolute);
    return rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||rel.StartsWith("."+Path.DirectorySeparatorChar,StringComparison.Ordinal)?rel:"."+Path.DirectorySeparatorChar+rel;
   }
   static void SetRasterDefinition(RasterImageDef def,string owner,string absolute){
    if(def.IsLoaded)def.Unload(false);
    def.SourceFileName=PortableRasterPath(owner,absolute);
    def.ActiveFileName=absolute;
    def.Load();
    if(!def.IsLoaded)throw new System.Exception("Raster load failed: "+absolute);
   }
   public static void RefreshRaster(string path,DwgVersion version,Action<string> say){
    string root=Path.GetDirectoryName(Path.GetFullPath(path));
    string temp=Path.Combine(root,"I"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");
    bool changed=false;
    try{
     using(var db=Open(path)){
      InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
       var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
       var entities=new List<Tuple<ObjectId,bool>>();
       var definitions=new HashSet<ObjectId>();
       foreach(ObjectId bid in bt){
        var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
        if(b.IsDependent||b.IsFromExternalReference||b.IsFromOverlayReference)continue;
        foreach(ObjectId id in b)if(tr.GetObject(id,OpenMode.ForRead) is RasterImage image){
         if(image.ImageDefId.IsNull)throw new System.Exception("Raster image has no definition: "+image.Handle);
         entities.Add(Tuple.Create(id,image.ShowImage));definitions.Add(image.ImageDefId);
        }
       }
       if(entities.Count==0){tr.Commit();return;}
       RasterImage.EnableReactors(true);
       foreach(var id in definitions){
        var def=(RasterImageDef)tr.GetObject(id,OpenMode.ForWrite);
        string absolute=CheckRef(path,def.SourceFileName,root);
        SetRasterDefinition(def,path,absolute);
        say("RASTER RELOAD "+def.Handle+" | saved="+def.SourceFileName+" | active="+def.ActiveFileName);
       }
       foreach(var item in entities){
        var image=(RasterImage)tr.GetObject(item.Item1,OpenMode.ForWrite);
        var def=(RasterImageDef)tr.GetObject(image.ImageDefId,OpenMode.ForWrite);
        if(image.ReactorId.IsNull)image.AssociateRasterDef(def);
        image.ShowImage=item.Item2;
        if(image.ReactorId.IsNull)throw new System.Exception("Raster reactor is missing after repair: "+image.Handle);
       }
       changed=true;tr.Commit();
      }});
      if(changed)db.SaveAs(temp,version);
     }
     if(changed)File.Replace(temp,path,null);
    }finally{if(File.Exists(temp))File.Delete(temp);}
   }
   public static void AssertVisibleRaster(string path,int count){
    using(var db=Open(path))using(var tr=db.TransactionManager.StartTransaction()){
     var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);int found=0;
     foreach(ObjectId bid in bt){
      var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);
      if(b.IsDependent||b.IsFromExternalReference||b.IsFromOverlayReference)continue;
      foreach(ObjectId id in b)if(tr.GetObject(id,OpenMode.ForRead) is RasterImage im){
       if(im.ImageDefId.IsNull||im.ReactorId.IsNull||!im.ShowImage)throw new System.Exception("Raster display association lost: "+im.Handle);
       var def=(RasterImageDef)tr.GetObject(im.ImageDefId,OpenMode.ForRead);
       if(Path.IsPathRooted(def.SourceFileName))throw new System.Exception("Raster path is not portable: "+def.SourceFileName);
       CheckRef(path,def.SourceFileName,Path.GetDirectoryName(path));found++;
      }
     }
     if(found!=count)throw new System.Exception("Raster fixture count mismatch: "+found+" / "+count);
    }
   }
   public void Publish(string source,string final,string stem){bool hasLinks,unexpectedXref;Publish(source,final,stem,out hasLinks,false,out unexpectedXref);}
   public void Publish(string source,string final,string stem,out bool hasExternalLinks){bool unexpectedXref;Publish(source,final,stem,out hasExternalLinks,false,out unexpectedXref);}
   public void Publish(string source,string final,string stem,out bool hasExternalLinks,bool abortOnXref,out bool foundUnexpectedXref){
    hasExternalLinks=false;foundUnexpectedXref=false;
    var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);string links=Path.Combine(root,"Links");source=Path.GetFullPath(source);map[source]=final;
    try{
     CopyDwg(source,final,links,map,out hasExternalLinks,abortOnXref,out foundUnexpectedXref);
     if(foundUnexpectedXref)return;
     foreach(var f in Directory.GetFiles(Path.GetDirectoryName(source),"*",SearchOption.AllDirectories)){if(map.ContainsKey(Path.GetFullPath(f)))continue;string ext=Path.GetExtension(f).ToLowerInvariant();if(new[]{".png",".jpg",".jpeg",".bmp",".tif",".tiff",".gif",".xlsx",".xls",".xlsm",".csv",".pdf",".dwf",".dgn",".pc3",".ctb",".stb"}.Contains(ext)){CopyAsset(f,links,map);hasExternalLinks=true;}}
    }catch{if(File.Exists(final))File.Delete(final);throw;}
   }
   string Allocate(string source,string links,Dictionary<string,string> map){
    source=Path.GetFullPath(source);if(map.TryGetValue(source,out var found))return found;
    Directory.CreateDirectory(links);
    string hash=ComputeSha256(source),dest;
    // Identical content already stored in this job: reuse the single file.
    if(hashMap.TryGetValue(hash,out dest)&&(File.Exists(dest)||usedDestPaths.Contains(dest))){map[source]=dest;say("LINK DEDUP "+Path.GetFileName(source)+" -> "+Path.GetFileName(dest));return dest;}
    string stem=Path.GetFileNameWithoutExtension(source),ext=Path.GetExtension(source);
    dest=Path.Combine(links,Path.GetFileName(source));
    for(int i=2;;i++){
     bool taken=File.Exists(dest)||usedDestPaths.Contains(dest);
     if(!taken&&existingLinks!=null){string ex=Path.Combine(existingLinks,Path.GetFileName(dest));if(File.Exists(ex)&&!string.Equals(ComputeSha256(ex),hash,StringComparison.OrdinalIgnoreCase))taken=true;}
     if(!taken)break;
     dest=Path.Combine(links,stem+"_"+i+ext);
    }
    usedDestPaths.Add(dest);hashMap[hash]=dest;map[source]=dest;return dest;
   }
   string CopyAsset(string source,string links,Dictionary<string,string> map){if(map.TryGetValue(Path.GetFullPath(source),out var existing))return existing;string dest=Allocate(source,links,map);if(!File.Exists(dest))File.Copy(source,dest,false);return dest;}
   string Link(string owner,string final,string reference,string links,Dictionary<string,string> map,bool dwg=false){string source=Resolve(owner,reference);string dest;if(!map.TryGetValue(source,out dest)){if(dwg){dest=Allocate(source,links,map);if(!File.Exists(dest)){bool childLinks,childXref;CopyDwg(source,dest,links,map,out childLinks,false,out childXref);}}else dest=CopyAsset(source,links,map);}string rel=Relative(Path.GetDirectoryName(final),dest);say("LINK "+reference+" -> "+rel);return rel;}
   void CopyDwg(string source,string final,string links,Dictionary<string,string> map,out bool modified,bool abortOnXref,out bool foundUnexpectedXref){
    modified=false;foundUnexpectedXref=false;
    Directory.CreateDirectory(Path.GetDirectoryName(final));string temp=Path.Combine(Path.GetDirectoryName(final),"P"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");string step="COPY STAGING INPUT";string input=Path.Combine(Path.GetDirectoryName(final),"I"+Guid.NewGuid().ToString("N").Substring(0,8)+".dwg");
    try{
     File.Copy(source,input,false);File.SetAttributes(input,FileAttributes.Normal);
     step="READ STAGING INPUT";say("PACK READ "+input+" (source "+source+")");
     bool hasChanges=false,hitXref=false;
     using(var db=Open(input)){
      InDb(db,()=>{using(var tr=db.TransactionManager.StartTransaction()){
       var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);var images=new HashSet<ObjectId>();var underlays=new HashSet<ObjectId>();
       foreach(ObjectId bid in bt){
        var b=(BlockTableRecord)tr.GetObject(bid,OpenMode.ForRead);if(b.IsDependent)continue;
        if(b.IsFromExternalReference||b.IsFromOverlayReference){
         if(abortOnXref){hitXref=true;return;}
         string rel=Link(source,final,b.PathName,links,map,true);b.UpgradeOpen();b.PathName=rel;hasChanges=true;continue;
        }
        foreach(ObjectId eid in b){var obj=tr.GetObject(eid,OpenMode.ForRead);if(obj is RasterImage image)images.Add(image.ImageDefId);if(obj is UnderlayReference underlay)underlays.Add(underlay.DefinitionId);}
       }
       foreach(var id in images){if(id.IsNull)throw new System.Exception("Missing raster definition");var def=(RasterImageDef)tr.GetObject(id,OpenMode.ForWrite);string rel=Link(source,final,def.SourceFileName,links,map);string packed=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(final),rel));SetRasterDefinition(def,final,packed);hasChanges=true;}
       foreach(var id in underlays){var def=(UnderlayDefinition)tr.GetObject(id,OpenMode.ForWrite);var prop=def.GetType().GetProperty("SourceFileName");if(prop==null||!prop.CanWrite)throw new System.Exception("Underlay path not writable: "+def.SourceFileName);prop.SetValue(def,Link(source,final,def.SourceFileName,links,map));hasChanges=true;}
       // Excel links are stored in the named-object dictionary. Preserve the sheet/range suffix.
       var nod=(DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
       if(nod.Contains("ACAD_DATALINK")){var dict=(DBDictionary)tr.GetObject(nod.GetAt("ACAD_DATALINK"),OpenMode.ForRead);foreach(DBDictionaryEntry entry in dict){var obj=tr.GetObject(entry.Value,OpenMode.ForWrite);var prop=obj.GetType().GetProperty("ConnectionString");if(prop==null||!prop.CanWrite)throw new System.Exception("Unsupported data link: "+entry.Key);string connection=(string)prop.GetValue(obj);var m=Regex.Match(connection??"",@"^(?<path>.+?\.(?:xlsx|xlsm|xls|xlsb|csv))(?<suffix>.*)$",RegexOptions.IgnoreCase);if(!m.Success)throw new System.Exception("Unsupported Excel connection: "+connection);prop.SetValue(obj,Link(source,final,m.Groups["path"].Value.Trim('"'),links,map)+m.Groups["suffix"].Value);hasChanges=true;}}
       if(hasChanges)tr.Commit();
      }});
      if(hitXref){foundUnexpectedXref=true;return;}
      if(hasChanges){step="SAVE STAGED";say("PACK SAVE "+temp);db.SaveAs(temp,version);}
     }
     modified=hasChanges;
     if(hasChanges){step="MOVE STAGED";File.Move(temp,final);}
     else{step="FAST-COPY STAGED";say("PACK FAST-COPY (0 links) "+final);File.Move(input,final);}
    }catch(System.Exception ex){throw new System.Exception(step+" | "+source+" -> "+final+" | "+ex.Message,ex);}
    finally{if(File.Exists(temp))File.Delete(temp);if(File.Exists(input))File.Delete(input);}
    if(!foundUnexpectedXref&&(!File.Exists(final)||new FileInfo(final).Length==0))throw new System.Exception("Failed to save "+final);
   }
  }
 }
}
