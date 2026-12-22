using System;
using System.Drawing;
using WF=System.Windows.Forms;

namespace CadSheetExport {
 internal sealed class ExportUiLayout {
  internal readonly WF.TableLayoutPanel Outer, Settings, Footer, FolderRow, ActionRow;
  internal readonly WF.Panel Scroll;
  readonly WF.ToolTip tips;
  readonly int line, controlHeight;
  int settingsHeight;
  internal ExportUiLayout(WF.Control parent,WF.TextBox folder,WF.Button browse,WF.Label status,WF.ProgressBar progress,WF.Button export,WF.Button cancel){
   line=Math.Max(16,parent.Font.Height);
   controlHeight=Math.Max(28,line+12);
   tips=new WF.ToolTip{AutoPopDelay=15000,InitialDelay=350,ReshowDelay=100,ShowAlways=true};
   parent.Disposed+=(s,e)=>tips.Dispose();
   Outer=Table(1);Outer.Dock=WF.DockStyle.Fill;Outer.RowCount=2;Outer.Margin=new WF.Padding(0);
   int footerHeight=(line+8)+controlHeight+(line+8)+18+(controlHeight+6)+16;
   Outer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));
   Outer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,footerHeight));
   Scroll=new WF.Panel{Dock=WF.DockStyle.Fill,Margin=new WF.Padding(0),AutoScroll=true};
   Settings=Table(1);Settings.Padding=new WF.Padding(12,8,8,8);Settings.Location=Point.Empty;Settings.Margin=new WF.Padding(0);
   settingsHeight=Settings.Padding.Vertical;Settings.Height=settingsHeight;
   Scroll.Controls.Add(Settings);
   Scroll.ClientSizeChanged+=(s,e)=>ResizeSettings();
   Footer=Table(1);Footer.Dock=WF.DockStyle.Fill;Footer.Padding=new WF.Padding(12,4,12,8);Footer.Margin=new WF.Padding(0);Footer.RowCount=5;
   Footer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,line+8));
   Footer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,controlHeight));
   Footer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,line+8));
   Footer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,18));
   Footer.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,controlHeight+6));
   var folderLabel=Label("Thư mục đầu ra (đường dẫn đầy đủ khi rê chuột)");
   Footer.Controls.Add(folderLabel,0,0);
   FolderRow=Table(2);FolderRow.ColumnStyles.Clear();
   FolderRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));
   FolderRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,Math.Max(88,line*5)));
   FolderRow.Dock=WF.DockStyle.Fill;FolderRow.Margin=new WF.Padding(0);
   folder.Multiline=false;folder.AutoSize=false;folder.WordWrap=false;folder.Dock=WF.DockStyle.Fill;folder.Margin=new WF.Padding(0,2,4,2);
   browse.Text="Chọn...";browse.AutoSize=false;browse.Dock=WF.DockStyle.Fill;browse.Margin=new WF.Padding(0,1,0,1);
   FolderRow.Controls.Add(folder,0,0);FolderRow.Controls.Add(browse,1,0);
   Footer.Controls.Add(FolderRow,0,1);
   tips.SetToolTip(browse,"Chọn thư mục lưu DWG");
   Action showFolder=()=>{tips.SetToolTip(folder,folder.Text);if(!folder.Focused){folder.SelectionStart=folder.TextLength;folder.SelectionLength=0;}};
   folder.TextChanged+=(s,e)=>showFolder();
   folder.Leave+=(s,e)=>showFolder();showFolder();
   status.AutoSize=false;status.AutoEllipsis=true;status.Dock=WF.DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.Margin=new WF.Padding(0);
   status.TextChanged+=(s,e)=>tips.SetToolTip(status,status.Text);
   tips.SetToolTip(status,status.Text);
   Footer.Controls.Add(status,0,2);
   progress.Dock=WF.DockStyle.Fill;progress.Margin=new WF.Padding(0,2,0,2);
   Footer.Controls.Add(progress,0,3);
   ActionRow=Table(2);ActionRow.ColumnStyles.Clear();
   ActionRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,54));
   ActionRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,46));
   ActionRow.Dock=WF.DockStyle.Fill;ActionRow.Margin=new WF.Padding(0,4,0,0);
   export.Text="XUẤT CAD";cancel.Text="Đóng";
   foreach(var button in new[]{export,cancel}){button.AutoSize=false;button.Dock=WF.DockStyle.Fill;button.Margin=new WF.Padding(0,1,4,1);}
   cancel.Margin=new WF.Padding(4,1,0,1);
   tips.SetToolTip(export,"Xuất hồ sơ CAD - One Click");tips.SetToolTip(cancel,"Đóng hoặc dừng quá trình xuất");
   ActionRow.Controls.Add(export,0,0);ActionRow.Controls.Add(cancel,1,0);
   Footer.Controls.Add(ActionRow,0,4);
   Outer.Controls.Add(Scroll,0,0);Outer.Controls.Add(Footer,0,1);
   parent.Controls.Add(Outer);ResizeSettings();
  }
  static WF.TableLayoutPanel Table(int columns){
   var t=new WF.TableLayoutPanel{ColumnCount=columns,RowCount=0,AutoSize=false,AutoScroll=false,GrowStyle=WF.TableLayoutPanelGrowStyle.AddRows,Margin=new WF.Padding(0)};
   for(int i=0;i<columns;i++)t.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100f/columns));
   return t;
  }
  static WF.Label Label(string text){
   return new WF.Label{Text=text,AutoSize=false,AutoEllipsis=true,Dock=WF.DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Margin=new WF.Padding(0)};
  }
  void ResizeSettings(){
   // Reserve scrollbar width even when the vertical scrollbar is hidden.
   // Child preferred widths (long names and paths) never determine pane width.
   int width=Math.Max(1,Scroll.ClientSize.Width-WF.SystemInformation.VerticalScrollBarWidth-2);
   if(Settings.Width!=width)Settings.Width=width;
   Scroll.AutoScrollMinSize=new Size(0,settingsHeight);
   Scroll.HorizontalScroll.Enabled=false;
  }
  internal void AddRow(string caption,WF.Control control){
   var label=Label(caption);tips.SetToolTip(label,caption);
   int row=Settings.RowCount;
   Settings.RowCount=row+2;
   Settings.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,line+9));
   Settings.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,controlHeight));
   control.AutoSize=false;control.Dock=WF.DockStyle.Fill;control.Margin=new WF.Padding(0,1,0,2);
   Settings.Controls.Add(label,0,row);Settings.Controls.Add(control,0,row+1);
   settingsHeight+=line+9+controlHeight;Settings.Height=settingsHeight;ResizeSettings();
  }
 }
 internal sealed class ExportSuccessDialog : WF.Form {
  internal readonly WF.Button OpenFolderButton, CloseButton;
  internal readonly WF.TextBox SummaryBox, FolderBox;
  internal readonly WF.TableLayoutPanel Root, ButtonRow;
  readonly Action<string> openAction;
  readonly string outputFolder;
  internal ExportSuccessDialog(string summary,string folder,Action<string> openFolder=null){
   outputFolder=folder??"";
   openAction=openFolder??DefaultOpenFolder;
   Text="Hoàn tất xuất CAD";
   Font=new Font("Segoe UI",10);
   AutoScaleMode=WF.AutoScaleMode.Font;
   StartPosition=WF.FormStartPosition.CenterParent;
   FormBorderStyle=WF.FormBorderStyle.Sizable;
   MaximizeBox=false;MinimizeBox=false;
   ClientSize=new Size(560,240);
   MinimumSize=new Size(440,210);
   int line=Math.Max(16,Font.Height);
   int btnH=Math.Max(34,line+16);
   Root=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new WF.Padding(14)};
   Root.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));
   Root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
   Root.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));
   Root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
   Root.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
   Root.RowStyles.Add(new WF.RowStyle(WF.SizeType.Absolute,btnH+12));
   Root.Controls.Add(new WF.Label{Text="Xuất CAD thành công:",AutoSize=true,Margin=new WF.Padding(0,0,0,4)},0,0);
   SummaryBox=new WF.TextBox{Text=summary??"",Multiline=true,ReadOnly=true,ScrollBars=WF.ScrollBars.Vertical,Dock=WF.DockStyle.Fill,BackColor=SystemColors.Window,Margin=new WF.Padding(0,0,0,8)};
   Root.Controls.Add(SummaryBox,0,1);
   Root.Controls.Add(new WF.Label{Text="Thư mục đầu ra:",AutoSize=true,Margin=new WF.Padding(0,0,0,2)},0,2);
   FolderBox=new WF.TextBox{Text=outputFolder,ReadOnly=true,Dock=WF.DockStyle.Fill,BackColor=SystemColors.Window,Margin=new WF.Padding(0,0,0,8)};
   Root.Controls.Add(FolderBox,0,3);
   ButtonRow=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new WF.Padding(0,4,0,0)};
   ButtonRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,52));
   ButtonRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,48));
   OpenFolderButton=new WF.Button{Text="Mở thư mục",Dock=WF.DockStyle.Fill,Margin=new WF.Padding(0,0,6,0),Enabled=!string.IsNullOrWhiteSpace(outputFolder)};
   CloseButton=new WF.Button{Text="Đóng",Dock=WF.DockStyle.Fill,Margin=new WF.Padding(6,0,0,0),DialogResult=WF.DialogResult.Cancel};
   OpenFolderButton.Click+=(s,e)=>{
    try{openAction(outputFolder);}catch(Exception ex){WF.MessageBox.Show(this,"Không mở được thư mục: "+ex.Message,"Mở thư mục",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Warning);}
    DialogResult=WF.DialogResult.OK;Close();
   };
   ButtonRow.Controls.Add(OpenFolderButton,0,0);
   ButtonRow.Controls.Add(CloseButton,1,0);
   Root.Controls.Add(ButtonRow,0,4);
   Controls.Add(Root);
   AcceptButton=OpenFolderButton;
   CancelButton=CloseButton;
  }
  static void DefaultOpenFolder(string path){
   if(string.IsNullOrWhiteSpace(path))return;
   System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe","\""+path+"\""){UseShellExecute=true});
  }
  internal static WF.DialogResult Show(WF.IWin32Window owner,string summary,string outputFolder,Action<string> openFolder=null){
   using(var dlg=new ExportSuccessDialog(summary,outputFolder,openFolder)){
    return owner==null?dlg.ShowDialog():dlg.ShowDialog(owner);
   }
  }
 }
}
