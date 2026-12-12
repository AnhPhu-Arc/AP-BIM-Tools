from pathlib import Path
import sys
root=Path(sys.argv[1])
p=root/"revit"/"ImportSettings.cs"
s=p.read_text(encoding="utf-8-sig")
def change(old,new):
    global s
    assert s.count(old)==1,old[:160]
    s=s.replace(old,new,1)
# Never allow the preferred width of a path or filename to size the form.
change('readonly WF.TextBox folderBox=new WF.TextBox{Dock=WF.DockStyle.Fill};','readonly WF.TextBox folderBox=new WF.TextBox{Dock=WF.DockStyle.Fill,Multiline=false,WordWrap=false,AutoSize=true};')
change('Dock=WF.DockStyle.Fill,AutoSize=true,ColumnCount=6','Dock=WF.DockStyle.Fill,AutoSize=false,ColumnCount=6')
change('root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));','root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));root.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,34));')
change('for(int i=1;i<6;i++)nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.AutoSize));','for(int i=1;i<6;i++)nav.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,i==3?84:62));')
change('Controls.Add(root);AcceptButton=ok;CancelButton=cancel;','ConfigureBoundedLayout(root,nav);AcceptButton=ok;CancelButton=cancel;')
p.write_text(s,encoding="utf-8")

p=root/"revit"/"NativeBrowser.cs"
s=p.read_text(encoding="utf-8-sig")
change('bool drivesMode;','bool drivesMode,compactBrowser;Action resizeBrowserColumns;')
change('files.Columns[0].Width=Math.Max(155,files.ClientSize.Width-109);\n                places.Columns[0].Width=Math.Max(88,places.ClientSize.Width-4);','int available=Math.Max(1,files.ClientSize.Width-WF.SystemInformation.VerticalScrollBarWidth-5);\n                int typeWidth=compactBrowser||available<240?0:Math.Min(95,available/3);\n                files.Columns[1].Width=typeWidth;files.Columns[0].Width=Math.Max(1,available-typeWidth);\n                places.Columns[0].Width=Math.Max(1,places.ClientSize.Width-WF.SystemInformation.VerticalScrollBarWidth-5);')
change('files.SizeChanged+=(s,e)=>ResizeColumns();','resizeBrowserColumns=ResizeColumns;files.SizeChanged+=(s,e)=>ResizeColumns();')
change('void ToggleBrowserView(){files.View=files.View==WF.View.Details?WF.View.List:WF.View.Details;}','void ToggleBrowserView(){compactBrowser=!compactBrowser;files.HeaderStyle=compactBrowser?WF.ColumnHeaderStyle.None:WF.ColumnHeaderStyle.Nonclickable;resizeBrowserColumns?.Invoke();}')
change('navRequest++;files.SmallImageList=null;','navRequest++;browserTips.Dispose();files.SmallImageList=null;')
p.write_text(s,encoding="utf-8")

(root/"revit"/"BoundedBrowserLayout.cs").write_text(r'''using System;
using Drawing=System.Drawing;
using WF=System.Windows.Forms;

namespace AP.Str.SmartImport {
public partial class ImportCommand {
    sealed partial class SettingsForm {
        readonly WF.ToolTip browserTips=new WF.ToolTip{AutoPopDelay=12000,InitialDelay=450,ReshowDelay=150,ShowAlways=true};
        WF.Panel browserHost;
        WF.TableLayoutPanel browserRoot;
        bool adjustingBrowserLayout;
        void ConfigureBoundedLayout(WF.TableLayoutPanel root,WF.TableLayoutPanel nav){
            browserRoot=root;
            browserHost=new WF.Panel{Dock=WF.DockStyle.Fill,AutoScroll=true};
            root.Dock=WF.DockStyle.None;
            root.Anchor=WF.AnchorStyles.Top|WF.AnchorStyles.Left;
            root.AutoSize=false;
            browserHost.Controls.Add(root);Controls.Add(browserHost);
            browserHost.Resize+=(s,e)=>LayoutBrowserContent();
            // Keep every full value in its original control or backing model.
            // Only native visual clipping/scrolling is applied.
            void Tip(WF.Control c){browserTips.SetToolTip(c,c.Text);c.TextChanged+=(s,e)=>browserTips.SetToolTip(c,c.Text);}
            Tip(folderBox);Tip(summary);Tip(status);Tip(selectedFile);Tip(target);
            foreach(var combo in new[]{colors,layers,units,position,target}){
                var box=combo;box.DropDown+=(s,e)=>{
                    box.DropDownWidth=Math.Max(1,Math.Min(box.Width,WF.Screen.FromControl(this).WorkingArea.Width-32));
                };
            }
            // The filename and status labels already use AutoEllipsis and fixed rows.
            // The editable address bar scrolls horizontally, with Ctrl+A/C retaining the full path.
            folderBox.KeyDown+=(s,e)=>{if(e.Control&&e.KeyCode==WF.Keys.A){folderBox.SelectAll();e.Handled=true;e.SuppressKeyPress=true;}};
        }
        Drawing.Size ContentMinimum(){
            // Scale a logical minimum with font scaling and actual control sizes.
            double scale=Math.Max(1.0,Font.Height/15.0);
            return new Drawing.Size((int)Math.Ceiling(900*scale),(int)Math.Ceiling(520*scale));
        }
        void LayoutBrowserContent(){
            if(adjustingBrowserLayout||browserHost==null||browserRoot==null||browserHost.ClientSize.Width<=0)return;
            adjustingBrowserLayout=true;
            try{
                var min=ContentMinimum();
                var available=browserHost.ClientSize;
                int v=WF.SystemInformation.VerticalScrollBarWidth,h=WF.SystemInformation.HorizontalScrollBarHeight;
                var size=FileBrowserPolicy.ContentSize(available.Width,available.Height,min.Width,min.Height,v,h);
                browserHost.AutoScrollMinSize=min;
                browserRoot.Size=new Drawing.Size(size[0],size[1]);
                browserRoot.Location=browserHost.AutoScrollPosition;
            }finally{adjustingBrowserLayout=false;}
        }
        void FitBrowserToMonitor(bool center){
            var work=WF.Screen.FromControl(this).WorkingArea;
            int margin=Math.Min(12,Math.Min(work.Width,work.Height)/20);
            var area=Drawing.Rectangle.Inflate(work,-margin,-margin);
            var min=MinimumSize;
            // On high DPI / small screens, internal scrolling is preferable to
            // a minimum window size larger than the available desktop.
            MinimumSize=new Drawing.Size(Math.Min(min.Width,area.Width),Math.Min(min.Height,area.Height));
            int w=Math.Min(Width,area.Width),h=Math.Min(Height,area.Height);
            int x=center?area.Left+(area.Width-w)/2:Math.Max(area.Left,Math.Min(Left,area.Right-w));
            int y=center?area.Top+(area.Height-h)/2:Math.Max(area.Top,Math.Min(Top,area.Bottom-h));
            Bounds=new Drawing.Rectangle(x,y,w,h);
            LayoutBrowserContent();
        }
        protected override void OnShown(EventArgs e){FitBrowserToMonitor(true);base.OnShown(e);}
        protected override void OnResizeEnd(EventArgs e){base.OnResizeEnd(e);if(WindowState==WF.FormWindowState.Normal)FitBrowserToMonitor(false);}
    }
}
}
''',encoding="utf-8")
p=root/"revit"/"FileBrowserPolicy.cs"
s=p.read_text(encoding="utf-8")
anchor="    internal static bool IsDwg("
assert s.count(anchor)==1
s=s.replace(anchor,'''    internal static int[] ContentSize(int width,int height,int minimumWidth,int minimumHeight,int vbar,int hbar){
        bool vertical=height<minimumHeight,horizontal=width<minimumWidth;
        for(int i=0;i<2;i++){
            vertical=vertical||height-(horizontal?hbar:0)<minimumHeight;
            horizontal=horizontal||width-(vertical?vbar:0)<minimumWidth;
        }
        return new[]{Math.Max(minimumWidth,width-(vertical?vbar:0)),Math.Max(minimumHeight,height-(horizontal?hbar:0))};
    }
'''+anchor)
p.write_text(s,encoding="utf-8")
p=root/"tests"/"Program.cs"
s=p.read_text(encoding="utf-8")
anchor="        TestImportPreferences();"
assert s.count(anchor)==1
s=s.replace(anchor,anchor+'''
        var normalLayout=AP.Str.SmartImport.FileBrowserPolicy.ContentSize(1200,700,900,520,17,17);
        Check(normalLayout[0]==1200&&normalLayout[1]==700,"browser fits normal screen");
        var compactLayout=AP.Str.SmartImport.FileBrowserPolicy.ContentSize(800,480,900,520,17,17);
        Check(compactLayout[0]==900&&compactLayout[1]==520,"browser scrolls on compact screen");
        var edgeLayout=AP.Str.SmartImport.FileBrowserPolicy.ContentSize(910,510,900,520,17,17);
        Check(edgeLayout[0]==900&&edgeLayout[1]==520,"browser accounts for both scrollbars");
        string longPath=@"D:\\"+new string('a',180)+@"\\Hồ sơ kỹ thuật rất dài.dwg";
        Check(AP.Str.SmartImport.FileBrowserPolicy.IsDwg(longPath)&&AP.Str.SmartImport.FileBrowserPolicy.DisplayName(longPath)=="Hồ sơ kỹ thuật rất dài.dwg","browser long Unicode path keeps filename");
''')
# The inserted Windows verbatim literals may have doubled separators; Windows accepts these.
p.write_text(s,encoding="utf-8")
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file
    s=p.read_text(encoding="utf-8-sig")
    assert "1.13.2" in s
    p.write_text(s.replace("1.13.2","1.13.3"),encoding="utf-8")
print("Applied V1.13.3 bounded file browser, preserving full paths and import engine.")
