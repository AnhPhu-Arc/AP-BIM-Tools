param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$command=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($command,$utf8)
function One([string]$text,[string]$old,[string]$new){
 if(([regex]::Matches($text,[regex]::Escape($old))).Count -ne 1){throw "CAD settings patch anchor missing or ambiguous: $old"}
 return $text.Replace($old,$new)
}
$source=Join-Path (Split-Path $PSScriptRoot -Parent) 'cad-settings\LastExportSettings.cs'
Copy-Item -LiteralPath $source -Destination (Join-Path $CadExportRoot 'Revit\LastExportSettings.cs') -Force
$s=One $s 'source.SelectedIndex=0;' 'source.SelectedIndex=0;RestoreLastExport();'
$s=One $s 'SelectedPath=folder.Text' 'SelectedPath=Directory.Exists(folder.Text)?folder.Text:Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)'
$s=One $s 'if(result.StartsWith("SUCCESS |",StringComparison.Ordinal)){try{Directory.Delete(work,true);}' 'if(result.StartsWith("SUCCESS |",StringComparison.Ordinal)){SaveLastExport(root);try{Directory.Delete(work,true);}'
$methods=@'
  string ProjectSettingsKey(){try{return doc.PathName??"";}catch{return "";}}
  void SaveLastExport(string actualRoot){
   try{
    var p=new Dictionary<string,string>(StringComparer.Ordinal){
     {"project",ProjectSettingsKey()},{"folder",actualRoot},{"source",source.Text},{"setup",setup.Text},{"version",version.Text},
     {"mode",mode.Text},{"xref",xref.Checked.ToString()},{"dst",dst.Checked.ToString()},{"rule",rule.Text},
     {"combined",combined.Text},{"setName",setName.Text},{"cadHost",cadHost.Text},
     {"columns",columns.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},
     {"gap",gap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}
    };
    LastExportSettings.Save(LastExportSettings.DefaultPath,p);
   }catch(Exception ex){
    status.Text+=" | Không lưu được cấu hình lần xuất: "+ex.Message;
    System.Diagnostics.Trace.WriteLine("AP CAD Export settings save: "+ex);
   }
  }
  void RestoreLastExport(){
   try{
    var p=LastExportSettings.Load(LastExportSettings.DefaultPath);if(p.Count==0)return;
    var notices=new List<string>();
    Action<WF.ComboBox,string,string> restore=(box,key,label)=>{
     string saved=LastExportSettings.Get(p,key,"");if(saved.Length==0)return;
     var items=box.Items.Cast<object>().Select(x=>x.ToString()).ToList();
     int i=LastExportSettings.Index(saved,items);
     if(i>=0)box.SelectedIndex=i;else notices.Add(label+" cũ không còn; dùng lựa chọn hiện tại");
    };
    restore(source,"source","Nguồn Sheet");restore(setup,"setup","DWG Setup");restore(version,"version","Phiên bản DWG");
    restore(mode,"mode","Chế độ");restore(cadHost,"cadHost","AutoCAD");
    rule.Text=LastExportSettings.Get(p,"rule",rule.Text);
    folder.Text=LastExportSettings.Get(p,"folder",folder.Text);
    if(!Directory.Exists(folder.Text))notices.Add("Thư mục lần trước không tồn tại; chọn lại trước khi xuất");
    columns.Value=LastExportSettings.Number(p,"columns",columns.Value,columns.Minimum,columns.Maximum);
    gap.Value=LastExportSettings.Number(p,"gap",gap.Value,gap.Minimum,gap.Maximum);
    if(LastExportSettings.SameProject(LastExportSettings.Get(p,"project",""),ProjectSettingsKey())){
     combined.Text=LastExportSettings.Get(p,"combined",combined.Text);
     setName.Text=LastExportSettings.Get(p,"setName",setName.Text);
    }
    // Restore dependent toggles only after mode; enforce existing A/B/C restrictions.
    xref.Checked=mode.SelectedIndex==0&&LastExportSettings.Flag(p,"xref",xref.Checked);
    dst.Checked=mode.SelectedIndex!=2&&LastExportSettings.Flag(p,"dst",dst.Checked);
    ModeChanged();
    status.Text="Đã khôi phục cấu hình lần xuất thành công gần nhất";
    if(notices.Count>0)status.Text+=" | "+string.Join("; ",notices);
   }catch(Exception ex){
    status.Text="Không đọc được cấu hình cũ; sử dụng cấu hình hiện tại.";
    System.Diagnostics.Trace.WriteLine("AP CAD Export settings load: "+ex);
   }
  }
'@
$s=One $s '  void ChangeSource(){' ($methods+[Environment]::NewLine+'  void ChangeSource(){')
[IO.File]::WriteAllText($command,$s,$utf8)
Write-Host 'V2.7.1 settings persistence injected: restore after initialization, save after confirmed SUCCESS, no overwrite approval persisted.'
