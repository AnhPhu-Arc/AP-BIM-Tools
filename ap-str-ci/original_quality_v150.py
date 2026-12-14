from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:150],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")

# Retain old native-stream policy for original encoded files. Read cached
# presentation streams separately, with accurate provenance.
edit("src/OleCompoundStreams.cs",[
('internal static List<Item> Read(byte[] payload) {','internal static List<Item> Read(byte[] payload,bool includePresentation=false) {'),
('new Reader(payload,p).Read()','new Reader(payload,p).Read(includePresentation)'),
('internal List<Item> Read(){','internal List<Item> Read(bool includePresentation){'),
('||name.StartsWith("\\u0002OlePres",StringComparison.OrdinalIgnoreCase))continue;','||(!includePresentation&&name.StartsWith("\\u0002OlePres",StringComparison.OrdinalIgnoreCase)))continue;')
])
# Directly decode bounded uncompressed indexed and true color DIBs.
edit("src/NativeBitmap.cs",[
('internal int Bits,Width,Height,Depth,Stride;internal bool TopDown;','internal int Bits,Width,Height,Depth,Stride,Palette,Colors;internal bool TopDown;'),
('(depth!=24&&depth!=32)','(depth!=1&&depth!=4&&depth!=8&&depth!=24&&depth!=32)'),
('long stride=((long)w*depth+31)/32*4,size=stride*Math.Abs(h);','''int colors=I32(b,header+32);
        if(depth<=8){if(colors==0)colors=1<<depth;if(colors<1||colors>(1<<depth)||bits-header-n<colors*4)return null;}
        else{if(colors<0||colors>256||bits-header-n<colors*4)return null;}
        long stride=((long)w*depth+31)/32*4,size=stride*Math.Abs(h);'''),
('Stride=(int)stride,TopDown=h<0','Stride=(int)stride,TopDown=h<0,Palette=header+n,Colors=colors'),
('else for(int x=0;x<d.Width;x++){int p=source+x*4,q=x*3;row[q]=data[p];row[q+1]=data[p+1];row[q+2]=data[p+2];}','''else if(d.Depth==32)for(int x=0;x<d.Width;x++){int p=source+x*4,q=x*3;row[q]=data[p];row[q+1]=data[p+1];row[q+2]=data[p+2];}
                else for(int x=0;x<d.Width;x++){
                    int index=d.Depth==8?data[source+x]:d.Depth==4?(data[source+x/2]>>(x%2==0?4:0))&15:(data[source+x/8]>>(7-x%8))&1;
                    if(index>=d.Colors)throw new InvalidDataException("DIB palette index outside table.");
                    int p=d.Palette+index*4,q=x*3;row[q]=data[p];row[q+1]=data[p+1];row[q+2]=data[p+2];
                }'''),
('int header=HeaderSize(b,0);if(header>0&&I32(b,32)==0){var raw=ParseDib(b,0,header,b.Length-header,aspect);','int header=HeaderSize(b,0);int start=PackedDibBits(b,0);if(header>0&&start>=header){var raw=ParseDib(b,0,start,b.Length-start,aspect);'),
('(long)raw.Stride*raw.Height==b.Length-header','(long)raw.Stride*raw.Height==b.Length-start'),
('if(n!=0&&I32(b,i+32)==0&&length>=n&&length<=b.Length-i){d=ParseDib(b,i,i+n,length-n,aspect);if(d!=null&&(long)d.Stride*d.Height!=length-n)d=null;}',
 'int at=PackedDibBits(b,i);if(n!=0&&at>=i+n&&length>=at-i&&length<=b.Length-i){d=ParseDib(b,i,at,length-(at-i),aspect);if(d!=null&&(long)d.Stride*d.Height!=length-(at-i))d=null;}'),
])
write("src/ImageQualityRecovery.cs",r'''using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
namespace AP.Str.XClip {
internal static partial class NativeBitmap {
    // Actual pixel sizes, not nominal DPI. Bound allocations before plotting.
    internal static string BestHighResolutionMedia(IEnumerable<string> names,double width,double height){
        if(width<=0||height<=0||double.IsNaN(width)||double.IsNaN(height)||double.IsInfinity(width)||double.IsInfinity(height))return null;
        string best=null;double score=0;
        foreach(string name in names){
            var m=Regex.Match(name,@"(?<w>\d+(?:\.\d+)?)\s*[_ ]*[xX]\s*[_ ]*(?<h>\d+(?:\.\d+)?)",RegexOptions.CultureInvariant);
            if(!m.Success||!double.TryParse(m.Groups["w"].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double w)||!double.TryParse(m.Groups["h"].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double h))continue;
            if(Math.Min(w,h)<256||Math.Max(w,h)<1024||Math.Max(w,h)>8192||w*h>32000000)continue;
            double fit=Math.Min(w/width,h/height);
            if(fit>score){score=fit;best=name;}
        }
        return best;
    }
    static int PackedDibBits(byte[] b,int offset){
        int h=HeaderSize(b,offset);if(h==0)return -1;
        int depth=U16(b,offset+14),colors=I32(b,offset+32);
        if(depth==1||depth==4||depth==8){if(colors==0)colors=1<<depth;if(colors<1||colors>(1<<depth))return -1;}
        else if(depth==24||depth==32){if(colors<0||colors>256)return -1;}
        else return -1;
        long start=(long)offset+h+colors*4L;
        return start<=b.Length?(int)start:-1;
    }
    // MS-OLEDS 2.3.4: fixed clipboard format header, variable target
    // device bytes, aspect/index/advf/reserved/width/height/size, data.
    // No OLE activation, clipboard use, external link resolution, or execution.
    internal static byte[] PresentationBytes(byte[] b){
        if(b==null||b.Length<40||b.Length>MaxPayload||I32(b,0)!=-1)return null;
        int format=I32(b,4),device=I32(b,8);
        if((format!=8&&format!=14&&format!=3)||device<4||device>b.Length-36)return null;
        int start=8+device;
        if(start>b.Length-28||I32(b,start)!=1)return null; // DVASPECT_CONTENT only
        int size=I32(b,start+24);start+=28;
        if(size<40||size>b.Length-start)return null;
        var result=new byte[size];Buffer.BlockCopy(b,start,result,0,size);return result;
    }
    // Native bitmap candidates across every stream are compared against the
    // SAME calibrated reference, never against a previously replaced image.
    // Keep the best matching full-frame pixels, not the first matching stream.
    internal static bool TryBestOleBitmap(byte[] payload,string plot,double aspect,out string quality,out string diagnostic){
        quality=null;diagnostic="no verified native/presentation bitmap";
        if(payload==null||payload.Length>MaxPayload)return false;
        string stage=plot+"."+Guid.NewGuid().ToString("N")+".tmp";
        Bitmap best=null;string bestKind=null;int matched=0,candidates=0;
        double bestScore=double.PositiveInfinity;bool ambiguous=false;
        try{
            using(var reference=new Bitmap(plot)){
                var streams=OleCompoundStreams.Read(payload,true);
                var native=new List<Tuple<byte[],string>>();
                foreach(var stream in streams){
                    bool pres=stream.Name.StartsWith("\u0002OlePres",StringComparison.OrdinalIgnoreCase);
                    var data=pres?PresentationBytes(stream.Data):stream.Data;
                    if(data!=null)native.Add(Tuple.Create(data,pres?"ole-presentation-bitmap-verified":"embedded-bitmap-verified"));
                }
                // Raw payload is a last resort only if no valid compound streams exist.
                if(native.Count==0)native.Add(Tuple.Create(payload,"embedded-bitmap-verified"));
                foreach(var source in native){
                    foreach(var dib in FindDibs(source.Item1,aspect)){
                        if(++candidates>128)break;
                        Bitmap candidate=null;
                        try{
                            candidate=Decode(source.Item1,dib);
                            double score=MatchScore(candidate,reference);
                            if(double.IsInfinity(score)||double.IsNaN(score))continue;
                            matched++;
                            if(best!=null){
                                // Close competing but genuinely different content is ambiguous.
                                if(Math.Abs(score-bestScore)<3&&MatchScore(candidate,best)>5){ambiguous=true;continue;}
                                long a=(long)candidate.Width*candidate.Height,b=(long)best.Width*best.Height;
                                if(score>bestScore+3||(score>=bestScore-3&&a<=b))continue;
                            }
                            best?.Dispose();best=candidate;candidate=null;bestScore=score;bestKind=source.Item2;
                        }catch(System.Exception){}finally{candidate?.Dispose();}
                    }
                    if(candidates>128)break;
                }
            }
            if(best==null||ambiguous){diagnostic="bitmap candidates="+candidates+"; matched="+matched+(ambiguous?"; ambiguous content":"");return false;}
            using(var fs=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){best.Save(fs,ImageFormat.Png);fs.Flush(true);}
            using(var check=new Bitmap(stage)){if(check.Width!=best.Width||check.Height!=best.Height||!Similar(check,best))throw new InvalidDataException("Lossless PNG verification failed.");}
            File.Replace(stage,plot,null);
            quality=bestKind;diagnostic=quality+" "+best.Width+"x"+best.Height+"; candidates="+candidates+"; matched="+matched;return true;
        }catch(System.Exception ex){diagnostic="bitmap recovery: "+ex.GetType().Name+": "+ex.Message;return false;}
        finally{best?.Dispose();try{File.Delete(stage);}catch{}}
    }
}
}
''')
# Existing encoded-recovery path remains first priority. Scan native PNG/JPEG
# candidates independently; never label cached OlePres pixels original files.
# Extend the catalog to BMP/TIFF via lossless conversion, after verified
# original bytes and before bitmap/plot fallback.
write("src/ExtraSourceRecovery.cs",r'''using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
namespace AP.Str.XClip {
internal static partial class NativeBitmap {
    internal static bool TryExtraSource(OriginalCatalog catalog,string plot,double aspect,out string diagnostic){
        diagnostic="no matching BMP/TIFF source";
        if(catalog==null)return false;
        string stage=plot+"."+Guid.NewGuid().ToString("N")+".tmp";Bitmap best=null;
        double bestScore=double.PositiveInfinity;bool ambiguous=false;string name=null;
        try{
            using(var reference=new Bitmap(plot)){
                foreach(string path in catalog.Files.Where(p=>ExtraExtension(Path.GetExtension(p)))){
                    Bitmap candidate=null;
                    try{
                        var bytes=ReadBounded(path);if(bytes==null)continue;
                        using(var ms=new MemoryStream(bytes,false))using(var image=new Bitmap(ms)){
                            if(!ValidSize(image.Width,image.Height)||Math.Abs((double)image.Width/image.Height/aspect-1)>.04||Image.IsAlphaPixelFormat(image.PixelFormat)||image.PropertyIdList.Contains(0x112)||image.FrameDimensionsList.Any(d=>image.GetFrameCount(new FrameDimension(d))!=1))continue;
                            candidate=new Bitmap(image.Width,image.Height,PixelFormat.Format24bppRgb);
                            using(var g=Graphics.FromImage(candidate))g.DrawImageUnscaled(image,0,0);
                        }
                        double score=MatchScore(candidate,reference);
                        if(double.IsInfinity(score))continue;
                        if(best!=null){
                            if(Math.Abs(score-bestScore)<3&&MatchScore(candidate,best)>5){ambiguous=true;continue;}
                            if(score>bestScore+3||(score>=bestScore-3&&(long)candidate.Width*candidate.Height<=(long)best.Width*best.Height))continue;
                        }
                        best?.Dispose();best=candidate;candidate=null;bestScore=score;name=Path.GetFileName(path);
                    }catch(System.Exception){}finally{candidate?.Dispose();}
                }
            }
            if(best==null||ambiguous)return false;
            best.Save(stage,ImageFormat.Png);
            using(var check=new Bitmap(stage))if(check.Width!=best.Width||check.Height!=best.Height||!Similar(check,best))throw new InvalidDataException("Lossless source conversion verification failed.");
            File.Replace(stage,plot,null);diagnostic="matched disk source "+name+" "+best.Width+"x"+best.Height;return true;
        }catch(System.Exception ex){diagnostic=ex.Message;return false;}
        finally{best?.Dispose();try{File.Delete(stage);}catch{}}
    }
    static bool ExtraExtension(string ext)=>new[]{".bmp",".tif",".tiff"}.Contains(ext,StringComparer.OrdinalIgnoreCase);
}
}
''')
edit("src/OriginalImageRecovery.cs",[
('Where(p=>SupportedExtension(Path.GetExtension(p)))','Where(p=>SupportedExtension(Path.GetExtension(p))||ExtraExtension(Path.GetExtension(p)))'),
('if(catalog!=null)foreach(var path in catalog.Files){','if(catalog!=null)foreach(var path in catalog.Files.Where(p=>SupportedExtension(Path.GetExtension(p)))){'),
('if(best==null&&native.Count==0){foreach(var encoded in EncodedPictures(payload))','if(best==null&&native.Count==0&&OleCompoundStreams.Read(payload,true).Count==0){foreach(var encoded in EncodedPictures(payload))')
])
p=root/"src/RevitPack.cs";s=p.read_text(encoding="utf-8-sig")
a=s.index('                                string bitmapDiagnostic="no OLE bitmap payload";')
b=s.index('                            }\n                        }',a)
assert "OleCompoundStreams.Read(payload)" in s[a:b]
s=s[:a]+r'''                                string bitmapDiagnostic,bitmapQuality,sourceDiagnostic;
                                if(NativeBitmap.TryExtraSource(catalog,file,w/h,out sourceDiagnostic)){
                                    quality="source-raster-lossless-verified";
                                    bitmapDiagnostic=sourceDiagnostic;
                                }else if(NativeBitmap.TryBestOleBitmap(payload,file,w/h,out bitmapQuality,out bitmapDiagnostic)){
                                    quality=bitmapQuality;
                                }
                                work.Editor.WriteMessage("\nAPX image "+graphic.Route+": "+quality+"; payload bytes="+(payload==null?0:payload.Length)+"; "+originalDiagnostic+"; "+bitmapDiagnostic);
'''+s[b:]
# Use larger media only when the device advertises it. Retry original
# proven plot path if a custom high resolution media cannot be rendered.
old='static void RenderGraphic(Document doc,ObjectId modelId,string file,Point3d p0,Point3d p1,Point3d p2,double s) {'
assert s.count(old)==1
s=s.replace(old,r'''static void RenderGraphic(Document doc,ObjectId modelId,string file,Point3d p0,Point3d p1,Point3d p2,double s) {
        try{RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,true);}
        catch(SysException ex){
            DeleteWorkFile(file);DeleteWorkFile(file+".png");
            doc.Editor.WriteMessage("\nAPX high-resolution plot unavailable; retry standard media: "+ex.Message);
            RenderGraphicCore(doc,modelId,file,p0,p1,p2,s,false);
        }
    }
    static void RenderGraphicCore(Document doc,ObjectId modelId,string file,Point3d p0,Point3d p1,Point3d p2,double s,bool high) {''')
old='string choice=NativeBitmap.BestMedia(media,right-left,top-bottom)??'
assert s.count(old)==1
s=s.replace(old,'string choice=(high?NativeBitmap.BestHighResolutionMedia(media,right-left,top-bottom):null)??NativeBitmap.BestMedia(media,right-left,top-bottom)??')
s=s.replace('if(choice==null)throw new InvalidOperationException("No supported PNG media (1024px or greater) on PublishToWeb PNG.pc3.");','if(choice==null)throw new InvalidOperationException("No supported PNG media (1024px or greater) on PublishToWeb PNG.pc3.");\n            doc.Editor.WriteMessage("\\nAPX plot media: "+choice);'.replace('WriteMessage("\n','WriteMessage("\\n'))
# Record real output dimensions and provenance without changing v1 schema.
old='new XAttribute("pixelsY",pixelsY),new XAttribute("instancePath",graphic.Route)'
assert s.count(old)==1
s=s.replace(old,'new XAttribute("pixelsY",pixelsY),new XAttribute("qualityTier",quality.StartsWith("plot",StringComparison.Ordinal)?"plot":quality.IndexOf("bitmap",StringComparison.Ordinal)>=0?"recovered-pixels":quality.StartsWith("embedded",StringComparison.Ordinal)?"embedded-encoded":"source"),new XAttribute("encodedFormat",Path.GetExtension(file).TrimStart(\'.\')),new XAttribute("instancePath",graphic.Route)')
s=s.replace('(string)r.Attribute("quality")=="embedded-bitmap-verified"','((string)r.Attribute("quality")).IndexOf("bitmap",StringComparison.Ordinal)>=0')
s=s.replace("Add original PNG/JPG to APX_SOURCE_IMAGES and repack.","Add original PNG/JPG/BMP/TIFF to APX_SOURCE_IMAGES and repack. For larger plots use a larger pixel media on PublishToWeb PNG.pc3.")
p.write_text(s,encoding="utf-8")
edit("revit/SmartImport.cs",[
('a.Quality=="plot-high-graphics"||a.Quality=="embedded-bitmap-verified"||a.Quality=="legacy-render"','a.Quality.StartsWith("plot",StringComparison.Ordinal)||a.Quality.IndexOf("bitmap",StringComparison.Ordinal)>=0||a.Quality=="legacy-render"')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/ImageQualityRecovery.cs" Link="ImageQualityRecovery.cs"/><Compile Include="../src/ExtraSourceRecovery.cs" Link="ExtraSourceRecovery.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();','        TestImportPreferences();\n        TestHighQualityRecovery();'),
('    static void TestImportPreferences()',r'''    static void TestHighQualityRecovery(){
        Check(NativeBitmap.BestHighResolutionMedia(new[]{"1920_x_1440","7680_x_4320","6000_x_4000","4096_x_2160"},16,9)=="6000_x_4000","high resolution plot selection and 32M memory cap");
        Check(NativeBitmap.BestHighResolutionMedia(new[]{"1920_x_1440","8000_x_3200"},2.5,1)=="8000_x_3200","wide high resolution media");
        string folder=Path.Combine(Path.GetTempPath(),"APX_HIGH_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try{
            const int w=160,h=120,stride=160;
            var dib=new byte[40+1024+stride*h];
            Action<int,int> put=(i,v)=>Buffer.BlockCopy(BitConverter.GetBytes(v),0,dib,i,4);
            put(0,40);put(4,w);put(8,h);dib[12]=1;dib[14]=8;put(32,256);
            dib[40]=255;dib[44+2]=255;dib[48+1]=255;
            string plot=Path.Combine(folder,"plot.png");
            using(var im=new System.Drawing.Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format24bppRgb)){
                for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                    int index=x<70?0:y<60?1:2;
                    im.SetPixel(x,y,index==0?System.Drawing.Color.Blue:index==1?System.Drawing.Color.Red:System.Drawing.Color.Lime);
                    dib[40+1024+(h-1-y)*stride+x]=(byte)index;
                }
                using(var small=new System.Drawing.Bitmap(im,80,60))small.Save(plot,System.Drawing.Imaging.ImageFormat.Png);
            }
            var pres=new byte[40+dib.Length];
            Action<int,int> header=(i,v)=>Buffer.BlockCopy(BitConverter.GetBytes(v),0,pres,i,4);
            header(0,-1);header(4,8);header(8,4);header(12,1);header(16,-1);header(28,w);header(32,h);header(36,dib.Length);
            Buffer.BlockCopy(dib,0,pres,40,dib.Length);
            Check(NativeBitmap.PresentationBytes(pres).SequenceEqual(dib),"OLE presentation stream exact data");
            Check(NativeBitmap.PresentationBytes(pres.Take(50).ToArray())==null,"truncated presentation stream rejected");
            var cfb=MakeCompoundFixture(pres,false);
            Array.Clear(cfb,1152,64);var label=System.Text.Encoding.Unicode.GetBytes("\u0002OlePres000\0");Buffer.BlockCopy(label,0,cfb,1152,label.Length);Buffer.BlockCopy(BitConverter.GetBytes((ushort)label.Length),0,cfb,1216,2);
            Check(OleCompoundStreams.Read(cfb).Count==0&&OleCompoundStreams.Read(cfb,true).Count==1,"presentation not mislabeled as native original");
            string quality,diagnostic;
            Check(NativeBitmap.TryBestOleBitmap(cfb,plot,4.0/3,out quality,out diagnostic),"recover indexed OLE presentation: "+diagnostic);
            Check(quality=="ole-presentation-bitmap-verified","presentation quality classification");
            using(var actual=new System.Drawing.Bitmap(plot))Check(actual.Width==w&&actual.Height==h&&actual.GetPixel(30,30).ToArgb()==System.Drawing.Color.Blue.ToArgb()&&actual.GetPixel(120,90).ToArgb()==System.Drawing.Color.Lime.ToArgb(),"indexed bitmap exact colors and dimensions");
            string sources=Path.Combine(folder,"APX_SOURCE_IMAGES");Directory.CreateDirectory(sources);
            using(var actual=new System.Drawing.Bitmap(plot))actual.Save(Path.Combine(sources,"reference.bmp"),System.Drawing.Imaging.ImageFormat.Bmp);
            Check(NativeBitmap.TryExtraSource(new NativeBitmap.OriginalCatalog(folder),plot,4.0/3,out diagnostic),"matched lossless BMP source: "+diagnostic);
        }finally{Directory.Delete(folder,true);}
    }
    static void TestImportPreferences()''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.9" in s;p.write_text(s.replace("1.14.9","1.15.0"),encoding="utf-8")
print("Applied V1.15.0: original recovery, OLE presentation streams, palette DIB, high resolution plot media, provenance and regression.")
