from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:140],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")
write("revit/BrowserNavigation.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using WF=System.Windows.Forms;
namespace AP.Str.SmartImport {
internal sealed class BrowserHistory {
    readonly List<string> entries=new List<string>();
    int index=-1;
    internal bool CanBack=>index>0;
    internal bool CanForward=>index>=0&&index<entries.Count-1;
    internal void Visit(string value){
        if(string.IsNullOrWhiteSpace(value))return;
        if(index>=0&&string.Equals(entries[index],value,StringComparison.OrdinalIgnoreCase))return;
        if(index+1<entries.Count)entries.RemoveRange(index+1,entries.Count-index-1);
        entries.Add(value);index=entries.Count-1;
        if(entries.Count>100){entries.RemoveAt(0);index--;}
    }
    internal string Move(int direction){
        int next=index+direction;
        if(next<0||next>=entries.Count)return null;
        index=next;return entries[index];
    }
}
internal sealed class BrowserMouseFilter:WF.IMessageFilter {
    readonly WF.Control owner;
    readonly Action<int> move;
    internal BrowserMouseFilter(WF.Control owner,Action<int> move){this.owner=owner;this.move=move;}
    internal static int Direction(int message,long wparam,long lparam){
        if(message==0x020C){int button=(int)((wparam>>16)&0xffff);return button==1?-1:button==2?1:0;}
        if(message==0x0319){int cmd=(int)((lparam>>16)&0x0fff);return cmd==1?-1:cmd==2?1:0;}
        return 0;
    }
    public bool PreFilterMessage(ref WF.Message m){
        int direction=Direction(m.Msg,m.WParam.ToInt64(),m.LParam.ToInt64());
        if(direction==0||owner.IsDisposed||!owner.Visible)return false;
        // Limit navigation to messages addressed to this dialog or its children.
        var c=WF.Control.FromChildHandle(m.HWnd);
        while(c!=null&&c!=owner)c=c.Parent;
        if(c!=owner)return false;
        move(direction);return true;
    }
}
internal static class BrowserShortcut {
    internal static bool IsLink(string path)=>string.Equals(Path.GetExtension(path),".lnk",StringComparison.OrdinalIgnoreCase);
    internal static string ReadTarget(string path){
        if(!IsLink(path))throw new ArgumentException("Expected a Windows shortcut.");
        object shell=null,link=null;
        try{
            var type=Type.GetTypeFromProgID("WScript.Shell",true);
            shell=Activator.CreateInstance(type);
            link=type.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
            string target=link.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,link,null) as string;
            if(string.IsNullOrWhiteSpace(target))return null;
            target=Environment.ExpandEnvironmentVariables(target);
            return Path.IsPathRooted(target)?Path.GetFullPath(target):null;
        }finally{
            if(link!=null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);
            if(shell!=null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);
        }
    }
}
}
''')
edit("revit/ImportSettings.cs",[
('internal string FullPath,DriveTitle;internal bool Folder,Drive;','internal string FullPath,DriveTitle,DisplayTitle;internal bool Folder,Drive,Shortcut;'),
('public override string ToString()=>Drive&&!string.IsNullOrWhiteSpace(DriveTitle)?DriveTitle:FileBrowserPolicy.DisplayName(FullPath);','public override string ToString()=>!string.IsNullOrEmpty(DisplayTitle)?DisplayTitle:Drive&&!string.IsNullOrWhiteSpace(DriveTitle)?DriveTitle:FileBrowserPolicy.DisplayName(FullPath);'),
('ColumnCount=6};nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));for(int i=1;i<6;i++)nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,i==3?84:62));','ColumnCount=8};nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));for(int i=1;i<8;i++)nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,i==3?84:i>=6?54:62));'),
('nav.Controls.Add(Button("View",ToggleBrowserView),5,0);','nav.Controls.Add(Button("View",ToggleBrowserView),5,0);nav.Controls.Add(backButton,6,0);nav.Controls.Add(forwardButton,7,0);backButton.Click+=(s,e)=>MoveHistory(-1);forwardButton.Click+=(s,e)=>MoveHistory(1);'),
('files.ItemActivate+=(s,e)=>{var item=CurrentFile();if(item!=null&&item.Folder)Navigate(item.FullPath,null);};','files.ItemActivate+=(s,e)=>ActivateBrowserItem();'),
('if(item==null||item.Folder){','if(item==null||item.Folder||item.Shortcut){'),
('Preferences=new ImportPreferences{FileFilter=(string)fileFilter.SelectedItem,NativeViewOnly=nativeViewOnly.Checked,Folder=folder,','Preferences=new ImportPreferences{FileFilter=(string)fileFilter.SelectedItem,NativeViewOnly=nativeViewOnly.Checked,Folder=Path.GetDirectoryName(Dwg),')
])
edit("revit/NativeBrowser.cs",[
('int navRequest;','''int navRequest;
        readonly BrowserHistory history=new BrowserHistory();
        readonly WF.Button backButton=new WF.Button{Text="Back",Dock=WF.DockStyle.Fill,Enabled=false};
        readonly WF.Button forwardButton=new WF.Button{Text="Next",Dock=WF.DockStyle.Fill,Enabled=false};
        BrowserMouseFilter mouseNavigation;
        bool replayHistory;
        void RecordLocation(string location){
            if(!replayHistory)history.Visit(location);
            backButton.Enabled=history.CanBack;forwardButton.Enabled=history.CanForward;
        }
        void MoveHistory(int direction){
            string location=history.Move(direction);if(location==null)return;
            replayHistory=true;
            try{OpenPlace(location);}finally{replayHistory=false;backButton.Enabled=history.CanBack;forwardButton.Enabled=history.CanForward;}
        }
        void ActivateBrowserItem(){
            var item=CurrentFile();if(item==null)return;
            if(item.Shortcut){OpenShortcut(item.FullPath);return;}
            if(item.Folder){OpenPlace(item.FullPath);return;}
            // A CAD double-click selects the file; Import remains explicit.
        }
        Task<Tuple<string,bool>> pendingShortcutTarget;
        async void OpenShortcut(string link){
            if(pendingShortcutTarget!=null&&!pendingShortcutTarget.IsCompleted){SetStatus("A shortcut is still being resolved. Browse another folder or try its direct path.");return;}
            int request=++navRequest;StopDriveLabels();
            SetStatus("Reading shortcut...");
            try{
                var task=Task.Run(()=>{
                    string path=BrowserShortcut.ReadTarget(link);
                    if(string.IsNullOrWhiteSpace(path))return Tuple.Create("",false);
                    return Tuple.Create(path,Directory.Exists(path));
                });
                pendingShortcutTarget=task;
                if(await Task.WhenAny(task,Task.Delay(3500))!=task){
                    task.ContinueWith(t=>{if(t.IsFaulted){var ignored=t.Exception;}},TaskScheduler.Default);
                    if(!IsDisposed&&!Disposing&&request==navRequest)SetStatus("Shortcut target unavailable or slow. Try its direct path.",true);
                    return;
                }
                var result=await task;
                if(IsDisposed||Disposing||request!=navRequest)return;
                if(result.Item2){Navigate(result.Item1,null);return;}
                var format=CadFormatPolicy.Find(result.Item1);
                if(format!=null&&SupportsFormat(format)){
                    SelectFilterForFile(result.Item1);Navigate(Path.GetDirectoryName(result.Item1),result.Item1);return;
                }
                SetStatus("Only folder and supported CAD shortcuts can be opened here. Applications are not launched.",true);
            }catch(System.Exception ex){if(!IsDisposed&&!Disposing&&request==navRequest)SetStatus("Cannot read shortcut: "+ex.Message,true);}
        }'''),
('AddIcon("file","file.unknown",false);','AddIcon("file","file.unknown",false);\n            AddIcon("shortcut","shortcut.lnk",false);'),
('if(x.Drive)return "drive";if(x.Folder)return "folder";','if(x.FullPath=="@drives")return "pc";if(x.FullPath=="@network")return "network";if(x.Shortcut)return "shortcut";if(x.Drive)return "drive";if(x.Folder)return "folder";'),
('x.Drive?"Drive":x.Folder?"File folder":(CadFormatPolicy.Find(x.FullPath)?.Name??"File")','x.Shortcut?"Shortcut":x.Drive?"Drive":x.Folder?"File folder":(CadFormatPolicy.Find(x.FullPath)?.Name??"File")'),
('path=Path.GetFullPath(path);\n                folder=path;','path=Path.GetFullPath(path);RecordLocation(path);\n                folder=path;'),
('var dwgs=Directory.EnumerateFiles(path).Where(x=>CadFormatPolicy.Matches(x,filter,supportedFormats)&&(filter==CadFormatPolicy.All||!FileBrowserPolicy.IsTemporaryDwg(x))).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x});\n                    return dirs.Concat(dwgs).ToArray();','''var dwgs=Directory.EnumerateFiles(path).Where(x=>BrowserShortcut.IsLink(x)||(CadFormatPolicy.Matches(x,filter,supportedFormats)&&(filter==CadFormatPolicy.All||!FileBrowserPolicy.IsTemporaryDwg(x)))).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x,Shortcut=BrowserShortcut.IsLink(x),DisplayTitle=BrowserShortcut.IsLink(x)?Path.GetFileNameWithoutExtension(x):null});
                    var entries=dirs.Concat(dwgs).ToList();
                    if(string.Equals(path.TrimEnd(Path.DirectorySeparatorChar),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase)){
                        entries.InsertRange(0,new[]{
                            new FileChoice{FullPath="@drives",Folder=true,DisplayTitle="This PC"},
                            new FileChoice{FullPath=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Folder=true,DisplayTitle="Documents"},
                            new FileChoice{FullPath="@network",Folder=true,DisplayTitle="Network"}
                        }.Where(x=>!string.IsNullOrWhiteSpace(x.FullPath)));
                    }
                    return entries.ToArray();'''),
('int request=++navRequest;StopDriveLabels();drivesMode=true;','int request=++navRequest;StopDriveLabels();RecordLocation("@drives");drivesMode=true;'),
('browserResourcesDisposed=true;navRequest++;StopDriveLabels();','browserResourcesDisposed=true;navRequest++;StopDriveLabels();if(mouseNavigation!=null){WF.Application.RemoveMessageFilter(mouseNavigation);mouseNavigation=null;}')
])
edit("revit/BrowserIcons.cs",[
('internal static Drawing.Icon Read(string path,bool dir,int stock){','internal static Drawing.Icon Read(string path,bool dir,int stock,bool realShortcut=false){'),
('0x111);handle=info.Icon;','realShortcut?0x101u:0x111u);handle=info.Icon;')
])
edit("revit/NativeBrowser.cs",[
('bool replayHistory;','''bool replayHistory;
        readonly Dictionary<string,string> shortcutIconKeys=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        Task<Drawing.Icon> pendingShortcutIcon;
        int nextShortcutIcon;
        async void RefreshShortcutIcons(int request){
            // Render all rows first; slow shell handlers must not delay navigation.
            var links=files.Items.Cast<WF.ListViewItem>().Where(r=>r.Tag is FileChoice x&&x.Shortcut).Take(64).ToArray();
            foreach(var row in links){
                if(IsDisposed||Disposing||request!=navRequest)return;
                var choice=(FileChoice)row.Tag;
                if(shortcutIconKeys.TryGetValue(choice.FullPath,out string cached)){row.ImageKey=cached;continue;}
                if(shortcutIconKeys.Count>=256||pendingShortcutIcon!=null)break;
                string path=choice.FullPath;
                if(path.StartsWith(new string((char)92,2),StringComparison.Ordinal))continue;
                var task=Task.Run(()=>ShellBrowserIcon.Read(path,false,-1,true));
                pendingShortcutIcon=task;
                try{
                    if(await Task.WhenAny(task,Task.Delay(750))!=task){
                        // Do not start another native lookup until this one completes.
                        // A late result is never applied to a disposed form.
                        task.ContinueWith(t=>{
                            if(t.Status==TaskStatus.RanToCompletion)t.Result.Dispose();
                            else if(t.IsFaulted){var ignored=t.Exception;}
                        },TaskScheduler.Default);
                        break;
                    }
                    var icon=await task;
                    if(IsDisposed||Disposing||request!=navRequest){icon.Dispose();return;}
                    string key="shortcut-"+(++nextShortcutIcon);
                    browserIconStore.Add(key,icon);
                    shortcutIconKeys[path]=key;row.ImageKey=key;
                }catch{}
                finally{if(task.IsCompleted&&ReferenceEquals(pendingShortcutIcon,task))pendingShortcutIcon=null;}
            }
        }'''),
('PresentFiles(items,selectFile);','PresentFiles(items,selectFile);RefreshShortcutIcons(request);'),
('if(shortcutIconKeys.Count>=256||pendingShortcutIcon!=null)break;','if(pendingShortcutIcon!=null&&pendingShortcutIcon.IsCompleted)pendingShortcutIcon=null;\n                if(shortcutIconKeys.Count>=256||pendingShortcutIcon!=null)break;')
])
edit("revit/BoundedBrowserLayout.cs",[
('protected override void OnShown(EventArgs e){FitBrowserToMonitor(true);base.OnShown(e);}','protected override void OnShown(EventArgs e){FitBrowserToMonitor(true);mouseNavigation=new BrowserMouseFilter(this,MoveHistory);WF.Application.AddMessageFilter(mouseNavigation);base.OnShown(e);}')
])
edit("ui-smoke/BrowserSmoke.csproj",[
('<Compile Include="../revit/BrowserIcons.cs" Link="BrowserIcons.cs"/>','<Compile Include="../revit/BrowserIcons.cs" Link="BrowserIcons.cs"/><Compile Include="../revit/BrowserNavigation.cs" Link="BrowserNavigation.cs"/>')
])
edit("ui-smoke/Program.cs",[
('        Application.EnableVisualStyles();',r'''        Application.EnableVisualStyles();
        var history=new BrowserHistory();
        history.Visit(@"C:\");history.Visit(@"D:\");history.Visit("@drives");
        Check(history.Move(-1)==@"D:\"&&history.Move(-1)==@"C:\"&&!history.CanBack,"back stack");
        Check(history.Move(1)==@"D:\"&&history.CanForward,"forward stack");
        history.Visit(@"E:\");Check(!history.CanForward&&history.Move(-1)==@"D:\","new branch clears forward");
        Check(BrowserMouseFilter.Direction(0x020C,1L<<16,0)==-1&&BrowserMouseFilter.Direction(0x020C,2L<<16,0)==1,"mouse XButton decoding");
        Check(BrowserMouseFilter.Direction(0x0319,0,1L<<16)==-1&&BrowserMouseFilter.Direction(0x0319,0,2L<<16)==1,"browser app command decoding");
        string temp=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"APX-Shortcut-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(temp);
        object shell=null,link=null;
        try{
            string lnk=System.IO.Path.Combine(temp,"Folder shortcut.lnk");
            var type=Type.GetTypeFromProgID("WScript.Shell",true);
            shell=Activator.CreateInstance(type);
            link=type.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{lnk});
            var lt=link.GetType();
            lt.InvokeMember("TargetPath",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{temp});
            lt.InvokeMember("Save",System.Reflection.BindingFlags.InvokeMethod,null,link,null);
            Check(string.Equals(BrowserShortcut.ReadTarget(lnk),temp,StringComparison.OrdinalIgnoreCase),"real Windows shortcut target");
        }finally{
            if(link!=null&&System.Runtime.InteropServices.Marshal.IsComObject(link))System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
            if(shell!=null&&System.Runtime.InteropServices.Marshal.IsComObject(shell))System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            System.IO.Directory.Delete(temp,true);
        }
        Console.WriteLine("PASS: shortcut target and browser navigation history.");
''')
])
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.1" in s;p.write_text(s.replace("1.14.1","1.14.2"),encoding="utf-8")
print("Applied V1.14.2 shortcuts and mouse navigation.")
