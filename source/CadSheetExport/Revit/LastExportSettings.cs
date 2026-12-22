using System;
using System.IO;
using System.Xml;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

namespace CadSheetExport {
 internal sealed class SavedSheetKey {
  internal readonly string UniqueId;
  internal readonly string SheetNumber;
  internal SavedSheetKey(string uniqueId, string sheetNumber) {
   UniqueId = uniqueId ?? "";
   SheetNumber = sheetNumber ?? "";
  }
 }

 internal sealed class SavedProjectSheets {
  internal readonly string ProjectKey;
  internal readonly string SourceName;
  internal readonly string UpdatedUtc;
  internal readonly List<SavedSheetKey> Sheets;
  internal SavedProjectSheets(string projectKey, string sourceName, string updatedUtc, List<SavedSheetKey> sheets) {
   ProjectKey = projectKey ?? "";
   SourceName = sourceName ?? "";
   UpdatedUtc = updatedUtc ?? "";
   Sheets = sheets ?? new List<SavedSheetKey>();
  }
 }

 internal sealed class SheetMatchResult<T> {
  internal readonly List<T> Matched;
  internal readonly int SavedCount;
  internal readonly int MissingCount;
  internal SheetMatchResult(List<T> matched, int savedCount, int missingCount) {
   Matched = matched ?? new List<T>();
   SavedCount = savedCount;
   MissingCount = missingCount;
  }
 }

 internal static class LastExportSettings {
  const int Limit = 65536;
  const int SheetSelectionLimit = 2 * 1024 * 1024;
  internal static string DefaultPath {
   get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AP-BIM Tools", "CAD Export", "last-export.xml"); }
  }
  internal static string DefaultSheetSelectionPath {
   get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AP-BIM Tools", "CAD Export", "last-sheet-selections.xml"); }
  }
  internal static Dictionary<string, string> Load(string path) {
   var values = new Dictionary<string, string>(StringComparer.Ordinal);
   if (!File.Exists(path)) return values;
   using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
    if (stream.Length > Limit) throw new InvalidDataException("Settings file exceeds size limit.");
    var opts = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit };
    using (var reader = XmlReader.Create(stream, opts)) {
     var xml = new XmlDocument { XmlResolver = null }; xml.Load(reader);
     var root = xml.DocumentElement;
     if (root == null || root.Name != "CadExportSettings" || root.GetAttribute("schema") != "1") throw new InvalidDataException("Unsupported settings schema.");
     foreach (XmlNode n in root.ChildNodes) {
      var entry = n as XmlElement; if (entry == null) continue;
      if (entry.Name != "Option") throw new InvalidDataException("Invalid option.");
      string key = entry.GetAttribute("key");
      if (string.IsNullOrEmpty(key) || values.ContainsKey(key)) throw new InvalidDataException("Invalid or duplicate option.");
      values.Add(key, entry.GetAttribute("value"));
     }
    }
   }
   return values;
  }
  internal static void Save(string path, IDictionary<string, string> values) {
   var full = Path.GetFullPath(path);
   Directory.CreateDirectory(Path.GetDirectoryName(full));
   string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
   try {
    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
     using (var writer = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true, CloseOutput = false })) {
      writer.WriteStartDocument(); writer.WriteStartElement("CadExportSettings"); writer.WriteAttributeString("schema", "1");
      foreach (var p in values) {
       writer.WriteStartElement("Option"); writer.WriteAttributeString("key", p.Key); writer.WriteAttributeString("value", p.Value ?? ""); writer.WriteEndElement();
      }
      writer.WriteEndElement(); writer.WriteEndDocument();
     }
     if (file.Length > Limit) throw new InvalidDataException("Settings file exceeds size limit.");
     file.Flush(true);
    }
    if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full);
   } finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
  }
  internal static string NormalizeProjectKey(string pathName, string docTitle) {
   if (!string.IsNullOrWhiteSpace(pathName)) return pathName.Trim();
   if (!string.IsNullOrWhiteSpace(docTitle)) return "title:" + docTitle.Trim();
   return "";
  }
  internal static List<SavedProjectSheets> LoadAllProjectSheets(string path) {
   var projects = new List<SavedProjectSheets>();
   if (!File.Exists(path)) return projects;
   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
    if (stream.Length > SheetSelectionLimit) throw new InvalidDataException("Sheet selection file exceeds size limit.");
    var opts = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = SheetSelectionLimit };
    using (var reader = XmlReader.Create(stream, opts)) {
     var xml = new XmlDocument { XmlResolver = null }; xml.Load(reader);
     var root = xml.DocumentElement;
     if (root == null || root.Name != "CadExportSheetSelections" || root.GetAttribute("schema") != "1") throw new InvalidDataException("Unsupported sheet selection schema.");
     foreach (XmlNode n in root.ChildNodes) {
      var projEl = n as XmlElement; if (projEl == null) continue;
      if (projEl.Name != "Project") throw new InvalidDataException("Invalid project entry.");
      string key = projEl.GetAttribute("key");
      if (string.IsNullOrWhiteSpace(key) || !seen.Add(key)) throw new InvalidDataException("Invalid or duplicate project key.");
      string sourceName = projEl.GetAttribute("source");
      string updatedUtc = projEl.GetAttribute("updated");
      var sheets = new List<SavedSheetKey>();
      foreach (XmlNode sn in projEl.ChildNodes) {
       var sheetEl = sn as XmlElement; if (sheetEl == null) continue;
       if (sheetEl.Name != "Sheet") throw new InvalidDataException("Invalid sheet entry.");
       string uid = sheetEl.GetAttribute("uid");
       string number = sheetEl.GetAttribute("number");
       if (!string.IsNullOrEmpty(uid) || !string.IsNullOrEmpty(number)) sheets.Add(new SavedSheetKey(uid, number));
      }
      projects.Add(new SavedProjectSheets(key, sourceName, updatedUtc, sheets));
     }
    }
   }
   return projects;
  }
  internal static SavedProjectSheets LoadProjectSheets(string path, string projectKey) {
   if (string.IsNullOrWhiteSpace(projectKey)) return null;
   string normalized = projectKey.Trim();
   var all = LoadAllProjectSheets(path);
   return all.FirstOrDefault(p => string.Equals(p.ProjectKey, normalized, StringComparison.OrdinalIgnoreCase));
  }
  internal static void SaveProjectSheets(string path, string projectKey, string sourceName, IEnumerable<SavedSheetKey> sheets, int maxProjects = 50) {
   if (string.IsNullOrWhiteSpace(projectKey)) throw new ArgumentException("Project key is required.", nameof(projectKey));
   string normalized = projectKey.Trim();
   var entries = LoadAllProjectSheets(path);
   entries.RemoveAll(p => string.Equals(p.ProjectKey, normalized, StringComparison.OrdinalIgnoreCase));
   var deduped = new List<SavedSheetKey>();
   var seenUids = new HashSet<string>(StringComparer.Ordinal);
   var seenNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   if (sheets != null) {
    foreach (var s in sheets) {
     if (s == null) continue;
     string uid = (s.UniqueId ?? "").Trim();
     string num = (s.SheetNumber ?? "").Trim();
     if (uid.Length == 0 && num.Length == 0) continue;
     if (uid.Length > 0) {
      if (!seenUids.Add(uid)) continue;
     } else if (!seenNumbers.Add(num)) {
      continue;
     }
     deduped.Add(new SavedSheetKey(uid, num));
    }
   }
   entries.Add(new SavedProjectSheets(normalized, sourceName ?? "", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), deduped));
   if (maxProjects > 0 && entries.Count > maxProjects) {
    entries = entries
     .Select((entry, idx) => new { entry, idx, stamp = ParseUtc(entry.UpdatedUtc) })
     .OrderByDescending(x => x.stamp)
     .ThenByDescending(x => x.idx)
     .Take(maxProjects)
     .Select(x => x.entry)
     .ToList();
   }
   var full = Path.GetFullPath(path);
   Directory.CreateDirectory(Path.GetDirectoryName(full));
   string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
   try {
    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
     using (var writer = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true, CloseOutput = false })) {
      writer.WriteStartDocument();
      writer.WriteStartElement("CadExportSheetSelections");
      writer.WriteAttributeString("schema", "1");
      foreach (var proj in entries) {
       writer.WriteStartElement("Project");
       writer.WriteAttributeString("key", proj.ProjectKey);
       writer.WriteAttributeString("source", proj.SourceName ?? "");
       writer.WriteAttributeString("updated", proj.UpdatedUtc ?? "");
       foreach (var s in proj.Sheets) {
        writer.WriteStartElement("Sheet");
        writer.WriteAttributeString("uid", s.UniqueId ?? "");
        writer.WriteAttributeString("number", s.SheetNumber ?? "");
        writer.WriteEndElement();
       }
       writer.WriteEndElement();
      }
      writer.WriteEndElement();
      writer.WriteEndDocument();
     }
     if (file.Length > SheetSelectionLimit) throw new InvalidDataException("Sheet selection file exceeds size limit.");
     file.Flush(true);
    }
    if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full);
   } finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
  }
  static DateTime ParseUtc(string value) {
   DateTime dt;
   return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt) ? dt : DateTime.MinValue;
  }
  internal static SheetMatchResult<T> MatchSavedSheets<T>(IList<T> available, Func<T, string> getUid, Func<T, string> getNumber, IList<SavedSheetKey> saved) {
   var matched = new List<T>();
   if (saved == null || saved.Count == 0) return new SheetMatchResult<T>(matched, 0, 0);
   var validSaved = saved.Where(s => s != null && (!string.IsNullOrWhiteSpace(s.UniqueId) || !string.IsNullOrWhiteSpace(s.SheetNumber))).ToList();
   if (validSaved.Count == 0 || available == null || available.Count == 0) return new SheetMatchResult<T>(matched, validSaved.Count, validSaved.Count);
   var used = new bool[available.Count];
   var byUid = new Dictionary<string, int>(StringComparer.Ordinal);
   var byNumber = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < available.Count; i++) {
    string uid = (getUid(available[i]) ?? "").Trim();
    if (uid.Length > 0 && !byUid.ContainsKey(uid)) byUid.Add(uid, i);
    string num = (getNumber(available[i]) ?? "").Trim();
    if (num.Length > 0 && !byNumber.ContainsKey(num)) byNumber.Add(num, i);
   }
   var unmatched = new List<SavedSheetKey>();
   // Pass 1: exact UniqueId match.
   foreach (var s in validSaved) {
    string uid = (s.UniqueId ?? "").Trim();
    int idx;
    if (uid.Length > 0 && byUid.TryGetValue(uid, out idx) && !used[idx]) {
     used[idx] = true;
     matched.Add(available[idx]);
    } else {
     unmatched.Add(s);
    }
   }
   // Pass 2: case-insensitive SheetNumber fallback for entries not matched by UniqueId.
   foreach (var s in unmatched) {
    string num = (s.SheetNumber ?? "").Trim();
    int idx;
    if (num.Length > 0 && byNumber.TryGetValue(num, out idx) && !used[idx]) {
     used[idx] = true;
     matched.Add(available[idx]);
    }
   }
   return new SheetMatchResult<T>(matched, validSaved.Count, Math.Max(0, validSaved.Count - matched.Count));
  }
  internal static string Get(IDictionary<string, string> values, string key, string fallback) {
   string v; return values.TryGetValue(key, out v) ? v : fallback;
  }
  internal static int Index(string saved, IList<string> items) {
   if (string.IsNullOrEmpty(saved)) return -1;
   for (int i = 0; i < items.Count; i++) if (string.Equals(items[i], saved, StringComparison.Ordinal)) return i;
   return -1;
  }
  internal static decimal Number(IDictionary<string, string> values, string key, decimal fallback, decimal min, decimal max) {
   decimal n; return decimal.TryParse(Get(values, key, ""), NumberStyles.Number, CultureInfo.InvariantCulture, out n) && n >= min && n <= max ? n : fallback;
  }
  internal static bool Flag(IDictionary<string, string> values, string key, bool fallback) {
   bool b; return bool.TryParse(Get(values, key, ""), out b) ? b : fallback;
  }
  internal static bool SameProject(string saved, string current) {
   return !string.IsNullOrWhiteSpace(saved) && !string.IsNullOrWhiteSpace(current) && string.Equals(saved, current, StringComparison.OrdinalIgnoreCase);
  }
 }
}
