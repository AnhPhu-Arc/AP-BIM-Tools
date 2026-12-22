using System;
using System.Drawing;
using System.Linq;
using CadSheetExport;
using WF=System.Windows.Forms;

internal static class Program {
 static int checks;
 static void Check(bool condition,string message){if(!condition)throw new Exception(message);checks++;}
 static void Inside(WF.Control child,WF.Control parent,string what){
  var rect=parent.ClientRectangle;
  Check(child.Bounds.Left>=rect.Left&&child.Bounds.Top>=rect.Top&&child.Bounds.Right<=rect.Right+1&&child.Bounds.Bottom<=rect.Bottom+1,what+" outside parent "+child.Bounds+" / "+rect);
 }
 [STAThread]
 static void Main(){
  WF.Application.EnableVisualStyles();
  using(var form=new WF.Form{StartPosition=WF.FormStartPosition.Manual,Location=new Point(-3000,-3000),ShowInTaskbar=false,Font=new Font("Segoe UI",10),Size=new Size(600,800)}){
   var folder=new WF.TextBox();var browse=new WF.Button();var status=new WF.Label();var progress=new WF.ProgressBar();var export=new WF.Button();var cancel=new WF.Button();
   var ui=new ExportUiLayout(form,folder,browse,status,progress,export,cancel);
   for(int i=0;i<15;i++)ui.AddRow("Cấu hình "+i,new WF.TextBox{Text=new string('X',500)});
   string full=@"D:\Hồ sơ\"+string.Join("\\",Enumerable.Repeat("Thư mục dự án rất dài",30))+@"\PDF và DWG";
   folder.Text=full;status.Text="Tiến độ: "+full;
   form.Show();WF.Application.DoEvents();
   foreach(var size in new[]{new Size(600,800),new Size(420,620),new Size(380,540),new Size(740,700)}){
    form.ClientSize=size;form.PerformLayout();ui.Outer.PerformLayout();ui.Scroll.PerformLayout();ui.Footer.PerformLayout();WF.Application.DoEvents();
    Check(folder.Text==full,"full path unchanged");
    Check(!ui.Scroll.HorizontalScroll.Visible,"horizontal settings scroll at "+size);
    Check(ui.Scroll.VerticalScroll.Visible,"expected vertical settings scroll at "+size);
    Check(ui.Settings.Width<=ui.Scroll.ClientSize.Width,"settings width exceeds viewport");
    Inside(ui.Footer,ui.Outer,"footer");Inside(ui.FolderRow,ui.Footer,"folder row");
    Inside(folder,ui.FolderRow,"folder textbox");Inside(browse,ui.FolderRow,"browse");
    Inside(status,ui.Footer,"status");Inside(progress,ui.Footer,"progress");
    Inside(export,ui.ActionRow,"export");Inside(cancel,ui.ActionRow,"cancel");
    ui.Scroll.AutoScrollPosition=new Point(0,10000);WF.Application.DoEvents();
    Inside(ui.Footer,ui.Outer,"footer after vertical scroll");
    cancel.Text="Dừng sau Sheet này";folder.Enabled=false;export.Enabled=false;WF.Application.DoEvents();
    Inside(cancel,ui.ActionRow,"cancel during export");Inside(browse,ui.FolderRow,"browse during export");
    Check(folder.Text==full,"disabled textbox retains full path");
   }
   form.Close();
  }
  Console.WriteLine("PASS: "+checks+" WinForms responsive layout assertions.");
 }
}
