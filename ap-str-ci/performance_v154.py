from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")

write("src/BatchOrderPolicy.cs",r'''using System;
using System.Collections.Generic;
using System.Linq;
namespace AP.Str.XClip {
internal static class BatchOrderPolicy {
    // Preserve the original relative order of every entity, inserting each
    // glyph immediately below its anchor. No global move-to-bottom shortcut.
    internal static T[] InsertBelow<T>(IEnumerable<T> current,IDictionary<T,T> insertions){
        var all=current.ToArray();var seen=new HashSet<T>(all);
        if(seen.Count!=all.Length||insertions.Values.Distinct().Count()!=insertions.Count||
           insertions.Any(p=>!seen.Contains(p.Key)||!seen.Contains(p.Value)||insertions.ContainsKey(p.Value)))
            throw new InvalidOperationException("Invalid batch draw order.");
        var newIds=new HashSet<T>(insertions.Values);var output=new List<T>(all.Length);
        foreach(var id in all){
            if(newIds.Contains(id))continue;
            if(insertions.TryGetValue(id,out T glyph))output.Add(glyph);
            output.Add(id);
        }
        if(output.Count!=all.Length)throw new InvalidOperationException("Batch draw order count mismatch.");
        return output.ToArray();
    }
}
}
''')
edit("src/RevitHatchFidelity.cs",[
('int small=0;\n                    foreach(var point in existing){','int small=0;var insertions=new Dictionary<ObjectId,ObjectId>();\n                    foreach(var point in existing){'),
('order.MoveBelow(new ObjectIdCollection(new[]{glyph.ObjectId}),point.ObjectId);','insertions.Add(point.ObjectId,glyph.ObjectId);'),
('tr.Commit();report.ExistingPoints+=existing.Length;report.SmallGlyphs+=small;',
'''// One native reorder per owner instead of a call per glyph.
                    if(insertions.Count>0){
                        var current=order.GetFullDrawOrder(0).Cast<ObjectId>().ToArray();
                        var desired=BatchOrderPolicy.InsertBelow(current,insertions);
                        try{
                            order.SetRelativeDrawOrder(new ObjectIdCollection(desired));
                            if(!order.GetFullDrawOrder(0).Cast<ObjectId>().SequenceEqual(desired))
                                throw new InvalidOperationException("Batch glyph draw-order verification failed.");
                        }catch(System.Exception){
                            // Restore old relative order before the proven per-point fallback.
                            order.SetRelativeDrawOrder(new ObjectIdCollection(current));
                            if(!order.GetFullDrawOrder(0).Cast<ObjectId>().SequenceEqual(current))throw;
                            foreach(var item in insertions)order.MoveBelow(new ObjectIdCollection(new[]{item.Value}),item.Key);
                            if(!order.GetFullDrawOrder(0).Cast<ObjectId>().SequenceEqual(desired))throw;
                        }
                    }
                    tr.Commit();report.ExistingPoints+=existing.Length;report.SmallGlyphs+=small;''')
])
# Try faster per-tile plotting with calibration controls visible, then
# independently compare the crop with the equivalent region of the already
# verified full image. On any failure, run the prior two-pass tile routine.
edit("src/AdaptiveImageTiles.cs",[
('    internal static Bitmap Compose(List<Tile> tiles,Bitmap reference,out string diagnostic){',r'''    internal static bool MatchesReferenceRegion(Bitmap tile,RectangleF area,Bitmap reference){
        if(area.Width<=0||area.Height<=0)return false;
        double expected=(reference.Width*area.Width)/(reference.Height*area.Height);
        if(Math.Abs((double)tile.Width/tile.Height/expected-1)>.03)return false;
        using(var a=new Bitmap(96,96,PixelFormat.Format24bppRgb))
        using(var b=new Bitmap(96,96,PixelFormat.Format24bppRgb)){
            using(var g=Graphics.FromImage(a)){g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.DrawImage(tile,new Rectangle(0,0,96,96));}
            using(var g=Graphics.FromImage(b)){
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                var source=new RectangleF(area.X*reference.Width,area.Y*reference.Height,area.Width*reference.Width,area.Height*reference.Height);
                g.DrawImage(reference,new RectangleF(0,0,96,96),source,GraphicsUnit.Pixel);
            }
            return Agree(a,b,16,.10);
        }
    }
    internal static Bitmap Compose(List<Tile> tiles,Bitmap reference,out string diagnostic){''')
])
p=root/"src/AdaptiveNativePlot.cs";s=p.read_text(encoding="utf-8-sig")
old='''        diagnostic="adaptive plot not required";var db=work.Database;'''
assert s.count(old)==1
s=s.replace(old,r'''        var clock=System.Diagnostics.Stopwatch.StartNew();
        if(TryAdaptivePlotCore(work,modelId,calibrationLayer,graphic,all,file,true,clock,out diagnostic))return true;
        // A grid of 1 needs no additional plotting. If the combined-calibration
        // mosaic failed, retry the original fully separated calibration path.
        if(!diagnostic.StartsWith("retry separated: ",StringComparison.Ordinal)||clock.Elapsed.TotalSeconds>90)return false;
        string first=diagnostic;
        bool ready=TryAdaptivePlotCore(work,modelId,calibrationLayer,graphic,all,file,false,clock,out diagnostic);
        diagnostic="fast path: "+first+"; verified legacy path: "+diagnostic;
        return ready;
    }
    static bool TryAdaptivePlotCore(Document work,ObjectId modelId,ObjectId calibrationLayer,GraphicItem graphic,
        Dictionary<ObjectId,bool> all,string file,bool fast,System.Diagnostics.Stopwatch clock,out string diagnostic){
        diagnostic="adaptive plot not required";var db=work.Database;
        int plotCalls=0,combined=0,misses=0;''')
a=s.index('                        using(var tr=db.TransactionManager.StartTransaction()){')
b=s.index('                        using(var image=new Bitmap(crop)){',a)
prior=s[a:b]
assert 'CropGraphic(raw,crop,bounds,p0,p1,p2,s,cal,true);' in prior
s=s[:a]+r'''                        bool done=false;
                        if(fast&&misses<2){
                            try{
                                using(var tr=db.TransactionManager.StartTransaction()){
                                    IsolateGraphic(tr,all,graphic);
                                    var model=(BlockTableRecord)tr.GetObject(modelId,OpenMode.ForWrite);
                                    marks.Add(AddMark(db,tr,model,calibrationLayer,p0,s,255,0,255));
                                    marks.Add(AddMark(db,tr,model,calibrationLayer,p1,s,0,255,255));
                                    marks.Add(AddMark(db,tr,model,calibrationLayer,p2,s,255,255,0));
                                    var order=(DrawOrderTable)tr.GetObject(model.DrawOrderTableId,OpenMode.ForWrite);
                                    order.MoveToTop(new ObjectIdCollection(marks.ToArray()));
                                    tr.Commit();
                                }
                                work.Editor.Regen();plotCalls++;RenderGraphic(work,modelId,raw,p0,p1,p2,s);
                                CropGraphic(raw,crop,bounds,p0,p1,p2,s,null,true);
                                using(var check=new Bitmap(crop))done=AdaptiveImageTiles.MatchesReferenceRegion(check,tile.Area,reference);
                                if(done)combined++;
                            }catch(System.Exception){done=false;}
                            if(!done){
                                misses++;
                                // Failed combined marks must not leak into the verified fallback.
                                using(var tr=db.TransactionManager.StartTransaction()){
                                    foreach(var id in marks)if(!id.IsNull&&id.IsValid&&!id.IsErased)tr.GetObject(id,OpenMode.ForWrite).Erase();
                                    tr.Commit();
                                }
                                marks.Clear();DeleteWorkFile(raw);DeleteWorkFile(raw+".png");DeleteWorkFile(crop);
                            }
                        }
                        if(!done){
'''+prior.replace('work.Editor.Regen();RenderGraphic(work,modelId,cal','work.Editor.Regen();plotCalls++;RenderGraphic(work,modelId,cal').replace('work.Editor.Regen();RenderGraphic(work,modelId,raw','work.Editor.Regen();plotCalls++;RenderGraphic(work,modelId,raw')+r'''                        }
'''+s[b:]
s=s.replace('        var clock=System.Diagnostics.Stopwatch.StartNew();\n        try{','        try{')
s=s.replace('foreach(var id in marks)if(!id.IsErased)tr.GetObject(id,OpenMode.ForWrite).Erase();','foreach(var id in marks)if(!id.IsNull&&id.IsValid&&!id.IsErased)tr.GetObject(id,OpenMode.ForWrite).Erase();')
s=s.replace('if(mosaic==null)return false;','if(mosaic==null){diagnostic=(combined>0?"retry separated: ":"")+diagnostic+"; plot calls="+plotCalls+"; combined="+combined+"; elapsed="+clock.Elapsed.TotalSeconds.ToString("F1")+"s";return false;}')
s=s.replace('File.Replace(stage,file,null);return true;','File.Replace(stage,file,null);diagnostic+="; plot calls="+plotCalls+"; combined="+combined+"; elapsed="+clock.Elapsed.TotalSeconds.ToString("F1")+"s";return true;')
p.write_text(s,encoding="utf-8")
# Persist coarse stage timings in the original document's F2 and manifest.
edit("src/RevitPack.cs",[
('var hatchReport=new RevitHatchReport();','var performanceClock=System.Diagnostics.Stopwatch.StartNew();double hatchSeconds=0,imageSeconds=0;var hatchReport=new RevitHatchReport();'),
('int i=0;\n                    foreach(var graphic in graphics) {','int i=0;long imageStart=performanceClock.ElapsedMilliseconds;\n                    foreach(var graphic in graphics) {'),
('stage="Revit hatch fidelity";\n                hatchReport=RevitHatchFidelity.Apply(db,modelId);',
'''stage="Revit hatch fidelity";
                long hatchStart=performanceClock.ElapsedMilliseconds;
                hatchReport=RevitHatchFidelity.Apply(db,modelId);
                hatchSeconds=(performanceClock.ElapsedMilliseconds-hatchStart)/1000.0;'''),
('new XAttribute("hatchConverted",hatchReport.Converted),','new XAttribute("packElapsedBeforePublishSeconds",performanceClock.Elapsed.TotalSeconds),new XAttribute("hatchSeconds",hatchSeconds),new XAttribute("imageSeconds",imageSeconds),new XAttribute("hatchConverted",hatchReport.Converted),'),
('return hatchReport.Summary+',r'return "Pack performance: total="+performanceClock.Elapsed.TotalSeconds.ToString("F1")+"s; images="+imageSeconds.ToString("F1")+"s; hatch="+hatchSeconds.ToString("F1")+"s\n"+hatchReport.Summary+')
])
# Image timer must be closed in the same lexical scope as imageStart, before
# the V1.14.9 split into graphics and remove branches.
p=root/"src/RevitPack.cs";s=p.read_text(encoding="utf-8-sig")
needle='                }\n                if(remove.Count>0){'
assert s.count(needle)==1
s=s.replace(needle,'                    imageSeconds=(performanceClock.ElapsedMilliseconds-imageStart)/1000.0;\n'+needle)
p.write_text(s,encoding="utf-8")
edit("src/ReleaseDiagnostics.cs",[
('var hatch=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Hatch fidelity:",StringComparison.Ordinal));','var hatch=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Hatch fidelity:",StringComparison.Ordinal));\n            var timing=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Pack performance:",StringComparison.Ordinal));'),
('+(hatch==null?"":"\\n"+hatch)+"\\nFull diagnostics: F2.";','+(hatch==null?"":"\\n"+hatch)+(timing==null?"":"\\n"+timing)+"\\nFull diagnostics: F2.";')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/BatchOrderPolicy.cs" Link="BatchOrderPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();',r'''        TestImportPreferences();
        var batchOrder=BatchOrderPolicy.InsertBelow(new[]{1,2,3,4,5,6},new System.Collections.Generic.Dictionary<int,int>{{2,5},{4,6}});
        Check(batchOrder.SequenceEqual(new[]{1,5,2,3,6,4}),"batch draw order retains original occlusion");
        var many=Enumerable.Range(0,20000).ToArray();
        var additions=Enumerable.Range(0,10000).ToDictionary(i=>i,i=>i+10000);
        var ordered=BatchOrderPolicy.InsertBelow(many,additions);
        Check(ordered.Length==20000&&ordered[0]==10000&&ordered[1]==0&&ordered[19998]==19999&&ordered[19999]==9999,"10000 glyph batch order");
        using(var full=new System.Drawing.Bitmap(300,200)){
            using(var g=System.Drawing.Graphics.FromImage(full)){
                g.Clear(System.Drawing.Color.White);g.FillRectangle(System.Drawing.Brushes.Blue,0,0,150,100);g.FillRectangle(System.Drawing.Brushes.Orange,150,100,150,100);
            }
            var area=new System.Drawing.RectangleF(0,0,.5f,.5f);
            using(var tile=full.Clone(new System.Drawing.Rectangle(0,0,150,100),System.Drawing.Imaging.PixelFormat.Format24bppRgb)){
                Check(AdaptiveImageTiles.MatchesReferenceRegion(tile,area,full),"fast tile correct region");
                using(var g=System.Drawing.Graphics.FromImage(tile))g.Clear(System.Drawing.Color.Magenta);
                Check(!AdaptiveImageTiles.MatchesReferenceRegion(tile,area,full),"fast tile incorrect content rejected");
            }
        }
''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.3" in s;p.write_text(s.replace("1.15.3","1.15.4"),encoding="utf-8")
print("Applied V1.15.4: batch glyph draw order, verified single-pass tile plotting, timing telemetry.")
