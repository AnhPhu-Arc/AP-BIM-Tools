param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$c=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($c,$utf8)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.6 source mismatch: $a"};return $s.Replace($a,$b)}
$s=One $s 'SaveLastExport(root);try{Directory.Delete(work,true);}' 'SaveLastExport(root);ShowEditableBoundaryNotice(work);try{Directory.Delete(work,true);}'
$methods=@'
  void ShowEditableBoundaryNotice(string work){
   try{
    var path=Path.Combine(work,"cad_process.log");
    if(!File.Exists(path))return;
    const string marker="EDITABLE NATIVE RETAINED | ";
    var details=File.ReadLines(path).Where(x=>x.Contains(marker)).Select(x=>x.Substring(x.IndexOf(marker,StringComparison.Ordinal)+marker.Length)).ToList();
    if(details.Count==0)return;
    string sample=string.Join(Environment.NewLine,details.Take(12));
    if(details.Count>12)sample+=Environment.NewLine+"... và "+(details.Count-12)+" Sheet khác.";
    WF.MessageBox.Show(this,"Xuất Model thành công. Có "+details.Count+" Sheet chứa đối tượng cắt biên được giữ nguyên kiểu CAD để chỉnh sửa. Phần vượt viewport có thể còn hiển thị; khoảng cách Sheet đã tính theo nội dung thực tế. Kiểm tra các Sheet này trước khi phát hành."+Environment.NewLine+Environment.NewLine+sample,"AP CAD Export – lưu ý biên viewport",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Information);
   }catch(Exception ex){System.Diagnostics.Trace.WriteLine("Editable boundary notice: "+ex);}
  }
'@
$s=One $s '  void ChangeSource(){' ($methods+[Environment]::NewLine+'  void ChangeSource(){')
[IO.File]::WriteAllText($c,$s,$utf8)
Write-Host 'V2.7.6: native boundary preservation notice after successful export; no extra success log.'
