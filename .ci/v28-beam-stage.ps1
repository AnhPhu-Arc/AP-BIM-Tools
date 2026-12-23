$ErrorActionPreference='Stop'
$root=Join-Path (Get-Location).Path 'source\AP.BimTools.Structure'
$dest=Join-Path $root 'BeamV28'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item -LiteralPath '.\beam-v28\BeamTcvn5574.cs','.\beam-v28\BeamRules.cs','.\beam-v28\BeamRebarBuilder.cs','.\beam-v28\BeamPlanCommand.cs' -Destination $dest -Force
$app='.\source\AP.BimTools\Application.cs'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$src=[IO.File]::ReadAllText((Resolve-Path $app),$utf8)
$anchor='AddMenuItem<BeamRebarAxisStudioCommand>(beam,'
$lines=@($src -split '\r?\n')
$matches=@($lines|Where-Object { $_.Contains($anchor) })
if($matches.Count -ne 1){throw 'Beam ribbon anchor missing or ambiguous'}
$new='        beam.AddPushButton(new Autodesk.Revit.UI.PushButtonData("APBeamV28Preview", "AP Beam 2.8 - Preview DEV", typeof(global::APBeamV28.BeamPlanCommand).Assembly.Location, typeof(global::APBeamV28.BeamPlanCommand).FullName));'
$src=$src.Replace($matches[0],$matches[0]+[Environment]::NewLine+$new)
[IO.File]::WriteAllText((Resolve-Path $app),$src,$utf8)
Write-Host 'AP Beam V2.8 DEV source staged; legacy commands unchanged.'
