from pathlib import Path
import sys
root=Path(sys.argv[1])
p=root/"revit"/"NativeBrowser.cs"
s=p.read_text(encoding="utf-8-sig")
a=s.index("        static string DriveTitle(string path){")
b=s.index("        void OpenPlace(string path){",a)
s=s[:a]+s[b:]
a=s.index("        async void ShowDrives(){")
b=s.index("        protected override void Dispose",a)
s=s[:a]+r'''        WF.Timer driveLabelTimer;
        void StopDriveLabels(){
            if(driveLabelTimer!=null){driveLabelTimer.Stop();driveLabelTimer.Dispose();driveLabelTimer=null;}
        }
        void ShowDrives(){
            int request=++navRequest;StopDriveLabels();drivesMode=true;folder=null;folderBox.Text="This PC";ClearBrowser();
            try{
                // No volume or network queries before the rows are visible.
                var roots=DriveBrowser.Roots();
                var items=roots.Select(x=>new FileChoice{FullPath=x,Folder=true,Drive=true,DriveTitle=CadFormatPolicy.DriveName(x,"","Drive")}).ToArray();
                PresentFiles(items,null);
                SetStatus(items.Length==0?"No drives found.":"Double-click a drive to open it.");
                if(items.Length==0)return;
                var pending=items.ToDictionary(x=>x.FullPath,x=>DriveBrowser.Label(x.FullPath),StringComparer.OrdinalIgnoreCase);
                var deadline=System.Diagnostics.Stopwatch.StartNew();
                driveLabelTimer=new WF.Timer{Interval=120};
                driveLabelTimer.Tick+=(sender,args)=>{
                    if(IsDisposed||Disposing||request!=navRequest||!drivesMode){StopDriveLabels();return;}
                    foreach(WF.ListViewItem row in files.Items){
                        var item=row.Tag as FileChoice;
                        if(item==null||!pending.TryGetValue(item.FullPath,out var task)||!task.IsCompleted)continue;
                        if(task.Status==TaskStatus.RanToCompletion&&!string.IsNullOrEmpty(task.Result)){
                            item.DriveTitle=task.Result;row.Text=task.Result;
                        }
                        pending.Remove(item.FullPath);
                    }
                    if(pending.Count==0||deadline.ElapsedMilliseconds>=3500)StopDriveLabels();
                };
                driveLabelTimer.Start();
            }catch(System.Exception ex){StopDriveLabels();SetStatus("Cannot list drives: "+ex.Message,true);}
        }
'''+s[b:]
s=s.replace("int request=++navRequest;drivesMode=false;","int request=++navRequest;StopDriveLabels();drivesMode=false;")
s=s.replace("browserResourcesDisposed=true;navRequest++;","browserResourcesDisposed=true;navRequest++;StopDriveLabels();")
p.write_text(s,encoding="utf-8")
(root/"revit"/"DriveBrowser.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
namespace AP.Str.SmartImport {
internal static class DriveBrowser {
    [DllImport("kernel32.dll",SetLastError=true)]static extern uint GetLogicalDrives();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern uint GetDriveType(string root);
    static readonly object Gate=new object();
    static readonly Dictionary<string,Task<string>> Cache=new Dictionary<string,Task<string>>(StringComparer.OrdinalIgnoreCase);
    internal static string[] FromMask(uint mask){
        var roots=new List<string>();
        for(int i=0;i<26;i++)if((mask&(1u<<i))!=0)roots.Add(((char)('A'+i))+@":\");
        return roots.ToArray();
    }
    internal static string[] Roots(){
        uint mask=GetLogicalDrives();
        if(mask==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return FromMask(mask);
    }
    internal static Task<string> Label(string root){
        lock(Gate){
            if(Cache.TryGetValue(root,out var prior)&&!prior.IsCompleted)return prior;
            // A stuck provider can occupy at most one task per drive letter.
            var task=Task.Run(()=>ReadLabel(root));Cache[root]=task;return task;
        }
    }
    static string ReadLabel(string root){
        string label="",fallback="Drive";
        try{
            // Persistent mapped shares can be named without contacting servers.
            using(var k=Registry.CurrentUser.OpenSubKey(@"Network\"+root.Substring(0,1))){
                var remote=k?.GetValue("RemotePath") as string;
                if(!string.IsNullOrWhiteSpace(remote)){
                    label=Path.GetFileName(remote.TrimEnd('\\','/'));
                    return CadFormatPolicy.DriveName(root,label,"Network Drive");
                }
            }
            switch(GetDriveType(root)){
                case 2:fallback="Removable Disk";break;
                case 3:fallback="Local Disk";label=new DriveInfo(root).VolumeLabel;break;
                case 4:fallback="Network Drive";break;
                case 5:fallback="Optical Drive";break;
                case 6:fallback="RAM Disk";break;
            }
        }catch{}
        // Never query IsReady or VolumeLabel on network/removable/optical drives.
        return CadFormatPolicy.DriveName(root,label,fallback);
    }
}
}
''',encoding="utf-8")
# Windows test uses the real drive enumeration and non-blocking label service.
p=root/"ui-smoke"/"BrowserSmoke.csproj"
s=p.read_text(encoding="utf-8")
anchor='<Compile Include="../revit/BrowserIcons.cs" Link="BrowserIcons.cs"/>'
assert s.count(anchor)==1
s=s.replace(anchor,anchor+'<Compile Include="../revit/DriveBrowser.cs" Link="DriveBrowser.cs"/><Compile Include="../revit/CadFormatPolicy.cs" Link="CadFormatPolicy.cs"/>')
p.write_text(s,encoding="utf-8")
p=root/"ui-smoke"/"Program.cs"
s=p.read_text(encoding="utf-8")
anchor="        Application.EnableVisualStyles();"
assert s.count(anchor)==1
s=s.replace(anchor,anchor+r'''
        var synthetic=DriveBrowser.FromMask((1u<<2)|(1u<<3)|(1u<<25));
        Check(synthetic.Length==3&&synthetic[0]==@"C:\"&&synthetic[2]==@"Z:\","drive bitmask parsing");
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var roots=DriveBrowser.Roots();
        Check(roots.Length>0,"Windows logical drive enumeration");
        foreach(var drive in roots){
            Check(drive.Length==3,"drive root format");
            DriveBrowser.Label(drive);
        }
        Check(clock.ElapsedMilliseconds<2000,"drive list or label dispatch blocked UI");
        Console.WriteLine("PASS: drive roots available without awaiting label queries.");
''')
p.write_text(s,encoding="utf-8")
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.0" in s;p.write_text(s.replace("1.14.0","1.14.1"),encoding="utf-8")
print("Applied V1.14.1 nonblocking drive listing.")
