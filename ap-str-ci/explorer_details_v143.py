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

write("revit/BrowserDetails.cs",r'''using System;
using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using WF=System.Windows.Forms;
namespace AP.Str.SmartImport {
internal sealed class BrowserDetails {
    internal string Name,Type,Path;
    internal bool Folder,Drive;
    internal DateTime? Modified;
    internal long? Bytes;
}
internal sealed class BrowserDetailsComparer:IComparer {
    readonly int column;
    readonly bool descending;
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int StrCmpLogicalW(string a,string b);
    internal BrowserDetailsComparer(int column,bool descending){this.column=column;this.descending=descending;}
    static int Natural(string a,string b){
        try{return Math.Sign(StrCmpLogicalW(a??"",b??""));}
        catch{return Math.Sign(StringComparer.CurrentCultureIgnoreCase.Compare(a,b));}
    }
    static int NullableCompare<T>(T? a,T? b,bool desc) where T:struct,IComparable<T>{
        if(!a.HasValue||!b.HasValue)return a.HasValue?-1:b.HasValue?1:0;
        return Math.Sign(a.Value.CompareTo(b.Value))*(desc?-1:1);
    }
    internal int CompareDetails(BrowserDetails a,BrowserDetails b){
        if(a.Folder!=b.Folder)return a.Folder?-1:1;
        int c;
        switch(column){
            case 1:c=Natural(a.Type,b.Type)*(descending?-1:1);break;
            case 2:c=NullableCompare(a.Modified,b.Modified,descending);break;
            case 3:c=NullableCompare(a.Bytes,b.Bytes,descending);break;
            default:c=Natural(a.Name,b.Name)*(descending?-1:1);break;
        }
        if(c!=0)return c;
        c=Natural(a.Name,b.Name);return c!=0?c:StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path);
    }
    public int Compare(object a,object b){
        return CompareDetails(Details((WF.ListViewItem)a),Details((WF.ListViewItem)b));
    }
    static BrowserDetails Details(WF.ListViewItem item){
        // The ListViewItem retains the actual FileChoice in Tag; use the
        // metadata lookup registered by the caller, not formatted text.
        return Lookup(item);
    }
    internal Func<WF.ListViewItem,BrowserDetails> Lookup{get;set;}
    internal static string SizeText(long? bytes){
        if(!bytes.HasValue)return "";
        if(bytes.Value==0)return "0 KB";
        if(bytes.Value<1024L*1024)return Math.Ceiling(bytes.Value/1024.0).ToString("N0",CultureInfo.CurrentCulture)+" KB";
        if(bytes.Value<1024L*1024*1024)return (bytes.Value/(1024.0*1024)).ToString("N1",CultureInfo.CurrentCulture)+" MB";
        return (bytes.Value/(1024.0*1024*1024)).ToString("N1",CultureInfo.CurrentCulture)+" GB";
    }
}
internal static class BrowserLayoutPolicy {
    internal static int ClampWidth(int n)=>Math.Max(56,Math.Min(1200,n));
    internal static int[] Widths(string value){
        int[] defaults={260,100,155,100};
        var parts=(value??"").Split(',');
        if(parts.Length!=4)return defaults;
        for(int i=0;i<4;i++)if(int.TryParse(parts[i],out int v))defaults[i]=ClampWidth(v);
        return defaults;
    }
    internal static int Number(string value,int fallback,int min,int max){
        return int.TryParse(value,out int n)?Math.Max(min,Math.Min(max,n)):fallback;
    }
    internal static int SplitDistance(int width,int splitter,int percent,int left,int right){
        int usable=Math.Max(0,width-splitter);
        if(usable<left+right)return -1;
        return Math.Max(left,Math.Min(usable-right,usable*percent/100));
    }
}
}
''')
# Fix comparer lookup to instance method.
p=root/"revit"/"BrowserDetails.cs";s=p.read_text(encoding="utf-8");p.write_text(s.replace("static BrowserDetails Details(WF.ListViewItem item)","BrowserDetails Details(WF.ListViewItem item)"),encoding="utf-8")
edit("revit/ImportPreferences.cs",[
('internal string FileFilter="All supported CAD formats";','internal string FileFilter="All supported CAD formats";\n    internal string BrowserWidths="260,100,155,100",BrowserSort="0",BrowserMainSplit="54",BrowserNavSplit="25";\n    internal bool BrowserDescending=false;'),
('FileFilter=Get("fileFilter","All supported CAD formats"),','FileFilter=Get("fileFilter","All supported CAD formats"),BrowserWidths=Get("browserWidths","260,100,155,100"),BrowserSort=Get("browserSort","0"),BrowserMainSplit=Get("browserMainSplit","54"),BrowserNavSplit=Get("browserNavSplit","25"),BrowserDescending=Flag("browserDescending",false),'),
('new XElement("fileFilter",FileFilter),','new XElement("fileFilter",FileFilter),new XElement("browserWidths",BrowserWidths),new XElement("browserSort",BrowserSort),new XElement("browserMainSplit",BrowserMainSplit),new XElement("browserNavSplit",BrowserNavSplit),new XElement("browserDescending",BrowserDescending),')
])
edit("revit/ImportSettings.cs",[
('internal string FullPath,DriveTitle,DisplayTitle;internal bool Folder,Drive,Shortcut;','internal string FullPath,DriveTitle,DisplayTitle;internal bool Folder,Drive,Shortcut;\n        internal DateTime? Modified;internal long? Bytes;'),
('HeaderStyle=WF.ColumnHeaderStyle.Nonclickable','HeaderStyle=WF.ColumnHeaderStyle.Clickable'),
('root.Controls.Add(left,0,2);',''),
('root.Controls.Add(grid,1,2);','var split=CreatePaneSplit(left,grid,true);root.Controls.Add(split,0,2);root.SetColumnSpan(split,2);'),
('Preferences=new ImportPreferences{FileFilter=', 'Preferences=new ImportPreferences{BrowserWidths=string.Join(",",detailWidths),BrowserSort=sortColumn.ToString(),BrowserDescending=sortDescending,BrowserMainSplit=mainPercent.ToString(),BrowserNavSplit=navPercent.ToString(),FileFilter=')
])
edit("revit/NativeBrowser.cs",[
('files.Columns.Add("Name",250);files.Columns.Add("Type",95);','ConfigureDetails();'),
('int available=Math.Max(1,files.ClientSize.Width-WF.SystemInformation.VerticalScrollBarWidth-5);\n                int typeWidth=compactBrowser||available<240?0:Math.Min(95,available/3);\n                files.Columns[1].Width=typeWidth;files.Columns[0].Width=Math.Max(1,available-typeWidth);','ResizeDetailColumns();'),
('void ToggleBrowserView(){compactBrowser=!compactBrowser;files.HeaderStyle=compactBrowser?WF.ColumnHeaderStyle.None:WF.ColumnHeaderStyle.Nonclickable;resizeBrowserColumns?.Invoke();}','void ToggleBrowserView(){compactBrowser=!compactBrowser;files.HeaderStyle=compactBrowser?WF.ColumnHeaderStyle.None:WF.ColumnHeaderStyle.Clickable;resizeBrowserColumns?.Invoke();}'),
('layout.Controls.Add(places,0,0);layout.Controls.Add(files,1,0);layout.Controls.Add(filterBar,1,1);\n            ResizeColumns();return layout;','''var browserRight=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=new WF.Padding(0)};
            browserRight.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));browserRight.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
            browserRight.Controls.Add(files,0,0);browserRight.Controls.Add(filterBar,0,1);
            var browserSplit=CreatePaneSplit(places,browserRight,false);
            ResizeColumns();return browserSplit;'''),
('item.SubItems.Add(x.Shortcut?"Shortcut":x.Drive?"Drive":x.Folder?"File folder":(CadFormatPolicy.Find(x.FullPath)?.Name??"File"));return item;',
'''item.SubItems.Add(DetailsOf(x).Type);
                    item.SubItems.Add(x.Modified.HasValue?x.Modified.Value.ToLocalTime().ToString("g"):"");
                    item.SubItems.Add(BrowserDetailsComparer.SizeText(x.Bytes));return item;'''),
('files.Items.AddRange(rows);','files.Items.AddRange(rows);ApplyDetailSort();'),
('var dirs=Directory.EnumerateDirectories(path).Where(x=>assets||!FileBrowserPolicy.IsAssetFolder(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x,Folder=true});\n                    var dwgs=Directory.EnumerateFiles(path).Where(x=>BrowserShortcut.IsLink(x)||(CadFormatPolicy.Matches(x,filter,supportedFormats)&&(filter==CadFormatPolicy.All||!FileBrowserPolicy.IsTemporaryDwg(x)))).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x,Shortcut=BrowserShortcut.IsLink(x),DisplayTitle=BrowserShortcut.IsLink(x)?Path.GetFileNameWithoutExtension(x):null});\n                    var entries=dirs.Concat(dwgs).ToList();','''var entries=new List<FileChoice>();
                    foreach(var info in new DirectoryInfo(path).EnumerateFileSystemInfos()){
                        string x=info.FullName;bool directory=info is DirectoryInfo;
                        bool shortcut=!directory&&BrowserShortcut.IsLink(x);
                        if(directory?(!assets&&FileBrowserPolicy.IsAssetFolder(x)):(!shortcut&&(!CadFormatPolicy.Matches(x,filter,supportedFormats)||(filter!=CadFormatPolicy.All&&FileBrowserPolicy.IsTemporaryDwg(x)))))continue;
                        var choice=new FileChoice{FullPath=x,Folder=directory,Shortcut=shortcut,DisplayTitle=shortcut?Path.GetFileNameWithoutExtension(x):null};
                        try{choice.Modified=info.LastWriteTimeUtc;if(info is FileInfo file)choice.Bytes=file.Length;}catch{}
                        entries.Add(choice);
                    }'''),
('item.DriveTitle=task.Result;row.Text=task.Result;','item.DriveTitle=task.Result;row.Text=task.Result;'),
])
write("revit/ResizableBrowser.cs",r'''using System;
using System.Linq;
using Drawing=System.Drawing;
using WF=System.Windows.Forms;
namespace AP.Str.SmartImport {
public partial class ImportCommand {
    sealed partial class SettingsForm {
        int[] detailWidths;
        int sortColumn,mainPercent=54,navPercent=25;
        bool sortDescending,changingColumns;
        readonly string[] detailHeaders={"Name","Type","Date modified","Size"};
        void ConfigureDetails(){
            detailWidths=BrowserLayoutPolicy.Widths(prefs.BrowserWidths);
            sortColumn=BrowserLayoutPolicy.Number(prefs.BrowserSort,0,0,3);
            sortDescending=prefs.BrowserDescending;
            mainPercent=BrowserLayoutPolicy.Number(prefs.BrowserMainSplit,54,25,80);
            navPercent=BrowserLayoutPolicy.Number(prefs.BrowserNavSplit,25,10,60);
            for(int i=0;i<4;i++)files.Columns.Add(detailHeaders[i],detailWidths[i]);
            files.Columns[3].TextAlign=WF.HorizontalAlignment.Right;
            files.ColumnClick+=(s,e)=>{
                if(e.Column<0||e.Column>3||compactBrowser)return;
                if(sortColumn==e.Column)sortDescending=!sortDescending;
                else{sortColumn=e.Column;sortDescending=false;}
                ApplyDetailSort();
            };
            files.ColumnWidthChanging+=(s,e)=>{
                if(changingColumns)return;
                if(e.ColumnIndex<0||e.ColumnIndex>=4)return;
                int width=compactBrowser?Math.Max(56,e.NewWidth):BrowserLayoutPolicy.ClampWidth(e.NewWidth);
                if(compactBrowser&&e.ColumnIndex!=0)width=0;
                if(e.NewWidth!=width){e.Cancel=true;e.NewWidth=width;}
            };
            files.ColumnWidthChanged+=(s,e)=>{
                if(!changingColumns&&!compactBrowser&&e.ColumnIndex>=0&&e.ColumnIndex<4)
                    detailWidths[e.ColumnIndex]=BrowserLayoutPolicy.ClampWidth(files.Columns[e.ColumnIndex].Width);
            };
            ApplyDetailSort();
        }
        void ResizeDetailColumns(){
            if(detailWidths==null||files.Columns.Count!=4||changingColumns)return;
            changingColumns=true;
            try{
                for(int i=0;i<4;i++){
                    int width=compactBrowser?(i==0?Math.Max(56,files.ClientSize.Width-WF.SystemInformation.VerticalScrollBarWidth-6):0):detailWidths[i];
                    if(files.Columns[i].Width!=width)files.Columns[i].Width=width;
                }
            }finally{changingColumns=false;}
        }
        BrowserDetails DetailsOf(FileChoice x){
            return new BrowserDetails{Name=x.ToString(),Path=x.FullPath,Folder=x.Folder,Drive=x.Drive,Modified=x.Modified,Bytes=x.Bytes,
                Type=x.Shortcut?"Shortcut":x.Drive?"Drive":x.Folder?"File folder":(CadFormatPolicy.Find(x.FullPath)?.Name??"File")};
        }
        void ApplyDetailSort(){
            if(files.Columns.Count!=4)return;
            for(int i=0;i<4;i++)files.Columns[i].Text=detailHeaders[i]+(i==sortColumn?(sortDescending?" \u25BC":" \u25B2"):"");
            files.ListViewItemSorter=new BrowserDetailsComparer(sortColumn,sortDescending){Lookup=row=>DetailsOf((FileChoice)row.Tag)};
            files.Sort();
        }
        WF.SplitContainer CreatePaneSplit(WF.Control left,WF.Control right,bool main){
            var split=new WF.SplitContainer{Dock=WF.DockStyle.Fill,Orientation=WF.Orientation.Vertical,SplitterWidth=6,Margin=new WF.Padding(0),BackColor=Drawing.Color.Gainsboro};
            split.Panel1.BackColor=split.Panel2.BackColor=SystemColorsProxy();
            split.Panel1.Controls.Add(left);split.Panel2.Controls.Add(right);
            bool sizing=false,ready=false;int lastWidth=-1;
            void Fit(){
                if(sizing||split.Width<=0)return;
                int leftMin=main?280:88,rightMin=main?320:145;
                int distance=BrowserLayoutPolicy.SplitDistance(split.Width,split.SplitterWidth,main?mainPercent:navPercent,leftMin,rightMin);
                if(distance<0)return;
                if(ready&&lastWidth==split.Width)return;
                sizing=true;
                try{
                    // Reset constraints first: a previous large distance must not
                    // prevent fitting after a monitor or DPI change.
                    split.Panel1MinSize=0;split.Panel2MinSize=0;
                    split.SplitterDistance=distance;
                    split.Panel1MinSize=leftMin;split.Panel2MinSize=rightMin;
                    lastWidth=split.Width;ready=true;
                }finally{sizing=false;}
            }
            split.SizeChanged+=(s,e)=>Fit();
            split.HandleCreated+=(s,e)=>Fit();
            split.SplitterMoved+=(s,e)=>{
                if(sizing||!ready||split.Width!=lastWidth)return;
                int percent=(int)Math.Round(100.0*split.SplitterDistance/Math.Max(1,split.Width-split.SplitterWidth));
                if(main)mainPercent=BrowserLayoutPolicy.Number(percent.ToString(),54,25,80);
                else navPercent=BrowserLayoutPolicy.Number(percent.ToString(),25,10,60);
            };
            return split;
        }
        static Drawing.Color SystemColorsProxy()=>Drawing.SystemColors.Control;
    }
}
}
''')
# Avoid keeping unused original layout that might size children; the new split is sole parent.
edit("revit/NativeBrowser.cs",[
('var layout=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=2,RowCount=2,Margin=new WF.Padding(0)};\n            layout.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,124));layout.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));\n            layout.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));layout.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));',''),
])
edit("ui-smoke/BrowserSmoke.csproj",[
('<Compile Include="../revit/BrowserNavigation.cs" Link="BrowserNavigation.cs"/>','<Compile Include="../revit/BrowserNavigation.cs" Link="BrowserNavigation.cs"/><Compile Include="../revit/BrowserDetails.cs" Link="BrowserDetails.cs"/>')
])
edit("ui-smoke/Program.cs",[
('        Application.EnableVisualStyles();',r'''        Application.EnableVisualStyles();
        var small=new BrowserDetails{Name="FU-2.dwg",Bytes=900,Modified=new DateTime(2026,1,1)};
        var large=new BrowserDetails{Name="FU-10.dwg",Bytes=100000,Modified=new DateTime(2026,2,1)};
        var folderDetails=new BrowserDetails{Name="Folder",Folder=true};
        Check(new BrowserDetailsComparer(0,false).CompareDetails(small,large)<0,"natural name sorting");
        Check(new BrowserDetailsComparer(3,false).CompareDetails(small,large)<0&&new BrowserDetailsComparer(3,true).CompareDetails(small,large)>0,"numeric size sorting");
        Check(new BrowserDetailsComparer(2,true).CompareDetails(small,large)>0,"chronological date sorting");
        Check(new BrowserDetailsComparer(3,true).CompareDetails(folderDetails,large)<0,"folders first");
        Check(BrowserLayoutPolicy.Widths("1,100,155,99999")[0]==56&&BrowserLayoutPolicy.Widths("1,100,155,99999")[3]==1200,"bounded widths");
        Check(BrowserLayoutPolicy.SplitDistance(900,6,90,280,320)==574,"splitter clamp");
        Check(BrowserLayoutPolicy.SplitDistance(200,6,50,280,320)==-1,"small split guard");
        using(var detailForm=new Form{Size=new Size(1000,650),ShowInTaskbar=false})
        using(var panes=new SplitContainer{Dock=DockStyle.Fill})
        using(var details=new ListView{Dock=DockStyle.Fill,View=View.Details,HeaderStyle=ColumnHeaderStyle.Clickable}){
            detailForm.Controls.Add(panes);panes.Panel1.Controls.Add(details);
            foreach(var h in new[]{"Name","Type","Date modified","Size"})details.Columns.Add(h,120);
            var first=new ListViewItem("FU-2.dwg"){Tag=small};var second=new ListViewItem("FU-10.dwg"){Tag=large};
            details.Items.AddRange(new[]{first,second});
            detailForm.Show();Application.DoEvents();
            panes.SplitterDistance=450;details.Columns[0].Width=280;
            details.ListViewItemSorter=new BrowserDetailsComparer(3,true){Lookup=row=>(BrowserDetails)row.Tag};details.Sort();
            Check(details.Items[0]==second&&details.Columns[0].Width==280&&panes.SplitterDistance==450,"native detail sort and resizing");
            detailForm.Close();
        }
        Console.WriteLine("PASS: Explorer column sort, numeric/date order, bounded pane and column resizing.");
''')
])
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.2" in s;p.write_text(s.replace("1.14.2","1.14.3"),encoding="utf-8")
print("Applied V1.14.3 Explorer details, sorting, resizable panes and remembered layout.")
