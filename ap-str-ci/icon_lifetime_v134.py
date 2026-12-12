from pathlib import Path
import sys
root=Path(sys.argv[1])
p=root/"revit"/"NativeBrowser.cs"
s=p.read_text(encoding="utf-8-sig")
def change(old,new):
    global s
    assert s.count(old)==1,old[:160]
    s=s.replace(old,new,1)

change('readonly WF.ImageList browserIcons=new WF.ImageList{ColorDepth=WF.ColorDepth.Depth32Bit,ImageSize=new Drawing.Size(20,20)};',
'''readonly BrowserIconStore browserIconStore=new BrowserIconStore();
        WF.ImageList browserIcons=>browserIconStore.Images;
        bool browserResourcesDisposed;''')
change('using(var icon=ShellBrowserIcon.Read(path,directory,stock))\n                browserIcons.Images.Add(key,icon);',
       'browserIconStore.Add(key,ShellBrowserIcon.Read(path,directory,stock));')
change('protected override void Dispose(bool disposing){if(disposing){navRequest++;browserTips.Dispose();files.SmallImageList=null;places.SmallImageList=null;browserIcons.Dispose();}base.Dispose(disposing);}',
'''protected override void Dispose(bool disposing){
            try{
                if(disposing&&!browserResourcesDisposed){
                    browserResourcesDisposed=true;navRequest++;
                    try{files.SmallImageList=null;places.SmallImageList=null;}
                    finally{try{browserTips.Dispose();}finally{browserIconStore.Dispose();}}
                }
            }finally{base.Dispose(disposing);}
        }''')
# Move the actual shell icon loader to a host-independent compilation unit so
# the Windows smoke test uses the same implementation as the Revit form.
start=s.index("    static class ShellBrowserIcon {")
assert s.endswith("    }\n}\n}\n"),repr(s[-40:])
loader=s[start:-4].replace("    static class ShellBrowserIcon {","    internal static class ShellBrowserIcon {",1)
s=s[:start]+"}\n}\n"
p.write_text(s,encoding="utf-8")

(root/"revit"/"BrowserIcons.cs").write_text('''using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Drawing=System.Drawing;
using WF=System.Windows.Forms;

namespace AP.Str.SmartImport {
    // ImageList defers native handle creation and may later recreate it.
    // Retain the ORIGINAL Icon objects until after ImageList.Dispose().
    internal sealed class BrowserIconStore:IDisposable {
        readonly List<Drawing.Icon> owned=new List<Drawing.Icon>();
        internal WF.ImageList Images{get;}=new WF.ImageList{ColorDepth=WF.ColorDepth.Depth32Bit,ImageSize=new Drawing.Size(20,20)};
        bool disposed;
        internal void Add(string key,Drawing.Icon icon){
            if(icon==null)throw new ArgumentNullException(nameof(icon));
            if(disposed){icon.Dispose();throw new ObjectDisposedException(nameof(BrowserIconStore));}
            owned.Add(icon);
            // Keep ownership even if adding throws: ImageList may already have
            // cached the original. Dispose it with the rest, never prematurely.
            Images.Images.Add(key,icon);
        }
        public void Dispose(){
            if(disposed)return;
            disposed=true;
            try{Images.Dispose();}
            finally{foreach(var icon in owned)icon.Dispose();owned.Clear();}
        }
    }
'''+loader+"}\n",encoding="utf-8")

smoke=root/"ui-smoke"
smoke.mkdir(exist_ok=True)
(smoke/"BrowserSmoke.csproj").write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net48</TargetFramework>
    <PlatformTarget>x64</PlatformTarget><Prefer32Bit>false</Prefer32Bit>
    <LangVersion>latest</LangVersion><AssemblyName>APX.BrowserSmoke</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System.Drawing"/><Reference Include="System.Windows.Forms"/>
    <Compile Include="../revit/BrowserIcons.cs" Link="BrowserIcons.cs"/>
    <PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies" Version="1.0.3" PrivateAssets="all"/>
  </ItemGroup>
</Project>
''',encoding="utf-8")
(smoke/"Program.cs").write_text(r'''using System;
using System.Drawing;
using System.Windows.Forms;
using AP.Str.SmartImport;

internal static class Program {
    sealed class TestList:ListView {
        internal void Rebuild(){RecreateHandle();}
    }
    static void Check(bool pass,string description){if(!pass)throw new Exception(description);}
    [STAThread]
    static int Main(){
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        for(int i=0;i<16;i++){
            using(var store=new BrowserIconStore())
            using(var form=new Form{Size=new Size(640,480),ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(20,20)})
            using(var files=new TestList{Dock=DockStyle.Fill,View=View.Details})
            using(var places=new TestList{Dock=DockStyle.Left,Width=140,View=View.Details}){
                store.Add("folder",ShellBrowserIcon.Read("folder",true,-1));
                store.Add("dwg",ShellBrowserIcon.Read("drawing.dwg",false,-1));
                store.Add("drive",ShellBrowserIcon.Read("",true,8));
                store.Add("network",ShellBrowserIcon.Read("",true,17));
                store.Add("pc",ShellBrowserIcon.Read("",true,94));
                store.Add("recent",ShellBrowserIcon.Read("",true,49));
                // Exercise the actual failing delayed handle creation path:
                // icons have already returned from Add before native controls exist.
                files.SmallImageList=store.Images;places.SmallImageList=store.Images;
                files.Columns.Add("Name",260);places.Columns.Add("Place",130);
                files.Items.Add(new ListViewItem("Drawing.dwg","dwg"));
                places.Items.Add(new ListViewItem("This PC","pc"));
                form.Controls.Add(files);form.Controls.Add(places);
                GC.Collect();GC.WaitForPendingFinalizers();
                form.Show();Application.DoEvents();
                Check(files.Handle!=IntPtr.Zero&&places.Handle!=IntPtr.Zero&&store.Images.Handle!=IntPtr.Zero,"native handles not created");
                Check(store.Images.Images.Count==6,"missing shell icons");
                files.Rebuild();places.Rebuild();Application.DoEvents();
                // ImageSize and ColorDepth must be fixed before adding icons:
                // WinForms deliberately clears Images when these change after
                // creating the native handle. Rebuild the controls, not the size.
                Check(store.Images.Handle!=IntPtr.Zero&&store.Images.Images.Count==6,"image list lost icons after ListView handle recreation");
                foreach(string key in new[]{"folder","dwg","drive","network","pc","recent"})
                    Check(store.Images.Images.IndexOfKey(key)>=0,"missing icon after recreate: "+key);
                using(var replacementStore=new BrowserIconStore()){
                    replacementStore.Add("folder",ShellBrowserIcon.Read("folder",true,-1));
                    replacementStore.Add("dwg",ShellBrowserIcon.Read("drawing.dwg",false,-1));
                    files.SmallImageList=replacementStore.Images;places.SmallImageList=replacementStore.Images;
                    files.Rebuild();places.Rebuild();Application.DoEvents();
                    Check(replacementStore.Images.Handle!=IntPtr.Zero&&replacementStore.Images.Images.Count==2,"replacement image list failed");
                    files.SmallImageList=store.Images;places.SmallImageList=store.Images;
                    Application.DoEvents();
                    Check(store.Images.Images.Count==6,"original icon list failed after reattachment");
                }
                files.SmallImageList=null;places.SmallImageList=null;
                form.Close();store.Dispose();store.Dispose();
            }
        }
        Console.WriteLine("PASS: 16 Windows WinForms browser icon lifecycle cycles, including delayed creation and recreation.");
        return 0;
    }
}
''',encoding="utf-8")

for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file
    t=p.read_text(encoding="utf-8-sig")
    assert "1.13.3" in t
    p.write_text(t.replace("1.13.3","1.13.4"),encoding="utf-8")
print("Applied V1.13.4 icon ownership fix and WinForms lifecycle smoke test.")
