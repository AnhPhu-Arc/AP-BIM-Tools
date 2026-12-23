using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using WF=System.Windows.Forms;
namespace CadSheetExport {
 public class App : IExternalApplication {
  private const string TabName = "AP-GEN";
  private const string PanelName = "CAD Export";
  private const string ButtonName = "AP_CADSheetExport";
  public Result OnStartup(UIControlledApplication a) {
   try { a.CreateRibbonTab("AP-GEN"); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }

   try {
    // AP-BIM Tools loads first (manifest sorted before zzz.AP...).
    // Do not create AP-GEN: the base AP application owns that tab.
    var panels = a.GetRibbonPanels(TabName);
    var p = panels.FirstOrDefault(x => x.Name == PanelName) ?? a.CreateRibbonPanel(TabName, PanelName);
    if (p.GetItems().Any(x => x.Name == ButtonName)) return Result.Succeeded;
    var data = new PushButtonData(ButtonName, "CAD Sheet\nExport", Assembly.GetExecutingAssembly().Location, typeof(Command).FullName) {
     Image = LoadIcon(16), LargeImage = LoadIcon(32),
     ToolTip = "AP-BIM Tools | Xuất DWG + Sheet Set",
     LongDescription = "Xuất Sheet hoặc Print Set, cấu hình DWG, đặt tên theo parameter, gộp Layout/Model, đóng gói Links và tạo DST tự động."
    };
    p.AddItem(data);
    return Result.Succeeded;
   } catch (Exception ex) {
    // Do not fall back to Add-Ins or create another AP tab.
    TaskDialog.Show("AP CAD Export", "Không thể tích hợp vào tab AP-GEN. Kiểm tra AP-BIM Tools đã được cài và nạp trước module CAD.\n" + ex.Message);
    return Result.Failed;
   }
  }
  private static System.Windows.Media.ImageSource LoadIcon(int size) {
   string name = "CadSheetExport.Resources.CadExport" + size + ".png";
   using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) {
    if (stream == null) throw new InvalidOperationException("Missing ribbon icon: " + name);
    var icon = new System.Windows.Media.Imaging.BitmapImage();
    icon.BeginInit(); icon.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
    icon.StreamSource = stream; icon.EndInit(); icon.Freeze(); return icon;
   }
  }
  public Result OnShutdown(UIControlledApplication a)=>Result.Succeeded;
 }
 [Transaction(TransactionMode.ReadOnly)]
 public class Command : IExternalCommand {
  public Result Execute(ExternalCommandData data,ref string message,ElementSet elements) {
   try { var doc=data.Application.ActiveUIDocument?.Document; if(doc==null||doc.IsFamilyDocument) {TaskDialog.Show("CAD Sheet Export","Mở project Revit trước.");return Result.Cancelled;}
    using(var f=new ExportForm(doc)) f.ShowDialog(); return Result.Succeeded;
   } catch(Exception e){message=e.ToString();return Result.Failed;}
  }
 }
 internal sealed class ExportForm : WF.Form {
  readonly Document doc; readonly List<ViewSheet> all; List<ViewSheet> current=new List<ViewSheet>(); readonly HashSet<ElementId> selected=new HashSet<ElementId>(); bool loading;
  readonly WF.ComboBox source=new WF.ComboBox(),setup=new WF.ComboBox(),version=new WF.ComboBox();
  readonly WF.TextBox search=new WF.TextBox(),folder=new WF.TextBox(),rule=new WF.TextBox(),combined=new WF.TextBox(),setName=new WF.TextBox();
  readonly WF.CheckBox xref=new WF.CheckBox(),dst=new WF.CheckBox(); readonly WF.ComboBox mode=new WF.ComboBox(),cadHost=new WF.ComboBox(); readonly WF.NumericUpDown columns=new WF.NumericUpDown{Minimum=1,Maximum=30,Value=5},gap=new WF.NumericUpDown{Minimum=0,Maximum=100000,Value=50},gapY=new WF.NumericUpDown{Minimum=0,Maximum=100000,Value=50}; readonly WF.Button parameters=new WF.Button(); readonly List<ViewSheetSet> sets; readonly List<string> hosts=new List<string>();
  readonly WF.ListView list=new WF.ListView(); readonly WF.Label count=new WF.Label(),status=new WF.Label(); readonly WF.ProgressBar progress=new WF.ProgressBar();
  readonly WF.Button export=new WF.Button(),cancel=new WF.Button(); readonly List<WF.Control> lockWhileExport=new List<WF.Control>(); bool running,stop; readonly List<ViewSchedule> schedules;
  public ExportForm(Document d) {doc=d; var ver=Assembly.GetExecutingAssembly().GetName().Version; string verText=ver==null?"0.0.0":$"{ver.Major}.{ver.Minor}.{Math.Max(0,ver.Build)}"; Text=$"AP-BIM TOOLS | CAD SHEET EXPORT | V{verText} | CAD EXPORT | REVIT {doc.Application.VersionNumber} | RC"; Width=1190;Height=820;MinimumSize=new System.Drawing.Size(920,620);StartPosition=WF.FormStartPosition.CenterScreen; Font=new System.Drawing.Font("Segoe UI",10);
   all=new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Where(s=>!s.IsPlaceholder&&s.CanBePrinted).OrderBy(s=>s.SheetNumber,StringComparer.OrdinalIgnoreCase).ToList();
   schedules=new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().Where(s=>!s.IsTemplate&&s.Definition.CategoryId==new ElementId(BuiltInCategory.OST_Sheets)).OrderBy(s=>s.Name).ToList();
   sets=new FilteredElementCollector(doc).OfClass(typeof(ViewSheetSet)).Cast<ViewSheetSet>().OrderBy(x=>x.Name).ToList();
   var split=new WF.SplitContainer{Dock=WF.DockStyle.Fill,Width=1060,SplitterDistance=520}; Controls.Add(split);split.Panel1MinSize=320;split.Panel2MinSize=380;
   var left=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new WF.Padding(12)};left.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));split.Panel1.Controls.Add(left);
   left.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));left.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));left.RowStyles.Add(new WF.RowStyle(WF.SizeType.Percent,100));left.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));left.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
   var sb=new WF.FlowLayoutPanel{Dock=WF.DockStyle.Fill,AutoSize=true,AutoSizeMode=WF.AutoSizeMode.GrowAndShrink,FlowDirection=WF.FlowDirection.TopDown,WrapContents=false,Margin=new WF.Padding(0,0,0,2)};sb.Controls.Add(new WF.Label{Text="Nguồn danh mục bản vẽ",AutoSize=true,Margin=new WF.Padding(0,0,0,2)});source.Width=Math.Max(1,sb.ClientSize.Width-8);source.Margin=new WF.Padding(0,0,0,4);sb.ClientSizeChanged+=(s,e)=>source.Width=Math.Max(1,sb.ClientSize.Width-8);source.DropDownStyle=WF.ComboBoxStyle.DropDownList;source.Items.Add("Tất cả Sheet");foreach(var s in schedules)source.Items.Add("Sheet List: "+s.Name);foreach(var set in sets)source.Items.Add("Print Set: "+set.Name);sb.Controls.Add(source);left.Controls.Add(sb,0,0);
   search.Dock=WF.DockStyle.Fill;search.Margin=new WF.Padding(0,2,0,6);left.Controls.Add(search,0,1);list.Dock=WF.DockStyle.Fill;list.Margin=new WF.Padding(0);list.View=WF.View.Details;list.CheckBoxes=true;list.FullRowSelect=true;list.Columns.Add("Sheet Number",125);list.Columns.Add("Sheet Name",345);left.Controls.Add(list,0,2);
   var buttons=new WF.FlowLayoutPanel{Dock=WF.DockStyle.Fill,AutoSize=true,AutoSizeMode=WF.AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=new WF.Padding(0,6,0,2)}; var yes=new WF.Button{Text="Chọn tất cả",AutoSize=true,Margin=new WF.Padding(0,0,6,0)};var no=new WF.Button{Text="Bỏ chọn",AutoSize=true,Margin=new WF.Padding(0)};buttons.Controls.Add(yes);buttons.Controls.Add(no);lockWhileExport.Add(yes);lockWhileExport.Add(no);lockWhileExport.Add(search);left.Controls.Add(buttons,0,3);count.Dock=WF.DockStyle.Fill;count.AutoSize=true;count.Margin=new WF.Padding(0,2,0,2);left.Controls.Add(count,0,4);
   var browse=new WF.Button();lockWhileExport.Add(browse);folder.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);status.Text="Sẵn sàng";var pane=new ExportUiLayout(split.Panel2,folder,browse,status,progress,export,cancel);
   void Row(string label,WF.Control c) {pane.AddRow(label,c);}
   rule.Text="<Sheet Number>-<Sheet Name>";Row("Quy tắc tên DWG",rule);parameters.Text="+ Chọn parameter / xem trước tên";parameters.AutoSize=true;Row("Tham số đặt tên",parameters);parameters.Click+=(s,e)=>PickParameter();lockWhileExport.Add(parameters);
   // Folder picker is pinned in the fixed footer.
   browse.Click+=(s,e)=>{using(var b=new WF.FolderBrowserDialog{SelectedPath=Directory.Exists(folder.Text)?folder.Text:Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)})if(b.ShowDialog()==WF.DialogResult.OK)folder.Text=b.SelectedPath;};
   setup.DropDownStyle=WF.ComboBoxStyle.DropDownList;setup.Items.Add("<Mặc định Revit>");foreach(string n in BaseExportOptions.GetPredefinedSetupNames(doc))setup.Items.Add(n);setup.SelectedIndex=0;Row("DWG Export Setup",setup);
   version.DropDownStyle=WF.ComboBoxStyle.DropDownList;foreach(string v in new[]{"R2018","R2013","R2010","R2007"})if(Enum.IsDefined(typeof(ACADVersion),v))version.Items.Add(v);version.SelectedIndex=0;Row("Phiên bản DWG",version);
   mode.DropDownStyle=WF.ComboBoxStyle.DropDownList;mode.Items.AddRange(new object[]{"A - DWG riêng / Layout (chạy nền)","B - Một DWG / nhiều Layout (chạy nền)","C - Một DWG / Model chỉnh sửa trực tiếp"});mode.SelectedIndex=0;Row("Chế độ đầu ra",mode);
   xref.Text="Xuất View/Link thành Xref (chỉ chế độ A)";xref.AutoSize=true;Row("Tùy chọn xuất",xref);combined.Text=Names.FileStem(doc.Title)+"_COMBINED";Row("Tên file gộp",combined);Row("Model - số bản vẽ mỗi hàng",columns);Row("Model - khoảng cách ngang giữa mép khung (mm)",gap);Row("Model - khoảng cách đứng giữa mép khung (mm)",gapY);
   dst.Text="Tạo Sheet Set (.dst) tự động";dst.Checked=false;dst.AutoSize=true;Row("Sheet Set Manager",dst);setName.Text=doc.Title;Row("Tên Sheet Set",setName);dst.CheckedChanged+=(s,e)=>setName.Enabled=dst.Checked&&mode.SelectedIndex!=2;
   cadHost.DropDownStyle=WF.ComboBoxStyle.DropDownList;for(int y=2021;y<=2027;y++){string year=y.ToString();string bundle=MachineBundle(year);string hostFile=Path.Combine(bundle,"host.txt");if(!File.Exists(hostFile)||!File.Exists(Path.Combine(bundle,"Contents","CadSheetExport.AutoCAD.dll")))continue;string exe=FindHost(year);if(ValidHost(exe,year)&&File.Exists(Path.Combine(Path.GetDirectoryName(exe),"accoreconsole.exe"))){hosts.Add(exe);cadHost.Items.Add("AutoCAD "+year);}}if(cadHost.Items.Count>0)cadHost.SelectedIndex=0;Row("Phiên bản CAD xử lý nền",cadHost);mode.SelectedIndexChanged+=(s,e)=>ModeChanged();ModeChanged();
   // Progress and action buttons are pinned in the fixed footer.
   source.SelectedIndexChanged+=(s,e)=>ChangeSource(); search.TextChanged+=(s,e)=>RefreshList();list.ItemChecked+=(s,e)=>{if(!loading){var sh=(ViewSheet)e.Item.Tag;if(e.Item.Checked)selected.Add(sh.Id);else selected.Remove(sh.Id);UpdateCount();}};yes.Click+=(s,e)=>{foreach(WF.ListViewItem i in list.Items)i.Checked=true;};no.Click+=(s,e)=>{foreach(WF.ListViewItem i in list.Items)i.Checked=false;};export.Click+=(s,e)=>RunExport();cancel.Click+=(s,e)=>{if(running)stop=true;else Close();};FormClosing+=(s,e)=>{if(running){stop=true;e.Cancel=true;}};source.SelectedIndex=0;RestoreLastExport();
  }
  string ProjectSettingsKey(){try{return doc.PathName??"";}catch{return "";}}
  string ProjectSheetKey(){try{return LastExportSettings.NormalizeProjectKey(ProjectSettingsKey(),doc.Title);}catch{return "";}}
  void SaveLastExport(string actualRoot,IList<ViewSheet> exportedSheets){
   try{
    var p=new Dictionary<string,string>(StringComparer.Ordinal){
     {"project",ProjectSettingsKey()},{"folder",actualRoot},{"source",source.Text},{"setup",setup.Text},{"version",version.Text},
     {"mode",mode.Text},{"xref",xref.Checked.ToString()},{"dst",dst.Checked.ToString()},{"rule",rule.Text},
     {"combined",combined.Text},{"setName",setName.Text},{"cadHost",cadHost.Text},
     {"columns",columns.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},
     {"gap",gap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},{"gapY",gapY.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}
    };
    LastExportSettings.Save(LastExportSettings.DefaultPath,p);
   }catch(Exception ex){
    status.Text+=" | Không lưu được cấu hình lần xuất: "+ex.Message;
    System.Diagnostics.Trace.WriteLine("AP CAD Export settings save: "+ex);
   }
   try{
    string projKey=ProjectSheetKey();
    if(!string.IsNullOrWhiteSpace(projKey)&&exportedSheets!=null&&exportedSheets.Count>0){
     var keys=exportedSheets.Select(sh=>new SavedSheetKey(sh.UniqueId,sh.SheetNumber)).ToList();
     LastExportSettings.SaveProjectSheets(LastExportSettings.DefaultSheetSelectionPath,projKey,source.Text,keys);
    }
   }catch(Exception ex){
    status.Text+=" | Không lưu được danh sách bản vẽ đã chọn: "+ex.Message;
    System.Diagnostics.Trace.WriteLine("AP CAD Export sheet selection save: "+ex);
   }
  }
  void RestoreLastExport(){
   var notices=new List<string>();
   bool restoredAny=false;
   SavedProjectSheets savedSheets=null;
   try{
    savedSheets=LastExportSettings.LoadProjectSheets(LastExportSettings.DefaultSheetSelectionPath,ProjectSheetKey());
   }catch(Exception ex){
    notices.Add("Không đọc được danh sách bản vẽ cũ");
    System.Diagnostics.Trace.WriteLine("AP CAD Export sheet selection load: "+ex);
   }
   try{
    var p=LastExportSettings.Load(LastExportSettings.DefaultPath);
    if(p.Count>0){
     restoredAny=true;
     Action<WF.ComboBox,string,string> restore=(box,key,label)=>{
      string saved=LastExportSettings.Get(p,key,"");if(saved.Length==0)return;if(key=="mode"&&saved.StartsWith("C - Một DWG / Model",StringComparison.Ordinal))saved="C - Một DWG / Model chỉnh sửa trực tiếp";
      var items=box.Items.Cast<object>().Select(x=>x.ToString()).ToList();
      int i=LastExportSettings.Index(saved,items);
      if(i>=0)box.SelectedIndex=i;else notices.Add(label+" cũ không còn; dùng lựa chọn hiện tại");
     };
     if(savedSheets==null||string.IsNullOrEmpty(savedSheets.SourceName))restore(source,"source","Nguồn Sheet");restore(setup,"setup","DWG Setup");restore(version,"version","Phiên bản DWG");
     restore(mode,"mode","Chế độ");restore(cadHost,"cadHost","AutoCAD");
     rule.Text=LastExportSettings.Get(p,"rule",rule.Text);
     folder.Text=LastExportSettings.Get(p,"folder",folder.Text);
     if(!Directory.Exists(folder.Text))notices.Add("Thư mục lần trước không tồn tại; chọn lại trước khi xuất");
     columns.Value=LastExportSettings.Number(p,"columns",columns.Value,columns.Minimum,columns.Maximum);
     gap.Value=LastExportSettings.Number(p,"gap",gap.Value,gap.Minimum,gap.Maximum);gapY.Value=LastExportSettings.Number(p,"gapY",gapY.Value,gapY.Minimum,gapY.Maximum);
     if(LastExportSettings.SameProject(LastExportSettings.Get(p,"project",""),ProjectSettingsKey())){
      combined.Text=LastExportSettings.Get(p,"combined",combined.Text);
      setName.Text=LastExportSettings.Get(p,"setName",setName.Text);
     }
     // Restore dependent toggles only after mode; enforce existing A/B/C restrictions.
     xref.Checked=mode.SelectedIndex==0&&LastExportSettings.Flag(p,"xref",xref.Checked);
     dst.Checked=mode.SelectedIndex!=2&&LastExportSettings.Flag(p,"dst",dst.Checked);
     ModeChanged();
    }
   }catch(Exception ex){
    notices.Add("Không đọc được cấu hình cũ; sử dụng cấu hình hiện tại");
    System.Diagnostics.Trace.WriteLine("AP CAD Export settings load: "+ex);
   }
   if(savedSheets!=null&&savedSheets.Sheets.Count>0){
    try{
     if(!string.IsNullOrEmpty(savedSheets.SourceName)){
      var srcItems=source.Items.Cast<object>().Select(x=>x.ToString()).ToList();
      int srcIdx=LastExportSettings.Index(savedSheets.SourceName,srcItems);
      if(srcIdx>=0){
       if(source.SelectedIndex!=srcIdx)source.SelectedIndex=srcIdx;
      }else{
       notices.Add("Nguồn Sheet của lần xuất trước không còn; đối chiếu theo danh mục hiện tại");
      }
     }
     var match=LastExportSettings.MatchSavedSheets(current,sh=>sh.UniqueId,sh=>sh.SheetNumber,savedSheets.Sheets);
     if(match.Matched.Count>0){
      selected.Clear();
      foreach(var sh in match.Matched)selected.Add(sh.Id);
      RefreshList();
      WF.ListViewItem first=list.Items.Cast<WF.ListViewItem>().FirstOrDefault(it=>it.Checked);
      if(first!=null)first.EnsureVisible();
      restoredAny=true;
      if(match.MissingCount==0)notices.Add($"Đã khôi phục {match.Matched.Count} bản vẽ đã chọn lần trước");
      else notices.Add($"Đã khôi phục {match.Matched.Count}/{match.SavedCount} bản vẽ đã chọn lần trước ({match.MissingCount} bản vẽ không còn trong danh mục)");
     }else if(match.SavedCount>0){
      notices.Add("Danh sách bản vẽ lần xuất trước không còn khớp trong danh mục hiện tại");
     }
    }catch(Exception ex){
     notices.Add("Không khôi phục được bản vẽ đã chọn lần trước");
     System.Diagnostics.Trace.WriteLine("AP CAD Export sheet selection restore: "+ex);
    }
   }
   if(restoredAny){
    status.Text="Đã khôi phục cấu hình lần xuất thành công gần nhất";
    if(notices.Count>0)status.Text+=" | "+string.Join("; ",notices);
   }else if(notices.Count>0){
    status.Text=string.Join("; ",notices);
   }
  }  void ShowEditableBoundaryNotice(string work){
   try{
    var path=Path.Combine(work,"cad_process.log");
    if(!File.Exists(path))return;
    const string safeMarker="AB SAFE SOURCE | ";
    var safe=File.ReadLines(path).Where(x=>x.Contains(safeMarker)).Select(x=>x.Substring(x.IndexOf(safeMarker,StringComparison.Ordinal)+safeMarker.Length)).Distinct().ToList();
    if(safe.Count>0){
     string sampleSafe=string.Join(Environment.NewLine,safe.Take(12));
     if(safe.Count>12)sampleSafe+=Environment.NewLine+"... và "+(safe.Count-12)+" Sheet khác.";
     WF.MessageBox.Show(this,"Xuất CAD hoàn tất. "+safe.Count+" Sheet sử dụng chế độ bảo toàn DWG: một số Block được giữ nguyên hoặc bỏ qua chuyển đổi chỉnh sửa trực tiếp. Không xóa hình học để vượt lỗi. Kiểm tra các Sheet sau trước khi phát hành."+Environment.NewLine+Environment.NewLine+sampleSafe,"AP CAD Export – bảo toàn bản vẽ",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Information);
    }
    const string marker="EDITABLE NATIVE RETAINED | ";
    var details=File.ReadLines(path).Where(x=>x.Contains(marker)).Select(x=>x.Substring(x.IndexOf(marker,StringComparison.Ordinal)+marker.Length)).ToList();
    var gapDetails=File.ReadLines(path).Where(x=>x.Contains("EDITABLE GRID ADJUSTED | ")).Select(x=>x.Substring(x.IndexOf("EDITABLE GRID ADJUSTED | ",StringComparison.Ordinal))).ToList();if(details.Count==0&&gapDetails.Count==0)return;
    string sample=(gapDetails.Count==0?"":"Khoảng cách đã tăng để tránh chồng lấn: "+string.Join("; ",gapDetails)+Environment.NewLine)+string.Join(Environment.NewLine,details.Take(12));
    if(details.Count>12)sample+=Environment.NewLine+"... và "+(details.Count-12)+" Sheet khác.";
    WF.MessageBox.Show(this,"Xuất Model thành công. Có "+details.Count+" Sheet chứa đối tượng cắt biên được giữ nguyên kiểu CAD để chỉnh sửa. Phần vượt viewport có thể còn hiển thị; khoảng cách Sheet đã tính theo nội dung thực tế. Kiểm tra các Sheet này trước khi phát hành."+Environment.NewLine+Environment.NewLine+sample,"AP CAD Export – lưu ý biên viewport",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Information);
   }catch(Exception ex){System.Diagnostics.Trace.WriteLine("Editable boundary notice: "+ex);}
  }
  void ChangeSource(){try { if(source.SelectedIndex==0)current=all.ToList();else if(source.SelectedIndex>schedules.Count){var set=sets[source.SelectedIndex-1-schedules.Count];var ids=new HashSet<ElementId>(set.Views.Cast<View>().Select(v=>v.Id));IReadOnlyList<View> order=null;try{order=set.OrderedViewList;}catch(System.Exception){}current=(order==null?all:order.OfType<ViewSheet>().ToList()).Where(sh=>ids.Contains(sh.Id)&&all.Any(x=>x.Id==sh.Id)).ToList();foreach(var sh in all.Where(x=>ids.Contains(x.Id)&&!current.Any(y=>y.Id==x.Id)))current.Add(sh);}else {var sc=schedules[source.SelectedIndex-1];var members=new HashSet<ElementId>(new FilteredElementCollector(doc,sc.Id).OfClass(typeof(ViewSheet)).ToElementIds());var map=all.Where(s=>members.Contains(s.Id)).ToDictionary(s=>s.SheetNumber,StringComparer.OrdinalIgnoreCase);current=new List<ViewSheet>();var seen=new HashSet<ElementId>();var body=sc.GetTableData().GetSectionData(SectionType.Body);var fields=sc.Definition.GetFieldOrder().Select(id=>sc.Definition.GetField(id)).Where(f=>!f.IsHidden).ToList();int num=fields.FindIndex(f=>f.ParameterId==new ElementId(BuiltInParameter.SHEET_NUMBER));if(num<0||fields.Count!=body.NumberOfColumns||!sc.Definition.IsItemized)throw new Exception("Sheet List cần cột Sheet Number hiển thị và Itemize every instance; không hỗ trợ cấu trúc cột đặc biệt.");int col=body.FirstColumnNumber+num;for(int r=body.FirstRowNumber;r<=body.LastRowNumber;r++){var t=sc.GetCellText(SectionType.Body,r,col).Trim();if(map.TryGetValue(t,out var sh)){if(!seen.Add(sh.Id))throw new Exception("Sheet Number lặp trong Schedule: "+t);current.Add(sh);}}if(seen.Count!=map.Count)throw new Exception("Không xác định đủ Sheet theo thứ tự Schedule. Hãy hiện Sheet Number và bật Itemize every instance.");}selected.Clear();foreach(var sh in current)selected.Add(sh.Id);RefreshList();}catch(Exception ex){current.Clear();selected.Clear();RefreshList();WF.MessageBox.Show(ex.Message,"Sheet List");}}
  void RefreshList(){loading=true;list.BeginUpdate();try{list.Items.Clear();string q=search.Text.Trim();foreach(var sh in current.Where(s=>(s.SheetNumber+" "+s.Name).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0)){var it=new WF.ListViewItem(sh.SheetNumber){Tag=sh,Checked=selected.Contains(sh.Id)};it.SubItems.Add(sh.Name);list.Items.Add(it);}}finally{list.EndUpdate();loading=false;}UpdateCount();}
  void UpdateCount()=>count.Text=$"Đã chọn: {selected.Count}/{current.Count} | Đang hiện: {list.Items.Count}";
  void ModeChanged(){bool m=mode.SelectedIndex==2;combined.Enabled=mode.SelectedIndex!=0;columns.Enabled=gap.Enabled=gapY.Enabled=m;xref.Enabled=mode.SelectedIndex==0;if(!xref.Enabled)xref.Checked=false;dst.Enabled=!m;if(m)dst.Checked=false;setName.Enabled=dst.Checked&&!m;}
  string Value(ViewSheet sh,string token){switch(token){case "Sheet Number":return sh.SheetNumber;case "Sheet Name":return sh.Name;case "Project":return doc.Title;case "Revision":return sh.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION)?.AsString()??"";case "Revision Date":return sh.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION_DATE)?.AsString()??"";case "Date":return sh.get_Parameter(BuiltInParameter.SHEET_ISSUE_DATE)?.AsString()??"";case "Export Date":return DateTime.Now.ToString("yyyyMMdd");}if(!token.StartsWith("P:",StringComparison.Ordinal))throw new Exception("Token không hợp lệ: "+token);var matches=sh.Parameters.Cast<Parameter>().Where(x=>x.Definition.Name==token.Substring(2)).ToList();if(matches.Count>1)throw new Exception("Trùng tên parameter: "+token+" trên "+sh.SheetNumber);var par=matches.FirstOrDefault();if(par==null||!par.HasValue)return "";return par.StorageType==StorageType.String?par.AsString()??"":par.AsValueString()??(par.StorageType==StorageType.Integer?par.AsInteger().ToString():par.StorageType==StorageType.Double?par.AsDouble().ToString(System.Globalization.CultureInfo.InvariantCulture):par.StorageType==StorageType.ElementId?doc.GetElement(par.AsElementId())?.Name??"":"");}
  string Render(ViewSheet sh,string pattern){string result=System.Text.RegularExpressions.Regex.Replace(pattern,@"<([^<>]+)>",m=>{var v=Value(sh,m.Groups[1].Value);return string.IsNullOrWhiteSpace(v)?"NA":v;});if(result.Contains("<")||result.Contains(">"))throw new Exception("Quy tắc tên có dấu <> không hợp lệ.");return Names.FileStem(result);}
  void PickParameter(){using(var f=new WF.Form{Text="Naming Rule - Sheet Parameters",Width=650,Height=450,StartPosition=WF.FormStartPosition.CenterParent}){var box=new WF.ListBox{Dock=WF.DockStyle.Top,Height=240};foreach(var n in new[]{"Sheet Number","Sheet Name","Project","Revision","Revision Date","Date","Export Date"})box.Items.Add(n);foreach(var n in current.SelectMany(sh=>sh.Parameters.Cast<Parameter>()).Select(x=>x.Definition.Name).Distinct().OrderBy(x=>x))box.Items.Add("P:"+n);var preview=new WF.TextBox{Dock=WF.DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=WF.ScrollBars.Vertical};var insert=new WF.Button{Dock=WF.DockStyle.Bottom,Text="Chèn parameter tại con trỏ"};var close=new WF.Button{Dock=WF.DockStyle.Bottom,Text="Đóng"};f.Controls.Add(preview);f.Controls.Add(box);f.Controls.Add(insert);f.Controls.Add(close);Action update=()=>{try{preview.Text=string.Join(Environment.NewLine,current.Where(sh=>selected.Contains(sh.Id)).Take(8).Select(sh=>Render(sh,rule.Text)+".dwg"));}catch(Exception ex){preview.Text=ex.Message;}};box.SelectedIndexChanged+=(s,e)=>update();insert.Click+=(s,e)=>{if(box.SelectedItem!=null){rule.SelectedText="<"+box.SelectedItem+">";update();}};close.Click+=(s,e)=>f.Close();update();f.ShowDialog(this);}}
  static void CleanExportTargetDirectory(string target){
   Directory.CreateDirectory(target);
   foreach(var f in Directory.GetFiles(target,"*",SearchOption.AllDirectories)){
    try{File.SetAttributes(f,FileAttributes.Normal);}catch{}
    File.Delete(f);
   }
   foreach(var d in Directory.GetDirectories(target,"*",SearchOption.TopDirectoryOnly)){
    Directory.Delete(d,true);
   }
  }
  static string InspectSheetViewports(Document doc,ViewSheet sh){
   try{
    var parts=new List<string>();
    var vpIds=sh.GetAllViewports();
    if(vpIds!=null&&vpIds.Count>0){
     foreach(var vpId in vpIds){
      var vp=doc.GetElement(vpId) as Viewport;
      var v=vp==null?null:doc.GetElement(vp.ViewId) as View;
      if(v!=null)parts.Add($"{v.ViewType}:{v.Name}(1:{v.Scale},{v.DisplayStyle})");
     }
    }
    int schedulesOnSheet=new FilteredElementCollector(doc,sh.Id).OfClass(typeof(ScheduleSheetInstance)).GetElementCount();
    if(schedulesOnSheet>0)parts.Add($"Schedules={schedulesOnSheet}");
    return parts.Count==0?"(Không có Viewport)":string.Join("; ",parts);
   }catch(Exception ex){
    return "(Lỗi đọc Viewport: "+ex.Message+")";
   }
  }
  sealed class ExportAttemptSpec {
   public string Name;
   public Action<DWGExportOptions> Configure;
  }
  static string ExportSingleSheetWithFallback(Document doc,ViewSheet sh,int index,string rawDir,DWGExportOptions baseOpt,bool isModelMode,out string usedStrategy,out string diagLog){
   usedStrategy="PRIMARY";
   string id=(index+1).ToString("D4");
   string expectedStem="CSE_SOURCE_"+id;
   string target=Path.Combine(rawDir,id);
   var specs=new List<ExportAttemptSpec>{
    new ExportAttemptSpec{Name="PRIMARY",Configure=_=>{}}
   };
   if(baseOpt.FileVersion!=ACADVersion.R2018&&baseOpt.MergedViews){
    specs.Add(new ExportAttemptSpec{
     Name="FALLBACK:R2018_MERGED",
     Configure=o=>{o.FileVersion=ACADVersion.R2018;o.MergedViews=true;}
    });
   }
   if(baseOpt.MergedViews||baseOpt.FileVersion!=ACADVersion.R2018){
    specs.Add(new ExportAttemptSpec{
     Name="FALLBACK:XREF_UNMERGED",
     Configure=o=>{o.MergedViews=false;o.FileVersion=ACADVersion.R2018;}
    });
   }
   specs.Add(new ExportAttemptSpec{
    Name="FALLBACK:XREF_POLYMESH",
    Configure=o=>{o.MergedViews=false;o.FileVersion=ACADVersion.R2018;o.ExportOfSolids=SolidGeometry.Polymesh;o.ExportingAreas=false;}
   });
   var failures=new List<string>();
   foreach(var spec in specs){
    try{
     CleanExportTargetDirectory(target);
     using(var attemptOpt=new DWGExportOptions(baseOpt)){
      spec.Configure(attemptOpt);
      if(isModelMode)attemptOpt.TargetUnit=ExportUnit.Millimeter;
      bool ok=doc.Export(target,expectedStem+".dwg",new List<ElementId>{sh.Id},attemptOpt);
      if(!ok)throw new InvalidOperationException("Revit doc.Export trả false.");
      var dwgs=Directory.GetFiles(target,"*.dwg",SearchOption.TopDirectoryOnly);
      var exact=dwgs.FirstOrDefault(p=>Path.GetFileNameWithoutExtension(p).Equals(expectedStem,StringComparison.OrdinalIgnoreCase));
      if(exact==null&&attemptOpt.MergedViews&&dwgs.Length==1)exact=dwgs[0];
      if(exact==null||new FileInfo(exact).Length==0)
       throw new InvalidOperationException("Không tìm thấy DWG Sheet chính ("+expectedStem+".dwg) hoặc file rỗng (số file DWG sinh ra="+dwgs.Length+").");
      usedStrategy=spec.Name;
      diagLog=failures.Count==0
       ?""
       :$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FALLBACK RECOVERED | {sh.SheetNumber} - {sh.Name} | strategy={usedStrategy} | dwgsInTarget={dwgs.Length} | priorFailures={string.Join(" || ",failures)}";
      return exact;
     }
    }catch(Exception ex){
     failures.Add($"[{spec.Name}] {ex.GetType().Name}: {ex.Message}");
    }
   }
   usedStrategy="FAILED_ALL";
   string vpInfo=InspectSheetViewports(doc,sh);
   diagLog=$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] EXPORT FAILED ALL STRATEGIES | {sh.SheetNumber} - {sh.Name} (Id={sh.Id}){Environment.NewLine}" +
           $"  Attempts: {string.Join(" || ",failures)}{Environment.NewLine}" +
           $"  Viewports: {vpInfo}";
   throw new InvalidOperationException(string.Join(" ; ",failures)+" | Viewports: "+vpInfo);
  }
  static string FormatFailedSheetsSummary(IList<SheetItem> failed,int maxLines){
   var lines=failed.Take(maxLines).Select(s=>{
    string reason=string.IsNullOrWhiteSpace(s.Detail)?"Không rõ lỗi":s.Detail;
    if(reason.Length>180)reason=reason.Substring(0,180)+"...";
    return $"• {s.Number} - {s.Title}: {reason}";
   }).ToList();
   if(failed.Count>maxLines)lines.Add($"... và {failed.Count-maxLines} Sheet khác.");
   return string.Join(Environment.NewLine,lines);
  }
  void RunExport(){if(running)return;string work=null,jobPath=null,csvPath=null;Job job=null;try{var chosen=current.Where(s=>selected.Contains(s.Id)).ToList();if(chosen.Count==0)throw new Exception("Chưa chọn bản vẽ.");if(!Directory.Exists(folder.Text))throw new Exception("Thư mục lưu không tồn tại.");if(string.IsNullOrWhiteSpace(rule.Text))throw new Exception("Thiếu quy tắc tên.");if(cadHost.SelectedIndex<0)throw new Exception("Chưa có AutoCAD worker. Kiểm tra AutoCAD đúng phiên bản và cài MSI được build cho phiên bản đó.");var pattern=rule.Text;
   var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var layouts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var names=chosen.Select(sh=>mode.SelectedIndex==0?Names.RequestedStem(Render(sh,pattern),".dwg"):Names.FileStem(sh.SheetNumber)).ToList();if(mode.SelectedIndex==0&&names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Count)throw new Exception("Quy tắc đặt tên tạo DWG trùng nhau. Hãy chọn thêm tham số phân biệt Sheet.");
   var root=Path.GetFullPath(folder.Text);
   string host=hosts[cadHost.SelectedIndex];string core=Path.Combine(Path.GetDirectoryName(host),"accoreconsole.exe");work=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CSE","J"+Guid.NewGuid().ToString("N").Substring(0,12))).FullName;var raw=Directory.CreateDirectory(Path.Combine(work,"DWG")).FullName;jobPath=Path.Combine(work,"job.xml");csvPath=Path.Combine(work,"export_log.csv");string diagPath=Path.Combine(work,"revit_export_diag.log");
   job=new Job{DirectOutput=true,Silent=true,Output=root,Project=doc.Title,Version=version.Text,CombinedName=mode.SelectedIndex==0?"Combined":Names.RequestedStem(combined.Text,".dwg"),SetName=dst.Checked&&mode.SelectedIndex!=2?Names.RequestedStem(setName.Text,".dst"):"Sheet Set",Combine=mode.SelectedIndex==1,Model=mode.SelectedIndex==2,Columns=(int)columns.Value,Gap=(double)gap.Value,CreateDst=dst.Checked&&mode.SelectedIndex!=2,ExternalRefs=xref.Checked};if(job.Model)File.WriteAllText(Path.Combine(work,"model-gap-y.txt"),gapY.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));var planned=(job.Combine||job.Model?new[]{job.CombinedName+".dwg"}:names.Select(n=>n+".dwg").ToArray()).ToList();
   if(job.CreateDst)planned.Add(job.SetName+".dst");
   var conflicts=planned.Where(n=>File.Exists(Path.Combine(root,n))).ToList();
   if(conflicts.Count>0){
    string details=string.Join("\n",conflicts.Take(25));if(conflicts.Count>25)details+="\n... +"+(conflicts.Count-25)+" file";
    if(WF.MessageBox.Show("Các file sau đã tồn tại:\n"+details+"\n\nGhi đè đúng các file này sau khi xuất thành công?\nChọn Không để hủy; các file khác được giữ nguyên.","Xác nhận ghi đè",WF.MessageBoxButtons.YesNo,WF.MessageBoxIcon.Warning,WF.MessageBoxDefaultButton.Button2)!=WF.DialogResult.Yes){Directory.Delete(work,true);work=null;return;}
    foreach(string n in conflicts){using(var lockTest=new FileStream(Path.Combine(root,n),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}}
    job.ApprovedOverwrite=conflicts;
   }
   using(var opt=setup.SelectedIndex==0?new DWGExportOptions():DWGExportOptions.GetPredefinedOptions(doc,setup.Text)){if(opt==null)throw new Exception("Không đọc được cấu hình DWG.");opt.FileVersion=(ACADVersion)Enum.Parse(typeof(ACADVersion),version.Text);opt.MergedViews=!xref.Checked;if(job.Model)opt.TargetUnit=ExportUnit.Millimeter;else if(opt.TargetUnit==ExportUnit.Default)opt.TargetUnit=ResolveProjectExportUnit(doc);running=true;stop=false;foreach(var c in lockWhileExport)c.Enabled=false;export.Enabled=false;source.Enabled=setup.Enabled=version.Enabled=mode.Enabled=xref.Enabled=dst.Enabled=folder.Enabled=rule.Enabled=combined.Enabled=setName.Enabled=list.Enabled=cadHost.Enabled=columns.Enabled=gap.Enabled=gapY.Enabled=false;cancel.Text="Dừng sau Sheet này";progress.Maximum=chosen.Count;progress.Value=0;
   for(int i=0;i<chosen.Count;i++){var sh=chosen[i];job.Sheets.Add(new SheetItem{Number=sh.SheetNumber,Title=sh.Name,FileName=names[i]+".dwg",Layout=Names.Unique(Names.Layout(sh.SheetNumber),layouts),Status="NOT_EXPORTED"});}job.Write(jobPath);Names.Csv(csvPath,job.Sheets);
   for(int i=0;i<chosen.Count;i++){var sh=chosen[i];var item=job.Sheets[i];if(stop){item.Status="CANCELLED";continue;}status.Text=$"{i+1}/{chosen.Count} - {sh.SheetNumber}";WF.Application.DoEvents();if(stop){item.Status="CANCELLED";continue;}string usedStrategy="",diagEntry="";try{string exact=ExportSingleSheetWithFallback(doc,sh,i,raw,opt,job.Model,out usedStrategy,out diagEntry);item.Source=exact;item.Status="EXPORTED";item.ExportStrategy=usedStrategy;item.Detail=usedStrategy=="PRIMARY"?"":usedStrategy;if(!string.IsNullOrEmpty(diagEntry))File.AppendAllText(diagPath,diagEntry+Environment.NewLine,System.Text.Encoding.UTF8);}catch(Exception ex){item.Status="EXPORT_ERROR";item.ExportStrategy=string.IsNullOrEmpty(usedStrategy)?"FAILED_ALL":usedStrategy;item.Detail=ex.Message;string failBlock=string.IsNullOrEmpty(diagEntry)?($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] EXPORT ERROR | {sh.SheetNumber} - {sh.Name} | {ex.GetType().Name}: {ex.Message} | Viewports: {InspectSheetViewports(doc,sh)}"):diagEntry;File.AppendAllText(diagPath,failBlock+Environment.NewLine,System.Text.Encoding.UTF8);}progress.Value=i+1;job.Write(jobPath);Names.Csv(csvPath,job.Sheets);}}
   job.Write(jobPath);Names.Csv(csvPath,job.Sheets);
   int okCount=job.Sheets.Count(s=>s.Status=="EXPORTED");
   var failedSheets=job.Sheets.Where(s=>s.Status=="EXPORT_ERROR").ToList();
   if(stop){status.Text="Đã dừng theo yêu cầu người dùng.";WF.MessageBox.Show(this,status.Text+"\nBảng trạng thái: "+csvPath+"\nDữ liệu phục hồi: "+work,"Đã dừng xuất",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Information);return;}
   if(okCount==0){
    status.Text="Tất cả Sheet xuất DWG đều thất bại.";
    string summary=FormatFailedSheetsSummary(failedSheets,15);
    WF.MessageBox.Show(this,"Không có Sheet nào xuất DWG thành công (đã thử toàn bộ chuỗi Fallback). Giữ nguyên hồ sơ cũ."+Environment.NewLine+Environment.NewLine+summary+Environment.NewLine+Environment.NewLine+"Log chẩn đoán: "+diagPath+Environment.NewLine+"Bảng trạng thái: "+csvPath,"Xuất DWG thất bại",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Error);
    return;
   }
   bool partialApproved=false;
   if(okCount<job.Sheets.Count){
    string summary=FormatFailedSheetsSummary(failedSheets,15);
    var choice=WF.MessageBox.Show(this,
     $"Có {failedSheets.Count}/{job.Sheets.Count} Sheet xuất DWG thất bại (đã thử toàn bộ chuỗi Fallback):"+Environment.NewLine+Environment.NewLine+
     summary+Environment.NewLine+Environment.NewLine+
     "Chi tiết chẩn đoán: "+diagPath+Environment.NewLine+
     "Bảng trạng thái: "+csvPath+Environment.NewLine+Environment.NewLine+
     $"Bạn có muốn TIẾP TỤC xử lý AutoCAD cho {okCount} Sheet đã xuất thành công không?"+Environment.NewLine+
     $"• Chọn Yes: Tiếp tục xuất {okCount} Sheet thành công (bỏ qua Sheet lỗi, giữ nguyên log trong thư mục tạm)."+Environment.NewLine+
     "• Chọn No: Dừng và giữ nguyên hồ sơ cũ.",
     "Một số Sheet xuất DWG thất bại",
     WF.MessageBoxButtons.YesNo,
     WF.MessageBoxIcon.Warning,
     WF.MessageBoxDefaultButton.Button2);
    if(choice!=WF.DialogResult.Yes){
     status.Text=$"Đã dừng ({failedSheets.Count}/{job.Sheets.Count} Sheet lỗi). Giữ nguyên hồ sơ cũ.";
     return;
    }
    partialApproved=true;
    job.AllowPartialExport=true;
    job.Write(jobPath);
    Names.Csv(csvPath,job.Sheets);
   }
   status.Text=job.Model?"Đang gộp Model...":"Đang xử lý DWG nền, không mở giao diện AutoCAD...";cancel.Enabled=true;cancel.Text="Dừng xử lý CAD";
   var uiClock=System.Diagnostics.Stopwatch.StartNew();
   var uiUpdate=TimeSpan.FromSeconds(-2);
   string result=Launch(host,cadHost.SelectedItem.ToString().Substring("AutoCAD ".Length),jobPath,job.Sheets.First(x=>x.Status=="EXPORTED").Source,job.Silent,()=>{
    if(uiClock.Elapsed-uiUpdate>=TimeSpan.FromSeconds(1)){
     uiUpdate=uiClock.Elapsed;
     bool publishing=File.Exists(Path.Combine(work,"publish.started"));
     cancel.Enabled=!publishing;cancel.Text=publishing?"Đang bàn giao...":"Dừng xử lý CAD";
     string phase=ReadWorkerProgress(work);
     status.Text=uiClock.Elapsed.ToString(@"hh\:mm\:ss")+" | "+(File.Exists(Path.Combine(work,"publish.wait"))?"Cảnh báo: bàn giao đang chờ; không tắt CAD. | ":"")+phase;
    }
    WF.Application.DoEvents();
    if(stop&&!File.Exists(Path.Combine(work,"publish.started"))){
     string request=Path.Combine(work,"cancel.request");
     if(!File.Exists(request))File.WriteAllText(request,"USER_CANCEL");
    }
   });status.Text=result;if(result.StartsWith("SUCCESS |",StringComparison.Ordinal)){SaveLastExport(root,chosen);ShowEditableBoundaryNotice(work);if(!partialApproved){try{Directory.Delete(work,true);}catch(Exception){status.Text+=" | Không xóa được thư mục tạm: "+work;}}else{status.Text+=" | Giữ log Sheet lỗi tại: "+work;}ExportSuccessDialog.Show(this,status.Text,root);}else WF.MessageBox.Show(result+"\nDữ liệu phục hồi: "+work,"Xuất chưa hoàn tất");
   }catch(Exception ex){if(job!=null&&!string.IsNullOrEmpty(csvPath)){try{if(!string.IsNullOrEmpty(jobPath))job.Write(jobPath);Names.Csv(csvPath,job.Sheets);}catch{}}WF.MessageBox.Show(ex.ToString()+(string.IsNullOrEmpty(work)?"":"\nDữ liệu phục hồi: "+work),"Lỗi xuất");}finally{running=false;foreach(var c in lockWhileExport)c.Enabled=true;export.Enabled=true;source.Enabled=setup.Enabled=version.Enabled=mode.Enabled=folder.Enabled=rule.Enabled=list.Enabled=cadHost.Enabled=true;ModeChanged();cancel.Enabled=true;cancel.Text="Đóng";}}
  static ExportUnit ResolveProjectExportUnit(Document doc){
   try{
    var id=doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId();
    if(id==UnitTypeId.Millimeters)return ExportUnit.Millimeter;
    if(id==UnitTypeId.Centimeters)return ExportUnit.Centimeter;
    if(id==UnitTypeId.Meters)return ExportUnit.Meter;
    if(id==UnitTypeId.Inches)return ExportUnit.Inch;
    if(id==UnitTypeId.Feet||id==UnitTypeId.FeetFractionalInches)return ExportUnit.Foot;
   }catch(Exception ex){System.Diagnostics.Trace.WriteLine("AP CAD Export unit resolve: "+ex);}
   return ExportUnit.Default;
  }
  static string MachineBundle(string year){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Autodesk","ApplicationPlugins","CADSheetExport."+year+".bundle");}
  static string FindHost(string year){
   string def=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Autodesk","AutoCAD "+year,"acad.exe");
   if(ValidHost(def,year))return def;
   string[] series={"24.0","24.1","24.2","24.3","25.0","25.1","26.0"};
   try {
    using(var hklm=Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,Microsoft.Win32.RegistryView.Registry64))
    using(var release=hklm.OpenSubKey(@"SOFTWARE\Autodesk\AutoCAD\R"+series[int.Parse(year)-2021])){
     if(release!=null)foreach(var key in release.GetSubKeyNames())using(var product=release.OpenSubKey(key)){
      if(product==null)continue;
      foreach(var name in new[]{"AcadLocation","InstallLocation","InstallPath"}){
       var path=product.GetValue(name) as string;if(string.IsNullOrWhiteSpace(path))continue;
       path=Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
       var exe=path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?path:Path.Combine(path,"acad.exe");
       if(ValidHost(exe,year))return exe;
      }
     }
    }
   }catch(Exception){}
   try {
    using(var hklm=Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,Microsoft.Win32.RegistryView.Registry64))
    using(var app=hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\acad.exe")){
     var exe=app==null?null:app.GetValue(null) as string;if(!string.IsNullOrWhiteSpace(exe)){exe=Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));if(ValidHost(exe,year))return exe;}
    }
   }catch(Exception){}
   return null;
  }
  static bool ValidHost(string exe,string year){try{if(!File.Exists(exe))return false;string[] series={"24.0","24.1","24.2","24.3","25.0","25.1","26.0"};string expected=series[int.Parse(year)-2021];var v=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);return new[]{v.FileVersion,v.ProductVersion}.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x??"",@"^\s*R?"+System.Text.RegularExpressions.Regex.Escape(expected)+@"(?=\.|\s|,|$)"));}catch{return false;}}
  static string TailLine(string path){
   try{
    if(!File.Exists(path))return "";
    using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
     long n=Math.Min(f.Length,8192);if(n==0)return "";
     f.Seek(-n,SeekOrigin.End);var data=new byte[(int)n];int got=f.Read(data,0,data.Length);
     return System.Text.Encoding.UTF8.GetString(data,0,got).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault()??"";
    }
   }catch(IOException){return "";}
  }
  static string ReadWorkerProgress(string work){
   string phase=TailLine(Path.Combine(work,"phase.txt"));
   string[] names=phase=="PREFLIGHT"?new[]{"probe.log","headless_loader.log"}:new[]{"cad_process.log","layout_inventory.log","headless_loader.log"};
   string detail="";
   foreach(string name in names){detail=TailLine(Path.Combine(work,name));if(!string.IsNullOrWhiteSpace(detail))break;}
   if(detail.Length>100)detail=detail.Substring(0,100)+"...";
   return (string.IsNullOrWhiteSpace(phase)?"Khởi động engine":phase)+(detail.Length>0?" | "+detail:"");
  }
  static bool HasTerminalState(string s){
   return s.StartsWith("SUCCESS |",StringComparison.Ordinal)||s.StartsWith("FAILED",StringComparison.Ordinal);
  }
  static bool StopBeforePublish(System.Diagnostics.Process proc,string work,string reason){
   // The worker holds this same exclusive lock from the publish boundary.
   // Never terminate while a destination file or its backup may be changing.
   FileStream gate;
   try{gate=new FileStream(Path.Combine(work,"publish.gate"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
   catch(IOException){return false;}
   using(gate){
    if(File.Exists(Path.Combine(work,"publish.started")))return false;
    File.WriteAllText(Path.Combine(work,"cancel.request"),reason);
    if(!proc.HasExited){proc.Kill();if(!proc.WaitForExit(10000))throw new Exception("Không đóng được tiến trình CAD nền. "+work);}
    File.WriteAllText(Path.Combine(work,"state.txt"),"FAILED | "+reason+" | "+ReadWorkerProgress(work)+" | Recovery: "+work);
    return true;
   }
  }
  static string LaunchHeadless(string exe,string year,string job,string seed,Action pulse){
   string work=Path.GetDirectoryName(job),state=Path.Combine(work,"state.txt"),log=Path.Combine(work,"worker_launch.log"),console=Path.Combine(work,"core_console.log");
   string engine=Path.Combine(Path.GetDirectoryName(exe),"accoreconsole.exe");
   string appRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AP-BIM Tools","CAD Engine",year,"HeadlessApp");if(year=="2026"){
 string folder=Path.GetDirectoryName(exe);
 var configs=new[]{Path.Combine(folder,"accoreconsole.runtimeconfig.json"),Path.Combine(folder,"acad.runtimeconfig.json")};
 foreach(string cfg in configs){
  if(!File.Exists(cfg))continue;
  string json=File.ReadAllText(cfg);
  if(System.Text.RegularExpressions.Regex.IsMatch(json,@"(?i)""version""\s*:\s*""10\.")){
   appRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AP-BIM Tools","CAD Engine",year,"HeadlessApp-net10");
   break;
  }
 }
}
string loader=Path.Combine(appRoot,"AP.CSE.Headless.bundle","Contents","CadSheetExport.HeadlessLoader.dll");
   if(!File.Exists(engine)||!File.Exists(loader))throw new Exception("Thiếu Core Console hoặc Headless Loader. Không tự mở AutoCAD Desktop.");
   string starter=Path.Combine(Path.GetDirectoryName(seed),"_COREBOOT.dwg");
   File.Copy(seed,starter,true);File.SetAttributes(starter,FileAttributes.Normal);
   string script=Path.Combine(work,"headless.scr");
   // Pass the loader path via environment, no user path embedded in AutoLISP.
   // Security settings are never disabled or changed.
   File.WriteAllText(script,"(progn (princ \"\\nCSE host ACADVER=\") (princ (getvar \"ACADVER\")) (princ \" SECURELOAD=\") (princ (getvar \"SECURELOAD\")) (princ \" TRUSTEDPATHS=\") (princ (getvar \"TRUSTEDPATHS\")) (princ))\r\nCSEHEADLESS\r\n_.QUIT\r\n_Y\r\n",System.Text.Encoding.ASCII);
   string args="/i \""+starter+"\" /al \""+appRoot+"\" /s \""+script+"\"";
   var psi=new System.Diagnostics.ProcessStartInfo(engine,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(engine),CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.Unicode,StandardErrorEncoding=System.Text.Encoding.Unicode};
   psi.EnvironmentVariables["CSE_JOB"]=job;psi.EnvironmentVariables["CSE_HEADLESS_LOADER"]=loader;psi.EnvironmentVariables["CSE_OWN_WORKER"]="1";
   File.WriteAllText(state,"LAUNCHED");File.AppendAllText(log,DateTime.Now.ToString("o")+" | HEADLESS="+engine+" | APPBUNDLE="+appRoot+" | LOADER="+loader+" | "+args+Environment.NewLine);using(var sha=System.Security.Cryptography.SHA256.Create())using(var f=File.OpenRead(loader))File.AppendAllText(log,"LOADER SHA256="+BitConverter.ToString(sha.ComputeHash(f)).Replace("-","")+Environment.NewLine);
   using(var proc=System.Diagnostics.Process.Start(psi)){
    if(proc==null)throw new Exception("Không khởi động được Core Console.");
    var logLock=new object();
    System.Diagnostics.DataReceivedEventHandler capture=(sender,e)=>{if(e.Data!=null)lock(logLock){try{File.AppendAllText(console,e.Data+Environment.NewLine);}catch(IOException){}}};
    proc.OutputDataReceived+=capture;proc.ErrorDataReceived+=capture;proc.BeginOutputReadLine();proc.BeginErrorReadLine();
    var clock=System.Diagnostics.Stopwatch.StartNew();
    var lastProgress=clock.Elapsed;var lastPoll=TimeSpan.FromSeconds(-2);
    string lastSignature="";TimeSpan? terminalAt=null;bool publishWarned=false;
    TimeSpan lastCpu=TimeSpan.Zero,lastCpuActive=clock.Elapsed;
    try{lastCpu=proc.TotalProcessorTime;}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
    while(!proc.WaitForExit(250)){
     pulse();
     if(clock.Elapsed-lastPoll<TimeSpan.FromSeconds(1))continue;
     lastPoll=clock.Elapsed;
     string phase;try{phase=File.ReadAllText(state);}catch(IOException){continue;}
     if(HasTerminalState(phase)){
      if(!terminalAt.HasValue)terminalAt=clock.Elapsed;
      if(clock.Elapsed-terminalAt.Value>TimeSpan.FromSeconds(5)){
       File.AppendAllText(log,"Terminal state received; closing owned Core Console after shutdown timeout."+Environment.NewLine);
       if(!proc.HasExited){proc.Kill();if(!proc.WaitForExit(10000))throw new Exception("CAD engine returned a result but could not be closed. "+work);}break;
      }
      continue;
     }
     var signature=new System.Text.StringBuilder(phase);
     foreach(var name in new[]{"phase.txt","cad_process.log","probe.log","layout_inventory.log","headless_loader.log"}){
      var f=new FileInfo(Path.Combine(work,name));
      if(f.Exists)signature.Append('|').Append(f.Length).Append(':').Append(f.LastWriteTimeUtc.Ticks);
     }
     string current=signature.ToString();
     if(current!=lastSignature){lastSignature=current;lastProgress=clock.Elapsed;lastCpuActive=clock.Elapsed;}
     bool cancelled=File.Exists(Path.Combine(work,"cancel.request"));
     // Native CAD calls may run for minutes without managed log callbacks.
     // Extend only identified heavy Model C stages, with observed CPU work
     // and a hard 30-minute no-log ceiling; user cancellation stays immediate.
     string tail=TailLine(Path.Combine(work,"cad_process.log"));
     string workerPhase=TailLine(Path.Combine(work,"phase.txt"));
     bool heavy=workerPhase=="PROJECT / MERGE MODEL"&&new[]{"EDITABLE ORDER ","EDITABLE PURGE ","EDITABLE SAVE","EDITABLE REOPEN "}.Any(marker=>tail.Contains(marker));
     // Model B parent may be reopening a large verified child DWG.
     // Same bounded CPU-aware rule, without changing the Model C predicate.
     heavy=heavy||(workerPhase=="MERGE LAYOUTS"&&new[]{"ACTIVE LAYOUT PARENT REOPEN BEGIN","ACTIVE LAYOUT PARENT ISOLATION BEGIN","AB B REOPEN ISOLATION CHECK"}.Any(marker=>tail.Contains(marker)));
     try{
      proc.Refresh();var cpu=proc.TotalProcessorTime;
      if(cpu-lastCpu>=TimeSpan.FromMilliseconds(100))lastCpuActive=clock.Elapsed;
      lastCpu=cpu;
     }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
     bool active=clock.Elapsed-lastCpuActive<TimeSpan.FromMinutes(3);
     bool idle=clock.Elapsed-lastProgress>TimeSpan.FromMinutes(3)&&(!heavy||!active||clock.Elapsed-lastProgress>TimeSpan.FromMinutes(30));
     bool startup=clock.Elapsed>TimeSpan.FromMinutes(3)&&(phase=="LAUNCHED"||phase=="LOADER_READY");
     if(cancelled||idle||startup){
      string reason=cancelled?"Đã dừng theo yêu cầu":startup?"Engine không xác nhận khởi động":heavy?"CAD không tiến triển (kiểm tra hoạt động CPU / giới hạn công đoạn)":"Không có tiến độ CAD trong 180 giây";
      if(StopBeforePublish(proc,work,reason))break;
      // Publishing has begun. Preserve the transaction and give an explicit
      // diagnostic rather than force-killing a process with live DWG/DST backups.
      if(!publishWarned){
       publishWarned=true;
       File.WriteAllText(Path.Combine(work,"publish.wait"),reason);
       File.AppendAllText(log,"PUBLISH WAIT: "+reason+"; automatic termination refused for file safety."+Environment.NewLine);
      }
     }
    }
    if(proc.HasExited)File.AppendAllText(log,"ExitCode="+proc.ExitCode+Environment.NewLine);
   }
   string outcome=File.ReadAllText(state);
   if(outcome.StartsWith("SUCCESS |",StringComparison.Ordinal)||outcome.StartsWith("FAILED",StringComparison.Ordinal))return outcome;
   return "FAILED | Headless worker stopped: "+outcome+" | See core_console.log and headless_loader.log. No desktop fallback.";
  }
  static string Launch(string exe,string year,string job,string seed,bool silent,Action pulse){
   return LaunchHeadless(exe,year,job,seed,pulse);
  }
 }
}