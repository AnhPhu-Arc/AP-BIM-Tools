using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using CadSheetExport;

internal static class Program {
 sealed class FakeSheet {
  public string UniqueId;
  public string Number;
  public FakeSheet(string uid, string number) { UniqueId = uid; Number = number; }
 }
 static int checks;
 static void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
 static void Main() {
  var dir = Path.Combine(Path.GetTempPath(), "ap-cad-settings-" + Guid.NewGuid().ToString("N"));
  var file = Path.Combine(dir, "last-export.xml");
  var selFile = Path.Combine(dir, "last-sheet-selections.xml");
  try {
   Check(LastExportSettings.Load(file).Count == 0, "first run");
   var p = new Dictionary<string, string> {
    {"folder", @"D:\Hồ sơ & bản vẽ\Đợt 01"}, {"rule", "<Sheet Number>-<Sheet Name>"}, {"mode", "C - Một DWG / Model (chạy nền)"}, {"columns", "7"}, {"gap", "25.5"}, {"xref", "False"}, {"dst", "True"}, {"project", @"D:\A.rvt"}
   };
   LastExportSettings.Save(file, p);
   var q = LastExportSettings.Load(file);
   Check(q.Count == p.Count, "count");
   foreach (var item in p) Check(q[item.Key] == item.Value, "roundtrip " + item.Key);
   Check(LastExportSettings.Number(q, "columns", 5, 1, 30) == 7, "columns");
   Check(LastExportSettings.Number(q, "gap", 50, 0, 100000) == 25.5m, "decimal invariant");
   Check(LastExportSettings.Flag(q, "dst", false), "bool");
   Check(LastExportSettings.Index("R2013", new[] { "R2018", "R2013" }) == 1, "exact selection");
   Check(LastExportSettings.Index("missing", new[] { "R2018" }) == -1, "missing option");
   Check(LastExportSettings.SameProject(q["project"], @"d:\a.rvt"), "same project");
   Check(!LastExportSettings.SameProject(q["project"], @"D:\B.rvt"), "different project");
   Check(!LastExportSettings.SameProject("", ""), "unsaved project");
   q["columns"] = "999"; Check(LastExportSettings.Number(q, "columns", 5, 1, 30) == 5, "out of range");
   q["folder"] = @"D:\Đợt 02"; LastExportSettings.Save(file, q); Check(LastExportSettings.Load(file)["folder"] == q["folder"], "atomic replacement");
   q["oversize"] = new string('a', 70000); bool oversized = false;
   try { LastExportSettings.Save(file, q); } catch (InvalidDataException) { oversized = true; }
   Check(oversized && LastExportSettings.Load(file)["folder"] == q["folder"], "failed save preserves previous");
   File.WriteAllText(file, "<!DOCTYPE x [<!ENTITY a 'bad'>]><CadExportSettings schema='1'>&a;</CadExportSettings>");
   bool rejected = false; try { LastExportSettings.Load(file); } catch (System.Xml.XmlException) { rejected = true; }
   Check(rejected, "reject DTD");
   File.WriteAllText(file, "<CadExportSettings schema='2'/>"); rejected = false;
   try { LastExportSettings.Load(file); } catch (InvalidDataException) { rejected = true; }
   Check(rejected, "unsupported schema");

   // Per-project sheet selection persistence tests
   Check(LastExportSettings.NormalizeProjectKey(@"D:\A.rvt", "A") == @"D:\A.rvt", "path key preferred");
   Check(LastExportSettings.NormalizeProjectKey("", "Project1") == "title:Project1", "unsaved title key fallback");
   Check(LastExportSettings.NormalizeProjectKey("  ", "  ") == "", "empty key");
   Check(LastExportSettings.LoadProjectSheets(selFile, @"D:\A.rvt") == null, "missing sheet selection file");

   LastExportSettings.SaveProjectSheets(selFile, @"D:\A.rvt", "Tất cả Sheet", new[] {
    new SavedSheetKey("uid-a1", "A3-1009"),
    new SavedSheetKey("uid-a2", "A3-1101"),
    new SavedSheetKey("uid-a1", "A3-1009") // duplicate ignored
   });
   LastExportSettings.SaveProjectSheets(selFile, @"D:\B.rvt", "Print Set: PH1", new[] {
    new SavedSheetKey("uid-b1", "S1-01")
   });

   var projA = LastExportSettings.LoadProjectSheets(selFile, @"d:\a.rvt");
   var projB = LastExportSettings.LoadProjectSheets(selFile, @"D:\B.rvt");
   Check(projA != null && projA.SourceName == "Tất cả Sheet" && projA.Sheets.Count == 2, "project A isolated & deduped");
   Check(projB != null && projB.SourceName == "Print Set: PH1" && projB.Sheets.Count == 1, "project B isolated");

   // Re-saving A updates only A without affecting B
   LastExportSettings.SaveProjectSheets(selFile, @"D:\A.rvt", "Sheet List: KT", new[] {
    new SavedSheetKey("uid-a3", "A3-1200")
   });
   Check(LastExportSettings.LoadProjectSheets(selFile, @"D:\A.rvt").SourceName == "Sheet List: KT", "project A updated source");
   Check(LastExportSettings.LoadProjectSheets(selFile, @"D:\A.rvt").Sheets[0].UniqueId == "uid-a3", "project A updated sheets");
   Check(LastExportSettings.LoadProjectSheets(selFile, @"D:\B.rvt").Sheets[0].UniqueId == "uid-b1", "project B untouched");

   // MatchSavedSheets: UniqueId priority + case-insensitive SheetNumber fallback + no double matching + missing count
   var avail = new List<FakeSheet> {
    new FakeSheet("uid-renamed", "A3-2000"),   // matched by UniqueId even though SheetNumber changed
    new FakeSheet("uid-new-100", "a3-1009"),   // matched by SheetNumber fallback (case-insensitive)
    new FakeSheet("uid-other", "A3-9999")
   };
   var savedKeys = new List<SavedSheetKey> {
    new SavedSheetKey("uid-renamed", "OLD-NUMBER"),
    new SavedSheetKey("uid-stale", "A3-1009"),
    new SavedSheetKey("uid-dup-fallback", "a3-1009"), // already consumed above, must not double-match
    new SavedSheetKey("uid-missing", "A3-9998")
   };
   var match = LastExportSettings.MatchSavedSheets(avail, s => s.UniqueId, s => s.Number, savedKeys);
   Check(match.SavedCount == 4, "saved count");
   Check(match.Matched.Count == 2, "matched count (no double-match)");
   Check(match.Matched.Select(x => x.UniqueId).SequenceEqual(new[] { "uid-renamed", "uid-new-100" }), "match priority & fallback");
   Check(match.MissingCount == 2, "missing count");

   // Eviction when exceeding maxProjects
   var evictFile = Path.Combine(dir, "evict.xml");
   LastExportSettings.SaveProjectSheets(evictFile, @"D:\P1.rvt", "S", new[] { new SavedSheetKey("1", "A1") }, 2);
   System.Threading.Thread.Sleep(20);
   LastExportSettings.SaveProjectSheets(evictFile, @"D:\P2.rvt", "S", new[] { new SavedSheetKey("2", "A2") }, 2);
   System.Threading.Thread.Sleep(20);
   LastExportSettings.SaveProjectSheets(evictFile, @"D:\P3.rvt", "S", new[] { new SavedSheetKey("3", "A3") }, 2);
   Check(LastExportSettings.LoadProjectSheets(evictFile, @"D:\P1.rvt") == null, "oldest evicted");
   Check(LastExportSettings.LoadProjectSheets(evictFile, @"D:\P2.rvt") != null, "newer kept 1");
   Check(LastExportSettings.LoadProjectSheets(evictFile, @"D:\P3.rvt") != null, "newer kept 2");

   // DTD and schema rejection for sheet selection XML
   File.WriteAllText(selFile, "<!DOCTYPE x [<!ENTITY a 'bad'>]><CadExportSheetSelections schema='1'>&a;</CadExportSheetSelections>");
   rejected = false; try { LastExportSettings.LoadAllProjectSheets(selFile); } catch (System.Xml.XmlException) { rejected = true; }
   Check(rejected, "sheet selection reject DTD");
   File.WriteAllText(selFile, "<CadExportSheetSelections schema='99'/>");
   rejected = false; try { LastExportSettings.LoadAllProjectSheets(selFile); } catch (InvalidDataException) { rejected = true; }
   Check(rejected, "sheet selection unsupported schema");

   Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "temporary cleanup");
   Console.WriteLine("PASS: " + checks + " CAD settings & sheet selection assertions.");
  } finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
 }
}
