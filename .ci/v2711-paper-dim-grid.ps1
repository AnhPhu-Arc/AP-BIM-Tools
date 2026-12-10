param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.11 source mismatch: $a"};return $s.Replace($a,$b)}
$c=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($c,$utf8)
$s=One $s 'gap=new WF.NumericUpDown{Minimum=0,Maximum=100000,Value=50};' 'gap=new WF.NumericUpDown{Minimum=0,Maximum=100000,Value=50},gapY=new WF.NumericUpDown{Minimum=0,Maximum=100000,Value=50};'
$s=One $s 'Row("Model - khoảng cách (đơn vị giấy DWG)",gap);' 'Row("Model - khoảng cách ngang giữa mép khung (mm)",gap);Row("Model - khoảng cách đứng giữa mép khung (mm)",gapY);'
$s=One $s 'columns.Enabled=gap.Enabled=m;' 'columns.Enabled=gap.Enabled=gapY.Enabled=m;'
$s=One $s 'columns.Enabled=gap.Enabled=false;' 'columns.Enabled=gap.Enabled=gapY.Enabled=false;'
$s=One $s '{"gap",gap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}' '{"gap",gap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},{"gapY",gapY.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}'
$s=One $s 'gap.Value=LastExportSettings.Number(p,"gap",gap.Value,gap.Minimum,gap.Maximum);' 'gap.Value=LastExportSettings.Number(p,"gap",gap.Value,gap.Minimum,gap.Maximum);gapY.Value=LastExportSettings.Number(p,"gapY",gap.Value,gapY.Minimum,gapY.Maximum);'
$s=One $s 'var planned=(job.Combine||job.Model?' 'if(job.Model)File.WriteAllText(Path.Combine(work,"model-gap-y.txt"),gapY.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));var planned=(job.Combine||job.Model?'
$s=One $s 'opt.MergedViews=!xref.Checked;' 'opt.MergedViews=!xref.Checked;if(job.Model)opt.TargetUnit=ExportUnit.Millimeter;'
$s=One $s 'if(details.Count==0)return;' 'var gapDetails=File.ReadLines(path).Where(x=>x.Contains("EDITABLE GRID ADJUSTED | ")).Select(x=>x.Substring(x.IndexOf("EDITABLE GRID ADJUSTED | ",StringComparison.Ordinal))).ToList();if(details.Count==0&&gapDetails.Count==0)return;'
$s=One $s 'string sample=string.Join(Environment.NewLine,details.Take(12));' 'string sample=(gapDetails.Count==0?"":"Khoảng cách đã tăng để tránh chồng lấn: "+string.Join("; ",gapDetails)+Environment.NewLine)+string.Join(Environment.NewLine,details.Take(12));'
[IO.File]::WriteAllText($c,$s,$utf8)
$p=Join-Path $CadExportRoot 'Cad\Processor.cs'
$s=[IO.File]::ReadAllText($p,$utf8)
$s=One $s 'MergeEditable(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips);' @'
double verticalGap=j.Gap;string gapPath=Path.Combine(work,"model-gap-y.txt");
       if(File.Exists(gapPath)&&(!double.TryParse(File.ReadAllText(gapPath),System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out verticalGap)||verticalGap<0||verticalGap>100000))throw new System.Exception("Invalid Model C vertical gap in mm");
       MergeEditable(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips,verticalGap);
'@
[IO.File]::WriteAllText($p,$s,$utf8)
Write-Host 'V2.7.11: paper mm export, exact separate X/Y frame gaps, saved preferences and explicit collision adjustment notice.'
