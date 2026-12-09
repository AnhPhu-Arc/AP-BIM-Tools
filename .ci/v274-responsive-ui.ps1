param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$command=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($command,$utf8)
function One([string]$text,[string]$old,[string]$new){
 if(([regex]::Matches($text,[regex]::Escape($old))).Count -ne 1){throw "CAD responsive UI patch anchor missing or ambiguous: $old"}
 return $text.Replace($old,$new)
}
$helper=Join-Path (Split-Path $PSScriptRoot -Parent) 'cad-ui\ExportUiLayout.cs'
Copy-Item -LiteralPath $helper -Destination (Join-Path $CadExportRoot 'Revit\ExportUiLayout.cs') -Force
$s=One $s 'var split=new WF.SplitContainer{Dock=WF.DockStyle.Fill,Width=1060,SplitterDistance=520}; Controls.Add(split);' 'var split=new WF.SplitContainer{Dock=WF.DockStyle.Fill,Width=1060,SplitterDistance=520}; Controls.Add(split);split.Panel1MinSize=320;split.Panel2MinSize=380;'
$s=One $s 'var left=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new WF.Padding(12)};split.Panel1.Controls.Add(left);' 'var left=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new WF.Padding(12)};left.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));split.Panel1.Controls.Add(left);'
$s=One $s 'source.Width=450;' 'source.Width=Math.Max(1,sb.ClientSize.Width-8);sb.ClientSizeChanged+=(s,e)=>source.Width=Math.Max(1,sb.ClientSize.Width-8);'
$s=One $s 'Text="Chọn tất cả đang hiện"' 'Text="Chọn tất cả"'
$s=One $s 'Text="Bỏ chọn đang hiện"' 'Text="Bỏ chọn"'
$s=One $s 'var right=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=1,AutoScroll=true,Padding=new WF.Padding(14)};split.Panel2.Controls.Add(right);' 'var browse=new WF.Button();lockWhileExport.Add(browse);folder.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);status.Text="Sẵn sàng";var pane=new ExportUiLayout(split.Panel2,folder,browse,status,progress,export,cancel);'
$s=One $s 'void Row(string label,WF.Control c) {right.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));right.Controls.Add(new WF.Label{Text=label,AutoSize=true,Margin=new WF.Padding(0,8,0,3)});c.Dock=WF.DockStyle.Top;right.Controls.Add(c);}' 'void Row(string label,WF.Control c) {pane.AddRow(label,c);}'
$s=One $s 'var fp=new WF.TableLayoutPanel{ColumnCount=2,Height=30,Dock=WF.DockStyle.Top};fp.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));fp.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,45));folder.Dock=WF.DockStyle.Fill;folder.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);fp.Controls.Add(folder,0,0);var browse=new WF.Button{Text="...",Dock=WF.DockStyle.Fill};fp.Controls.Add(browse,1,0);lockWhileExport.Add(browse);Row("Thư mục đầu ra (chỉ hỏi khi trùng tên)",fp);' '// Folder picker is pinned in the fixed footer.'
$s=One $s 'status.Text="Sẵn sàng";status.AutoSize=true;Row("Tiến độ",status);progress.Height=20;right.Controls.Add(progress);var bp=new WF.FlowLayoutPanel{Dock=WF.DockStyle.Top,Height=45};export.Text="XUẤT HỒ SƠ - ONE CLICK";export.AutoSize=true;cancel.Text="Đóng";cancel.AutoSize=true;bp.Controls.Add(export);bp.Controls.Add(cancel);right.Controls.Add(bp);' '// Progress and action buttons are pinned in the fixed footer.'
[IO.File]::WriteAllText($command,$s,$utf8)
Write-Host 'V2.7.4 responsive UI: bounded settings width, vertical scroll, fixed folder and action footer; full path unchanged.'
