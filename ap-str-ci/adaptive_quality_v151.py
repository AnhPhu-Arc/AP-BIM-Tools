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

# Diagnose actual OLE binary extraction; no proprietary bytes are logged.
write("src/OlePayloadReader.cs",r'''using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
namespace AP.Str.XClip {
internal static class OlePayloadReader {
    internal const int Max=64*1024*1024;
    internal static Dictionary<string,byte[]> Read(TextReader reader,out string diagnostic){
        var result=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var notes=new List<string>();long total=0;int entities=0,failed=0;
        string handle=null;bool ole=false,subclass=false,invalid=false,foundSubclass=false;int declared=-1;
        using(var bytes=new MemoryStream()){
            Action finish=()=>{
                if(!ole)return;
                entities++;
                if(!invalid&&!string.IsNullOrEmpty(handle)&&bytes.Length>0&&total+bytes.Length<=2L*Max&&
                   (declared<0||declared==bytes.Length)){
                    if(!result.ContainsKey(handle)){result.Add(handle,bytes.ToArray());total+=bytes.Length;}
                }else failed++;
                if(notes.Count<32)notes.Add((handle??"?")+": "+bytes.Length+" bytes; declared="+declared+"; subclass="+foundSubclass+(invalid?" invalid":""));
            };
            string line,value;
            while((line=reader.ReadLine())!=null){
                value=reader.ReadLine();if(value==null)throw new InvalidDataException("Truncated DXF group.");
                if(!int.TryParse(line.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int code))
                    throw new InvalidDataException("Invalid DXF group code.");
                value=value.Trim();
                if(code==0){
                    finish();ole=value.Equals("OLE2FRAME",StringComparison.OrdinalIgnoreCase)||value.Equals("OLEFRAME",StringComparison.OrdinalIgnoreCase);
                    handle=null;invalid=false;subclass=false;foundSubclass=false;declared=-1;bytes.SetLength(0);continue;
                }
                if(!ole)continue;
                if(code==5){handle=value;continue;}
                if(code==100){
                    subclass=value.IndexOf("Ole",StringComparison.OrdinalIgnoreCase)>=0;
                    if(subclass&&!foundSubclass){bytes.SetLength(0);declared=-1;invalid=false;foundSubclass=true;}
                    continue;
                }
                if(foundSubclass&&!subclass)continue;
                if(code==90&&subclass){if(!int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out declared)||declared<0||declared>Max)invalid=true;continue;}
                if(code!=310||invalid)continue;
                if(value.Length%2!=0||value.Length>8192||bytes.Length+value.Length/2>Max){invalid=true;continue;}
                for(int i=0;i<value.Length;i+=2){if(!byte.TryParse(value.Substring(i,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out byte b)){invalid=true;break;}bytes.WriteByte(b);}
            }
            finish();
        }
        diagnostic="DXF OLE entities="+entities+"; valid payloads="+result.Count+"; rejected="+failed+"; "+string.Join(" | ",notes);
        return result;
    }
}
}
''')
write("src/NativeBitmapReader.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
namespace AP.Str.XClip {
internal static partial class NativeBitmap {
    internal static Dictionary<string,byte[]> ReadOlePayloads(Database db,bool needed){
        string diagnostic;return ReadOlePayloads(db,needed,out diagnostic);
    }
    internal static Dictionary<string,byte[]> ReadOlePayloads(Database db,bool needed,out string diagnostic){
        diagnostic="No OLE extraction required.";
        if(!needed)return new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        string temp=Path.Combine(Path.GetTempPath(),"APX_BITMAP_"+Guid.NewGuid().ToString("N")+".dxf");
        try{
            db.DxfOut(temp,16,DwgVersion.Current);
            using(var reader=new StreamReader(temp))return OlePayloadReader.Read(reader,out diagnostic);
        }catch(System.Exception ex){
            diagnostic="Native DXF OLE extraction failed: "+ex.GetType().Name+": "+ex.Message;
            return new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        }finally{try{File.Delete(temp);}catch{}}
    }
}
}
''')
# Recognize unprefixed packed DIB records inside the MFC OLE serialization,
# rather than requiring an exact preceding size. Same image-content checks
# still apply; no raw preview is accepted on dimensions alone.
edit("src/NativeBitmap.cs",[
('            if(d==null&&b[i]==81&&i<=b.Length-80&&I32(b,i)==81) {',
'''            if(d==null&&(b[i]==40||b[i]==52||b[i]==56||b[i]==108||b[i]==124)){
                int at=PackedDibBits(b,i);
                if(at>=i+40){
                    var candidate=ParseDib(b,i,at,b.Length-at,aspect);
                    if(candidate!=null){
                        long size=(long)candidate.Stride*candidate.Height;
                        int imageSize=I32(b,i+20);
                        if(imageSize==size||imageSize==0)d=candidate;
                    }
                }
            }
            if(d==null&&b[i]==81&&i<=b.Length-80&&I32(b,i)==81) {''')
])
edit("src/OleCompoundStreams.cs",[
('Math.Min(payload.Length-512,65536)','Math.Min(payload.Length-512,1024*1024)')
])
# Always consider raw payload bitmaps if the compound reader exposes none or
# cannot yield verified candidates. Keep cached bitmap provenance distinct.
edit("src/ImageQualityRecovery.cs",[
('if(native.Count==0)native.Add(Tuple.Create(payload,"embedded-bitmap-verified"));',
 'if(streams.Count==0)native.Add(Tuple.Create(payload,"embedded-bitmap-verified"));'),
('double bestScore=double.PositiveInfinity;bool ambiguous=false;',
 'double bestScore=double.PositiveInfinity;bool ambiguous=false;var dimensions=new List<string>();'),
('if(++candidates>128)break;',
 'if(++candidates>128)break;if(dimensions.Count<16)dimensions.Add(dib.Width+"x"+dib.Height+" "+dib.Depth+"bpp");'),
('diagnostic="bitmap candidates="+candidates+"; matched="+matched+(ambiguous?"; ambiguous content":"");',
 'diagnostic="bitmap candidates="+candidates+"; matched="+matched+"; streams="+string.Join(",",OleCompoundStreams.Read(payload,true).Take(16).Select(x=>x.Name.Replace("\\u0002","")+"="+x.Data.Length))+"; dimensions="+string.Join(",",dimensions)+(ambiguous?"; ambiguous content":"");')
])
# Bounded tile composition: each tile is independently plotted and calibrated;
# common overlaps and the previous full-frame plot must agree.
write("src/AdaptiveImageTiles.cs",r'''using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
namespace AP.Str.XClip {
internal static class AdaptiveImageTiles {
    internal sealed class Tile{
        internal int X,Y;internal RectangleF Core,Area;
        internal Bitmap Image;
    }
    internal static int Grid(int w,int h){
        if(w<32||h<32||Math.Max(w,h)>=3072)return 1;
        return Math.Min(3,Math.Max(2,(int)Math.Ceiling(4096.0/Math.Max(w,h))));
    }
    internal static List<Tile> Plan(int n){
        var tiles=new List<Tile>();
        if(n<2||n>3)throw new ArgumentOutOfRangeException(nameof(n));
        float pad=.08f/n;
        for(int y=0;y<n;y++)for(int x=0;x<n;x++){
            var core=RectangleF.FromLTRB((float)x/n,(float)y/n,(float)(x+1)/n,(float)(y+1)/n);
            var area=RectangleF.FromLTRB(Math.Max(0,core.Left-pad),Math.Max(0,core.Top-pad),Math.Min(1,core.Right+pad),Math.Min(1,core.Bottom+pad));
            tiles.Add(new Tile{X=x,Y=y,Core=core,Area=area});
        }
        return tiles;
    }
    static RectangleF Source(Tile t,RectangleF area){
        return RectangleF.FromLTRB((area.Left-t.Area.Left)/t.Area.Width*t.Image.Width,(area.Top-t.Area.Top)/t.Area.Height*t.Image.Height,
            (area.Right-t.Area.Left)/t.Area.Width*t.Image.Width,(area.Bottom-t.Area.Top)/t.Area.Height*t.Image.Height);
    }
    static Bitmap Sample(Tile t,RectangleF area,int w,int h){
        var bmp=new Bitmap(w,h,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(bmp)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(t.Image,new RectangleF(0,0,w,h),Source(t,area),GraphicsUnit.Pixel);
        }
        return bmp;
    }
    internal static bool Agree(Bitmap a,Bitmap b,double meanLimit=23,double severeLimit=.15){
        if(a.Width!=b.Width||a.Height!=b.Height)return false;
        double sum=0;int severe=0,n=0;
        int step=Math.Max(1,Math.Max(a.Width,a.Height)/96);
        for(int y=0;y<a.Height;y+=step)for(int x=0;x<a.Width;x+=step){
            var p=a.GetPixel(x,y);var q=b.GetPixel(x,y);
            double d=(Math.Abs(p.R-q.R)+Math.Abs(p.G-q.G)+Math.Abs(p.B-q.B))/3.0;
            sum+=d;if(d>55)severe++;n++;
        }
        return n>0&&sum/n<=meanLimit&&severe<=n*severeLimit;
    }
    internal static Bitmap Compose(List<Tile> tiles,Bitmap reference,out string diagnostic){
        diagnostic="tile verification not completed";
        if(tiles.Count<4||tiles.Any(t=>t.Image==null))return null;
        foreach(var a in tiles)foreach(var b in tiles.Where(t=>(t.X==a.X+1&&t.Y==a.Y)||(t.Y==a.Y+1&&t.X==a.X))){
            var common=RectangleF.Intersect(a.Area,b.Area);
            if(common.Width<=0||common.Height<=0){diagnostic="tile overlap missing";return null;}
            using(var p=Sample(a,common,96,96))using(var q=Sample(b,common,96,96))
                if(!Agree(p,q)){diagnostic="tile overlap content mismatch "+a.X+","+a.Y+" / "+b.X+","+b.Y;return null;}
        }
        double w=tiles.Min(t=>t.Image.Width/(double)t.Area.Width),h=tiles.Min(t=>t.Image.Height/(double)t.Area.Height);
        double scale=Math.Min(1,Math.Min(8192/Math.Max(w,h),Math.Sqrt(32000000/(w*h))));
        int width=(int)Math.Floor(w*scale*.995),height=(int)Math.Floor(h*scale*.995);
        if(width<reference.Width*1.25||height<reference.Height*1.25){diagnostic="tile output does not materially increase native sampling";return null;}
        if(Math.Abs((double)width/height/((double)reference.Width/reference.Height)-1)>.025){diagnostic="tile aspect disagreement";return null;}
        var mosaic=new Bitmap(width,height,PixelFormat.Format24bppRgb);
        try{
            using(var g=Graphics.FromImage(mosaic)){
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.Half;
                foreach(var t in tiles){
                    int x=(int)Math.Round(t.Core.Left*width),y=(int)Math.Round(t.Core.Top*height);
                    int right=(int)Math.Round(t.Core.Right*width),bottom=(int)Math.Round(t.Core.Bottom*height);
                    g.DrawImage(t.Image,new RectangleF(x,y,right-x,bottom-y),Source(t,t.Core),GraphicsUnit.Pixel);
                }
            }
            using(var small=new Bitmap(128,128,PixelFormat.Format24bppRgb))
            using(var old=new Bitmap(128,128,PixelFormat.Format24bppRgb)){
                using(var g=Graphics.FromImage(small))g.DrawImage(mosaic,new Rectangle(0,0,128,128));
                using(var g=Graphics.FromImage(old))g.DrawImage(reference,new Rectangle(0,0,128,128));
                if(!Agree(small,old,16,.10)){diagnostic="assembled tiles do not match full-frame plot";mosaic.Dispose();return null;}
            }
            diagnostic="verified "+tiles.Count+" tiles; "+width+"x"+height+"; native overlap and full-frame checks passed";
            return mosaic;
        }catch{mosaic.Dispose();throw;}
    }
}
}
''')
write("src/AdaptiveNativePlot.cs",r'''using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
namespace AP.Str.XClip {
public partial class Entry {
    static bool TryAdaptivePlot(Document work,ObjectId modelId,ObjectId calibrationLayer,GraphicItem graphic,
        Dictionary<ObjectId,bool> all,string file,out string diagnostic){
        diagnostic="adaptive plot not required";var db=work.Database;
        var tiles=new List<AdaptiveImageTiles.Tile>();
        string stage=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        var clock=System.Diagnostics.Stopwatch.StartNew();
        try{
            using(var reference=new Bitmap(file)){
                int n=AdaptiveImageTiles.Grid(reference.Width,reference.Height);
                if(n==1)return false;
                tiles=AdaptiveImageTiles.Plan(n);long storedPixels=0;
                var b=graphic.Bounds;double w=b.MaxPoint.X-b.MinPoint.X,h=b.MaxPoint.Y-b.MinPoint.Y;
                foreach(var tile in tiles){
                    // Budget is checked between native plot calls (not an unsafe cancellation).
                    if(clock.Elapsed.TotalSeconds>90)throw new TimeoutException("Adaptive tile budget exceeded.");
                    var r=tile.Area;
                    var bounds=new Extents3d(new Point3d(b.MinPoint.X+r.Left*w,b.MaxPoint.Y-r.Bottom*h,b.MinPoint.Z),
                                             new Point3d(b.MinPoint.X+r.Right*w,b.MaxPoint.Y-r.Top*h,b.MaxPoint.Z));
                    double shortSide=Math.Min(bounds.MaxPoint.X-bounds.MinPoint.X,bounds.MaxPoint.Y-bounds.MinPoint.Y);
                    double d=shortSide*.1,s=shortSide*.025;
                    var p0=new Point3d(bounds.MinPoint.X-d,bounds.MinPoint.Y-d,0);
                    var p1=new Point3d(bounds.MaxPoint.X+d,bounds.MinPoint.Y-d,0);
                    var p2=new Point3d(bounds.MinPoint.X-d,bounds.MaxPoint.Y+d,0);
                    var marks=new List<ObjectId>();
                    string token=Guid.NewGuid().ToString("N");
                    string cal=Path.Combine(Path.GetTempPath(),"APX_C_"+token+".png"),raw=Path.Combine(Path.GetTempPath(),"APX_T_"+token+".png"),crop=Path.Combine(Path.GetTempPath(),"APX_R_"+token+".png");
                    try{
                        using(var tr=db.TransactionManager.StartTransaction()){
                            foreach(var item in all){
                                if(item.Key.IsErased)continue;
                                var e=(Entity)tr.GetObject(item.Key,OpenMode.ForRead);
                                if(e.Visible)((Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true)).Visible=false;
                            }
                            var model=(BlockTableRecord)tr.GetObject(modelId,OpenMode.ForWrite);
                            marks.Add(AddMark(db,tr,model,calibrationLayer,p0,s,255,0,255));
                            marks.Add(AddMark(db,tr,model,calibrationLayer,p1,s,0,255,255));
                            marks.Add(AddMark(db,tr,model,calibrationLayer,p2,s,255,255,0));
                            tr.Commit();
                        }
                        work.Editor.Regen();RenderGraphic(work,modelId,cal,p0,p1,p2,s);
                        using(var tr=db.TransactionManager.StartTransaction()){
                            foreach(var id in marks)((Entity)tr.GetObject(id,OpenMode.ForWrite)).Visible=false;
                            IsolateGraphic(tr,all,graphic);tr.Commit();
                        }
                        work.Editor.Regen();RenderGraphic(work,modelId,raw,p0,p1,p2,s);
                        CropGraphic(raw,crop,bounds,p0,p1,p2,s,cal,true);
                        using(var image=new Bitmap(crop)){
                            storedPixels+=(long)image.Width*image.Height;
                            if(storedPixels>48000000)throw new InvalidOperationException("Adaptive tile memory budget exceeded.");
                            tile.Image=new Bitmap(image);
                        }
                    }finally{
                        using(var tr=db.TransactionManager.StartTransaction()){
                            foreach(var id in marks)if(!id.IsErased)tr.GetObject(id,OpenMode.ForWrite).Erase();
                            IsolateGraphic(tr,all,graphic);tr.Commit();
                        }
                        foreach(var path in new[]{cal,raw,crop}){DeleteWorkFile(path);DeleteWorkFile(path+".png");}
                    }
                }
                using(var mosaic=AdaptiveImageTiles.Compose(tiles,reference,out diagnostic)){
                    if(mosaic==null)return false;
                    mosaic.Save(stage,ImageFormat.Png);
                    using(var check=new Bitmap(stage))if(check.Width!=mosaic.Width||check.Height!=mosaic.Height||!AdaptiveImageTiles.Agree(check,mosaic,0,0))throw new IOException("Tile PNG roundtrip verification failed.");
                }
            }
            File.Replace(stage,file,null);return true;
        }catch(System.Exception ex){diagnostic="adaptive plot retained previous full image: "+ex.GetType().Name+": "+ex.Message;return false;}
        finally{foreach(var tile in tiles)tile.Image?.Dispose();DeleteWorkFile(stage);}
    }
}
}
''')
# Keep the known-good one-pass crop path identical, adding only an optional
# calibration-only plot and uniform tile support.
edit("src/RevitPack.cs",[
('static void RenderGraphic(Document doc,ObjectId modelId,string file,Point3d p0,Point3d p1,Point3d p2,double s) {','static void RenderGraphic(Document doc,ObjectId modelId,string file,Point3d p0,Point3d p1,Point3d p2,double s,Action<string> trace=null) {'),
('RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,true);','RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,true,trace);'),
('RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,false);','RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,false,trace);'),
('double s,bool high) {','double s,bool high,Action<string> trace) {'),
('v.SetCanonicalMediaName(settings,choice);','trace?.Invoke("PNG media "+choice+"; available="+string.Join(",",media.Take(32)));v.SetCanonicalMediaName(settings,choice);'),
('var olePayloads=NativeBitmap.ReadOlePayloads(db,graphics.Any(g=>g.Kind=="Ole2Frame"));',
 'var olePayloads=NativeBitmap.ReadOlePayloads(db,graphics.Any(g=>g.Kind=="Ole2Frame"),out string payloadDiagnostic);'),
('string quality="plot-high-graphics";','string quality="plot-high-graphics",imageDiagnostic="",plotDiagnostic="";'),
('stage="render PNG";RenderGraphic(work,modelId,rawPlot,p0,p1,p2,s);','stage="render PNG";RenderGraphic(work,modelId,rawPlot,p0,p1,p2,s,value=>plotDiagnostic=value);'),
('name=Path.GetFileName(file);int pixelsX,pixelsY;','imageDiagnostic=(string.IsNullOrEmpty(plotDiagnostic)?"":plotDiagnostic+"; ")+imageDiagnostic;name=Path.GetFileName(file);int pixelsX,pixelsY;'),
('if(NativeBitmap.TryOriginalEncoded(payload,catalog,file,w/h,out originalPath,out originalQuality,out originalDiagnostic)) {file=originalPath;quality=originalQuality;}',
 'if(NativeBitmap.TryOriginalEncoded(payload,catalog,file,w/h,out originalPath,out originalQuality,out originalDiagnostic)) {file=originalPath;quality=originalQuality;imageDiagnostic=originalDiagnostic;}'),
('work.Editor.WriteMessage("\\nAPX image "+graphic.Route+": "+quality+"; payload bytes="+(payload==null?0:payload.Length)+"; "+originalDiagnostic+"; "+bitmapDiagnostic);',
 'imageDiagnostic=originalDiagnostic+"; "+bitmapDiagnostic;'),
('using(var tr=db.TransactionManager.StartTransaction()) {foreach(var id in marks)tr.GetObject(id,OpenMode.ForWrite).Erase();tr.Commit();}\n                        }',
'''using(var tr=db.TransactionManager.StartTransaction()) {foreach(var id in marks)tr.GetObject(id,OpenMode.ForWrite).Erase();tr.Commit();}
                        if(quality=="plot-high-graphics"&&graphic.Kind=="Ole2Frame"){
                            if(TryAdaptivePlot(work,modelId,calibrationLayer,graphic,all,file,out string tileDiagnostic))quality="plot-adaptive-tiles";
                            imageDiagnostic+="; "+tileDiagnostic;
                        }
                        }'''),
('new XAttribute("qualityTier",quality.StartsWith("plot",StringComparison.Ordinal)?',
 'new XAttribute("qualityDiagnostic",(imageDiagnostic.Length>1500?imageDiagnostic.Substring(0,1500):imageDiagnostic)),new XAttribute("qualityTier",quality.StartsWith("plot",StringComparison.Ordinal)?'),
('new XAttribute("count",rows.Count),new XElement("layers",layerRows),rows)',
 'new XAttribute("count",rows.Count),new XAttribute("olePayloadDiagnostic",payloadDiagnosticForReport),new XElement("layers",layerRows),rows)'),
('string stage="create snapshot";','string payloadDiagnosticForReport="No OLE payload required.";string stage="create snapshot";'),
('out string payloadDiagnostic);','out string payloadDiagnostic);payloadDiagnosticForReport=payloadDiagnostic;'),
('return (fallbackCount>0?', 'return "APX OLE diagnostics: "+payloadDiagnosticForReport+"\\n"+(fallbackCount>0?'),
('(string)r.Attribute("pixelsY")))','(string)r.Attribute("pixelsY")+"; "+(string)r.Attribute("qualityDiagnostic")))'),
('static void CropGraphic(string raw,string dest,Extents3d x,Point3d p0,Point3d p1,Point3d p2,double s) {','static void CropGraphic(string raw,string dest,Extents3d x,Point3d p0,Point3d p1,Point3d p2,double s,string calibration=null,bool allowUniform=false) {'),
('var pixels=new Pixels(bmp);var a=FindMark','using(var cal=calibration==null?null:new Bitmap(calibration)){\n            if(cal!=null&&(cal.Width!=bmp.Width||cal.Height!=bmp.Height))throw new InvalidOperationException("Calibration and content plot media differ.");\n            var pixels=new Pixels(cal??bmp);var a=FindMark'),
('if(!varied)throw new InvalidOperationException("Rendered picture is blank/uniform; verify native OLE rendering.");crop.Save(dest,ImageFormat.Png);\n            }',
 'if(!varied&&!allowUniform)throw new InvalidOperationException("Rendered picture is blank/uniform; verify native OLE rendering.");crop.Save(dest,ImageFormat.Png);\n            }\n            }')
])
# Use concise dialog on successful pack. Full details remain in original
# AutoCAD command history and manifest, not only the disposable document.
edit("src/ReleaseDiagnostics.cs",[
('string message=(ready?"REVIT PACK READY":"REVIT PACK FAILED - saved DWG is preserved.")+"\\nDWG: "+(path??"(none)")+"\\n\\n"+(detail??"");',
'''string display=detail??"";
        if(ready){
            var lines=display.Split(new[]{'\\r','\\n'},StringSplitOptions.RemoveEmptyEntries);
            var images=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(lines,l=>l.StartsWith("Image ",StringComparison.Ordinal)));
            var summary=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("REVIT PACK READY:",StringComparison.Ordinal));
            var warning=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("WARNING: ",StringComparison.Ordinal)&&l.IndexOf("original file quality",StringComparison.OrdinalIgnoreCase)>=0);
            var shortImages=System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(images,8),l=>l.Split(';')[0]);
            display=(summary??"Package verified.")+"\\n"+string.Join("\\n",shortImages)+(images.Length>8?"\\n...":"")+(warning==null?"":"\\nImage source quality not fully verified.")+"\\nFull diagnostics: F2.";
        }
        string message=(ready?"REVIT PACK READY":"REVIT PACK FAILED - saved DWG is preserved.")+"\\nDWG: "+(path??"(none)")+"\\n\\n"+display;''')
])
edit("src/GraphicAssets.cs",[
('No OLE-to-raster conversion in this release.','Use Revit Pack to create separate embedded image assets.')
])
# The new quality flag must still be treated as a render fallback.
edit("src/RevitPack.cs",[
('(string)r.Attribute("quality")=="plot-high-graphics"','((string)r.Attribute("quality")).StartsWith("plot",StringComparison.Ordinal)')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/OlePayloadReader.cs" Link="OlePayloadReader.cs"/><Compile Include="../src/AdaptiveImageTiles.cs" Link="AdaptiveImageTiles.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();','        TestImportPreferences();\n        TestAdaptiveImageQuality();'),
('    static void TestImportPreferences()',r'''    static void TestAdaptiveImageQuality(){
        string dxf="0\nOLE2FRAME\n5\nB3C\n100\nAcDbEntity\n310\nFFFF\n100\nAcDbOle2Frame\n90\n4\n310\n1122\n310\n3344\n0\nEOF\n";
        var payload=AP.Str.XClip.OlePayloadReader.Read(new StringReader(dxf),out string diagnostic);
        Check(payload.Count==1&&payload["B3C"].SequenceEqual(new byte[]{0x11,0x22,0x33,0x44}),"OLE subclass exact payload");
        Check(AP.Str.XClip.OlePayloadReader.Read(new StringReader(dxf.Replace("90\n4","90\n5")),out diagnostic).Count==0,"declared payload mismatch rejected");
        Check(AP.Str.XClip.AdaptiveImageTiles.Grid(970,1308)==3&&AP.Str.XClip.AdaptiveImageTiles.Grid(4096,3038)==1,"adaptive tile budget");
        var tiles=AP.Str.XClip.AdaptiveImageTiles.Plan(3);
        try{
            using(var original=new System.Drawing.Bitmap(1200,900)){
                using(var g=System.Drawing.Graphics.FromImage(original)){
                    g.Clear(System.Drawing.Color.White);g.FillRectangle(System.Drawing.Brushes.Blue,50,50,800,200);
                    g.FillRectangle(System.Drawing.Brushes.Orange,200,400,800,350);
                    g.DrawLine(System.Drawing.Pens.Black,0,0,1199,899);
                }
                using(var reference=new System.Drawing.Bitmap(original,400,300)){
                    foreach(var t in tiles){
                        var a=t.Area;var rect=System.Drawing.Rectangle.FromLTRB((int)Math.Round(a.Left*1200),(int)Math.Round(a.Top*900),(int)Math.Round(a.Right*1200),(int)Math.Round(a.Bottom*900));
                        t.Image=original.Clone(rect,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    }
                    using(var mosaic=AP.Str.XClip.AdaptiveImageTiles.Compose(tiles,reference,out diagnostic))
                        Check(mosaic!=null&&mosaic.Width>1100&&mosaic.Height>800,"adaptive tile verified mosaic: "+diagnostic);
                    using(var g=System.Drawing.Graphics.FromImage(tiles[0].Image))g.Clear(System.Drawing.Color.Magenta);
                    using(var bad=AP.Str.XClip.AdaptiveImageTiles.Compose(tiles,reference,out diagnostic))Check(bad==null,"wrong content tile rejected");
                }
            }
        }finally{foreach(var t in tiles)t.Image?.Dispose();}
    }
    static void TestImportPreferences()''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.0" in s;p.write_text(s.replace("1.15.0","1.15.1"),encoding="utf-8")
print("Applied V1.15.1: verified adaptive native plots, OLE DXF diagnostics, unprefixed DIB recovery, concise result.")
