from pathlib import Path
import sys

root = Path(sys.argv[1])
p = root / "revit" / "ImportSettings.cs"
s = p.read_text(encoding="utf-8-sig")
def change(old, new):
    global s
    if s.count(old) != 1:
        raise RuntimeError("Expected one source anchor: " + old[:120])
    s = s.replace(old, new, 1)

change("internal string FullPath;internal bool Folder;", "internal string FullPath;internal bool Folder,Drive;")
change('public override string ToString()=> (Folder?"[Folder] ":"")+Path.GetFileName(FullPath);','public override string ToString()=>FileBrowserPolicy.DisplayName(FullPath);')
change("sealed class SettingsForm:WF.Form", "sealed partial class SettingsForm:WF.Form")
change('readonly WF.ListBox files=new WF.ListBox{Dock=WF.DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true};','readonly WF.ListView files=new WF.ListView{Dock=WF.DockStyle.Fill,View=WF.View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,ShowItemToolTips=true,UseCompatibleStateImageBehavior=false,HeaderStyle=WF.ColumnHeaderStyle.Nonclickable};')
change('ClientSize=new Drawing.Size(1080,620);MinimumSize=new Drawing.Size(870,550);','ClientSize=new Drawing.Size(1180,650);MinimumSize=new Drawing.Size(960,570);')
change('WF.SizeType.Percent,43));root.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,57))','WF.SizeType.Percent,49));root.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,51))')
change('var nav=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,AutoSize=true,ColumnCount=5};nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));for(int i=1;i<5;i++)','var nav=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,AutoSize=true,ColumnCount=6};nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));for(int i=1;i<6;i++)')
change('nav.Controls.Add(Button("Up",()=>{if(!string.IsNullOrEmpty(folder)){var p=Directory.GetParent(folder);if(p!=null)Navigate(p.FullName,null);}}),2,0);nav.Controls.Add(Button("Browse...",Browse),3,0);nav.Controls.Add(Button("Refresh",()=>Navigate(folder,Dwg)),4,0);','nav.Controls.Add(Button("Up",GoUp),2,0);nav.Controls.Add(Button("Browse...",Browse),3,0);nav.Controls.Add(Button("Refresh",RefreshLocation),4,0);nav.Controls.Add(Button("View",ToggleBrowserView),5,0);')
change('left.Controls.Add(new WF.Label{Text="DWG files / folders",AutoSize=true},0,0);left.Controls.Add(files,0,1);left.Controls.Add(selectedFile,0,2);root.Controls.Add(left,0,2);','left.Controls.Add(new WF.Label{Text="Select CAD drawing",AutoSize=true},0,0);left.Controls.Add(BuildBrowser(),0,1);left.Controls.Add(selectedFile,0,2);root.Controls.Add(left,0,2);')
change('files.SelectedIndexChanged+=(s,e)=>{if(!listing)ChooseFile();};files.DoubleClick+=(s,e)=>{var item=files.SelectedItem as FileChoice;if(item!=null&&item.Folder)Navigate(item.FullPath,null);};','files.SelectedIndexChanged+=(s,e)=>{if(!listing)ChooseFile();};files.ItemActivate+=(s,e)=>{var item=CurrentFile();if(item!=null&&item.Folder)Navigate(item.FullPath,null);};')
change('string start=Directory.Exists(prefs.Folder)?prefs.Folder:Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);if(!Directory.Exists(start))start=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);\n            Navigate(start,string.IsNullOrWhiteSpace(prefs.FileName)?null:Path.Combine(start,Path.GetFileName(prefs.FileName)));','Shown+=(s,e)=>{string start=string.IsNullOrWhiteSpace(prefs.Folder)?Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments):prefs.Folder;if(string.IsNullOrWhiteSpace(start))start=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);Navigate(start,string.IsNullOrWhiteSpace(prefs.FileName)?null:Path.Combine(start,Path.GetFileName(prefs.FileName)));};')
change('void OpenPath(string path){try{path=Environment.ExpandEnvironmentVariables(path.Trim().Trim(\'"\'));if(File.Exists(path)&&string.Equals(Path.GetExtension(path),".dwg",StringComparison.OrdinalIgnoreCase))Navigate(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(path));else Navigate(path,null);}catch(System.Exception ex){SetStatus(ex.Message,true);}}','void OpenPath(string path){try{path=Environment.ExpandEnvironmentVariables(path.Trim().Trim(\'"\'));if(FileBrowserPolicy.IsDwg(path)){string full=Path.GetFullPath(path);Navigate(Path.GetDirectoryName(full),full);}else Navigate(path,null);}catch(System.Exception ex){SetStatus(ex.Message,true);}}')
start=s.index("        void Navigate(string path,string selectFile){")
end=s.index("        void ChooseFile(){",start)
s=s[:start]+s[end:]
change("var item=files.SelectedItem as FileChoice;", "var item=CurrentFile();")
# Preserve import options, package validation, and target logic.
p.write_text(s,encoding="utf-8")

(root/"revit"/"FileBrowserPolicy.cs").write_text(r'''using System;
using System.IO;
using System.Text.RegularExpressions;
namespace AP.Str.SmartImport {
internal static class FileBrowserPolicy {
    internal static bool IsDwg(string path)=>string.Equals(Path.GetExtension(path),".dwg",StringComparison.OrdinalIgnoreCase);
    internal static string DisplayName(string path) {
        if(string.IsNullOrWhiteSpace(path))return "";
        string name=Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
        if(string.IsNullOrEmpty(name)||name.EndsWith(":",StringComparison.Ordinal))return path;
        return name;
    }
    internal static bool IsAssetFolder(string path)=>Regex.IsMatch(DisplayName(path),@"_(revit|assets)_[0-9a-f]{12}$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool IsTemporaryDwg(string path)=>Path.GetFileNameWithoutExtension(path).IndexOf("_APX_TMP_",StringComparison.OrdinalIgnoreCase)>=0;
}
}
''',encoding="utf-8")

(root/"revit"/"NativeBrowser.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Drawing=System.Drawing;
using WF=System.Windows.Forms;

namespace AP.Str.SmartImport {
public partial class ImportCommand {
    sealed partial class SettingsForm {
        readonly WF.ImageList browserIcons=new WF.ImageList{ColorDepth=WF.ColorDepth.Depth32Bit,ImageSize=new Drawing.Size(20,20)};
        readonly WF.ListView places=new WF.ListView{Dock=WF.DockStyle.Fill,View=WF.View.Details,HeaderStyle=WF.ColumnHeaderStyle.None,FullRowSelect=true,MultiSelect=false,HideSelection=false,UseCompatibleStateImageBehavior=false,ShowItemToolTips=true};
        readonly WF.CheckBox showAssets=new WF.CheckBox{Text="Show asset folders",AutoSize=true};
        int navRequest;
        bool drivesMode;
        FileChoice CurrentFile()=>files.SelectedItems.Count==1?files.SelectedItems[0].Tag as FileChoice:null;
        void AddIcon(string key,string path,bool directory,int stock=-1) {
            using(var icon=ShellBrowserIcon.Read(path,directory,stock))
                browserIcons.Images.Add(key,icon);
        }
        WF.Control BuildBrowser(){
            AddIcon("folder","folder",true);
            AddIcon("dwg","drawing.dwg",false);
            AddIcon("drive","",true,8);
            AddIcon("network","",true,17);
            AddIcon("pc","",true,94);
            AddIcon("recent","",true,49);
            files.SmallImageList=browserIcons;places.SmallImageList=browserIcons;
            files.Columns.Add("Name",250);files.Columns.Add("Type",95);
            places.Columns.Add("",116);
            void ResizeColumns(){
                files.Columns[0].Width=Math.Max(155,files.ClientSize.Width-109);
                places.Columns[0].Width=Math.Max(88,places.ClientSize.Width-4);
            }
            files.SizeChanged+=(s,e)=>ResizeColumns();places.SizeChanged+=(s,e)=>ResizeColumns();
            void AddPlace(string name,string path,string key){
                if(path==null)return;
                var item=new WF.ListViewItem(name,key){Tag=path,ToolTipText=path.StartsWith("@",StringComparison.Ordinal)?name:path};
                places.Items.Add(item);
            }
            if(!string.IsNullOrWhiteSpace(prefs.Folder))AddPlace("Last folder",prefs.Folder,"recent");
            AddPlace("Desktop",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"folder");
            AddPlace("Documents",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"folder");
            AddPlace("Downloads",ShellBrowserIcon.Downloads(),"folder");
            AddPlace("This PC","@drives","pc");
            AddPlace("Network","@network","network");
            places.MouseClick+=(s,e)=>{var item=places.GetItemAt(e.X,e.Y);if(item!=null)OpenPlace(item.Tag as string);};
            places.KeyDown+=(s,e)=>{if(e.KeyCode==WF.Keys.Enter&&places.SelectedItems.Count==1){e.Handled=true;e.SuppressKeyPress=true;OpenPlace(places.SelectedItems[0].Tag as string);}};
            showAssets.CheckedChanged+=(s,e)=>RefreshLocation();
            var layout=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=2,RowCount=2,Margin=new WF.Padding(0)};
            layout.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,124));layout.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));
            layout.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));layout.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
            layout.Controls.Add(places,0,0);layout.Controls.Add(files,1,0);layout.Controls.Add(showAssets,1,1);
            ResizeColumns();return layout;
        }
        void OpenPlace(string path){
            if(path=="@drives"){ShowDrives();return;}
            if(path=="@network"){folderBox.Text=@"\\";folderBox.Focus();folderBox.SelectionStart=folderBox.Text.Length;SetStatus(@"Enter a network share path (\\server\share), or use Browse.");return;}
            if(!string.IsNullOrWhiteSpace(path))Navigate(path,null);
        }
        void ToggleBrowserView(){files.View=files.View==WF.View.Details?WF.View.List:WF.View.Details;}
        void RefreshLocation(){if(drivesMode)ShowDrives();else if(!string.IsNullOrWhiteSpace(folder))Navigate(folder,Dwg);}
        void GoUp(){
            if(drivesMode)return;
            try{var parent=string.IsNullOrWhiteSpace(folder)?null:Directory.GetParent(folder);if(parent==null)ShowDrives();else Navigate(parent.FullName,null);}
            catch(System.Exception ex){SetStatus(ex.Message,true);}
        }
        void ClearBrowser(){
            listing=true;try{files.Items.Clear();}finally{listing=false;}
            ChooseFile();
        }
        void PresentFiles(FileChoice[] items,string selectFile){
            listing=true;files.BeginUpdate();
            try{
                files.Items.Clear();
                var rows=items.Select(x=>{
                    var item=new WF.ListViewItem(x.ToString(),x.Drive?"drive":x.Folder?"folder":"dwg"){Tag=x,ToolTipText=x.FullPath};
                    item.SubItems.Add(x.Drive?"Drive":x.Folder?"File folder":"DWG drawing");return item;
                }).ToArray();
                files.Items.AddRange(rows);
                if(selectFile!=null){int i=Array.FindIndex(items,x=>!x.Folder&&string.Equals(x.FullPath,selectFile,StringComparison.OrdinalIgnoreCase));if(i>=0){rows[i].Selected=true;rows[i].Focused=true;rows[i].EnsureVisible();}}
            }finally{files.EndUpdate();listing=false;}
            ChooseFile();
        }
        async void Navigate(string path,string selectFile){
            int request=++navRequest;drivesMode=false;
            try{
                path=Path.GetFullPath(path);
                folder=path;folderBox.Text=path;ClearBrowser();SetStatus("Loading folder...");
                bool assets=showAssets.Checked;
                // Only ordinary file system enumeration runs on a worker, never Revit API or UI.
                var items=await Task.Run(()=>{
                    var dirs=Directory.EnumerateDirectories(path).Where(x=>assets||!FileBrowserPolicy.IsAssetFolder(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x,Folder=true});
                    var dwgs=Directory.EnumerateFiles(path,"*.dwg").Where(x=>FileBrowserPolicy.IsDwg(x)&&!FileBrowserPolicy.IsTemporaryDwg(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x});
                    return dirs.Concat(dwgs).ToArray();
                });
                if(IsDisposed||Disposing||request!=navRequest)return;
                PresentFiles(items,selectFile);
                if(CurrentFile()==null)SetStatus(items.Length==0?"No DWG files or folders here.":"Select a DWG or double-click a folder.");
            }catch(System.Exception ex){if(!IsDisposed&&!Disposing&&request==navRequest)SetStatus("Cannot open folder: "+ex.Message,true);}
        }
        async void ShowDrives(){
            int request=++navRequest;drivesMode=true;folder=null;folderBox.Text="This PC";ClearBrowser();SetStatus("Loading drives...");
            try{
                var items=await Task.Run(()=>Directory.GetLogicalDrives().OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x,Folder=true,Drive=true}).ToArray());
                if(IsDisposed||Disposing||request!=navRequest)return;
                PresentFiles(items,null);SetStatus("Double-click a drive to open it.");
            }catch(System.Exception ex){if(!IsDisposed&&!Disposing&&request==navRequest)SetStatus("Cannot list drives: "+ex.Message,true);}
        }
        protected override void Dispose(bool disposing){if(disposing){navRequest++;files.SmallImageList=null;places.SmallImageList=null;browserIcons.Dispose();}base.Dispose(disposing);}
    }
    static class ShellBrowserIcon {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct FileInfo {public IntPtr Icon;public int Index;public uint Attributes;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Display;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)]public string Type;}
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct StockInfo {public uint Size;public IntPtr Icon;public int SysIndex;public int Index;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Path;}
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,EntryPoint="SHGetFileInfoW")]
        static extern IntPtr SHGetFileInfo(string path,uint attrs,out FileInfo info,uint size,uint flags);
        [DllImport("shell32.dll")]static extern int SHGetStockIconInfo(int id,uint flags,ref StockInfo info);
        [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr icon);
        [DllImport("shell32.dll")]static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr token,out IntPtr path);
        internal static string Downloads(){
            IntPtr p=IntPtr.Zero;
            try{Guid id=new Guid("374DE290-123F-4565-9164-39C4925E467B");if(SHGetKnownFolderPath(ref id,0,IntPtr.Zero,out p)==0&&p!=IntPtr.Zero)return Marshal.PtrToStringUni(p);}
            catch{}finally{if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p);}
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        }
        internal static Drawing.Icon Read(string path,bool dir,int stock){
            IntPtr handle=IntPtr.Zero;
            try{
                if(stock>=0){var info=new StockInfo{Size=(uint)Marshal.SizeOf(typeof(StockInfo))};if(SHGetStockIconInfo(stock,0x101,ref info)==0)handle=info.Icon;}
                else{FileInfo info;SHGetFileInfo(path,dir?0x10u:0x80u,out info,(uint)Marshal.SizeOf(typeof(FileInfo)),0x111);handle=info.Icon;}
                if(handle!=IntPtr.Zero){using(var borrowed=Drawing.Icon.FromHandle(handle))return (Drawing.Icon)borrowed.Clone();}
            }catch{}finally{if(handle!=IntPtr.Zero)DestroyIcon(handle);}
            return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        }
    }
}
}
''',encoding="utf-8")

# Compile a small non-host browser policy test in the existing Windows regression gate.
testproj=root/"tests"/"DepthRegression.csproj"
t=testproj.read_text(encoding="utf-8-sig")
anchor='<Compile Include="../revit/ImportPreferences.cs" Link="ImportPreferences.cs"/>'
assert t.count(anchor)==1
testproj.write_text(t.replace(anchor,anchor+'<Compile Include="../revit/FileBrowserPolicy.cs" Link="FileBrowserPolicy.cs"/>'),encoding="utf-8")
program=root/"tests"/"Program.cs"
t=program.read_text(encoding="utf-8-sig")
anchor="        TestImportPreferences();"
assert t.count(anchor)==1
t=t.replace(anchor,anchor+'''
        Check(AP.Str.SmartImport.FileBrowserPolicy.IsDwg("Chi tiết.DWG")&&!AP.Str.SmartImport.FileBrowserPolicy.IsDwg("a.dwg.bak"),"browser DWG extension");
        Check(AP.Str.SmartImport.FileBrowserPolicy.IsAssetFolder("FU-05_revit_012345abcdef")&&AP.Str.SmartImport.FileBrowserPolicy.IsAssetFolder("FU-05_assets_012345ABCDEF")&&!AP.Str.SmartImport.FileBrowserPolicy.IsAssetFolder("project_revit_2026"),"browser hides only generated asset names");
        Check(AP.Str.SmartImport.FileBrowserPolicy.IsTemporaryDwg("sheet_APX_TMP_123.dwg")&&!AP.Str.SmartImport.FileBrowserPolicy.IsTemporaryDwg("sheet_REVIT_PACK.dwg"),"browser temporary file policy");
        Check(AP.Str.SmartImport.FileBrowserPolicy.DisplayName(@"D:\\") == @"D:\\" && AP.Str.SmartImport.FileBrowserPolicy.DisplayName(@"D:\Hồ sơ\A.dwg")=="A.dwg","browser drive and Unicode names");
''')
program.write_text(t,encoding="utf-8")
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file
    t=p.read_text(encoding="utf-8-sig")
    assert "1.13.1" in t
    p.write_text(t.replace("1.13.1","1.13.2"),encoding="utf-8")
print("Applied V1.13.2 native browser; import engine and AutoCAD source unchanged.")
