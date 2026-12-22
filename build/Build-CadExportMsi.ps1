# Direct multi-host C# build and MSI packager for AP-BIM Tools Full & AP CAD Export Standalone.
# Builds straight from source/AP.BimTools and source/CadSheetExport with zero patch scripts or bundled zips.
param(
  [string]$Version = '2.7.25',
  [ValidateSet('All', 'Standalone', 'Full')][string]$Edition = 'All',
  [string]$WorkDir = $(if ($env:RUNNER_TEMP) { Join-Path $env:RUNNER_TEMP 'ap-cad-build' } else { Join-Path (Get-Location).Path '.build-work' }),
  [switch]$SkipTests,
  [switch]$SkipRevitFull
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid Version '$Version'. Expected Major.Minor.Patch (e.g. 2.7.21)." }
$tag = $Version.Replace('.', '')
$root = (Resolve-Path -LiteralPath (Split-Path $PSScriptRoot -Parent)).ProviderPath
$module = Join-Path $root 'source\CadSheetExport'
$outDir = Join-Path $root 'output'
$compatOut = Join-Path $outDir 'compatibility'
New-Item -ItemType Directory -Path $WorkDir, $outDir, $compatOut -Force | Out-Null

function Need([string]$p) {
  if (!(Test-Path -LiteralPath $p)) { throw "Missing required path: $p" }
  return (Resolve-Path -LiteralPath $p).ProviderPath
}
function Run([string]$exe, [string[]]$argList) {
  & $exe @argList | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $exe $($argList -join ' ')" }
}
function Find-File([string]$dir, [string]$name) {
  return (Get-ChildItem -LiteralPath $dir -Filter $name -Recurse -File -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -First 1)
}
function Copy-Exact([string]$src, [string]$dest, [string[]]$names) {
  New-Item -ItemType Directory -Force -Path $dest | Out-Null
  foreach ($n in $names) { Copy-Item -LiteralPath (Need (Join-Path $src $n)) -Destination $dest -Force }
}
function Copy-Optional([string]$src, [string]$dest, [string[]]$names) {
  foreach ($n in $names) {
    $p = Join-Path $src $n
    if (Test-Path -LiteralPath $p -PathType Leaf) { Copy-Item -LiteralPath $p -Destination $dest -Force }
  }
}
function Download-File([string]$uri, [string]$dest, [int]$minBytes = 1024, [switch]$RequireMZ) {
  $partial = $dest + '.partial'
  $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
  for ($attempt = 1; $attempt -le 4; $attempt++) {
    if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
    try {
      Write-Host "Downloading ($attempt/4): $uri"
      if ($curl -and $attempt -le 3) {
        & $curl.Source --fail --location --silent --show-error --connect-timeout 30 --max-time 420 --retry 2 --retry-delay 5 --retry-all-errors --output $partial $uri
        if ($LASTEXITCODE -ne 0) { throw "curl failed with exit $LASTEXITCODE" }
      } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $partial -TimeoutSec 420
      }
      if (!(Test-Path -LiteralPath $partial)) { throw 'Transfer did not create file.' }
      $f = Get-Item -LiteralPath $partial
      if ($f.Length -lt $minBytes) { throw "Unexpectedly small download: $($f.Length) bytes" }
      if ($RequireMZ) {
        $fs = [IO.File]::OpenRead($partial)
        try { if ($fs.ReadByte() -ne 77 -or $fs.ReadByte() -ne 90) { throw 'Downloaded file is not a Windows executable (MZ).' } }
        finally { $fs.Dispose() }
      }
      Move-Item -LiteralPath $partial -Destination $dest -Force
      return
    } catch {
      Write-Warning "Download attempt ${attempt} failed: $($_.Exception.Message)"
      if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
      if ($attempt -lt 4) { Start-Sleep -Seconds (5 * $attempt) }
    }
  }
  throw "Failed to download after 4 attempts: $uri"
}
function Build-CadProject([string]$project, [string]$tfm, [string]$dest, [string[]]$props, [string]$log) {
  New-Item -ItemType Directory -Force -Path $dest | Out-Null
  $obj = (Join-Path $dest 'obj').Replace('\', '/').TrimEnd('/') + '/'
  $common = @("-p:TargetFramework=$tfm", "-p:TargetFrameworks=$tfm", "-p:BaseIntermediateOutputPath=$obj", "-p:MSBuildProjectExtensionsPath=$obj", "-p:Version=$Version", '-p:DeployAddin=false', '-p:LaunchRevit=false') + $props
  $oldObj = Join-Path (Split-Path -Parent $project) 'obj'
  if (Test-Path -LiteralPath $oldObj) { Remove-Item -LiteralPath $oldObj -Recurse -Force }
  & dotnet restore $project @common --force 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath ($log + '.restore') | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE); see $log.restore" }
  $buildArgs = @('build', $project, '-c', 'Release', '-o', $dest, '--no-restore') + $common
  & dotnet @buildArgs 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $log | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE); see $log" }
}
function Get-CadRefs([string]$label, [string]$desktopVer, [string]$coreVer, [string]$modelVer) {
  $refDir = Join-Path $WorkDir "cad-ref-$label"
  if ((Test-Path (Join-Path $refDir 'acmgd.dll')) -and (Test-Path (Join-Path $refDir 'accoremgd.dll')) -and (Test-Path (Join-Path $refDir 'acdbmgd.dll'))) {
    return $refDir
  }
  New-Item -ItemType Directory -Force -Path $refDir | Out-Null
  foreach ($pair in @(@('autocad.net', $desktopVer), @('autocad.net.core', $coreVer), @('autocad.net.model', $modelVer))) {
    $pkg = $pair[0]; $ver = $pair[1]
    $zip = Join-Path $WorkDir "$pkg.$ver.zip"
    $dir = Join-Path $WorkDir "$pkg.$ver"
    if (!(Test-Path -LiteralPath $zip)) {
      Download-File "https://api.nuget.org/v3-flatcontainer/$pkg/$ver/$pkg.$ver.nupkg" $zip 1024
    }
    if (!(Test-Path -LiteralPath $dir)) { Expand-Archive -LiteralPath $zip -DestinationPath $dir -Force }
    foreach ($n in 'acmgd.dll', 'accoremgd.dll', 'acdbmgd.dll') {
      $f = Find-File $dir $n
      if ($f) { Copy-Item -LiteralPath $f.FullName -Destination $refDir -Force }
    }
  }
  foreach ($n in 'acmgd.dll', 'accoremgd.dll', 'acdbmgd.dll') { [void](Need (Join-Path $refDir $n)) }
  return $refDir
}
function Ensure-ObjectArxInterop {
  $interop = Join-Path $WorkDir 'interop'
  $dbx = Join-Path $interop 'AxDbInterop.dll'
  $activex = Join-Path $interop 'AcadActiveXInterop.dll'
  $sso = Join-Path $interop 'CadSso.dll'
  if ((Test-Path -LiteralPath $dbx) -and (Test-Path -LiteralPath $activex) -and (Test-Path -LiteralPath $sso)) {
    Write-Host "Reusing cached COM interop assemblies in $interop"
    return $interop
  }
  New-Item -ItemType Directory -Force -Path $interop | Out-Null
  $sdkDir = Join-Path $WorkDir 'ObjectARX'
  $sdk = Join-Path $WorkDir 'objectarx2021.exe'
  New-Item -ItemType Directory -Force -Path $sdkDir | Out-Null
  $tlb = Find-File $sdkDir 'AcSmComponents24.tlb'
  if (!$tlb) {
    if (!(Test-Path -LiteralPath $sdk)) {
      Download-File 'https://download.autodesk.com/esd/objectarx/2021/objectarx_for_autocad_2021_win_64bit_dlm.sfx.exe' $sdk 1048576 -RequireMZ
    }
    $sevenZip = (Get-Command 7z.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1)
    if (!$sevenZip -and (Test-Path 'C:\Program Files\7-Zip\7z.exe')) { $sevenZip = 'C:\Program Files\7-Zip\7z.exe' }
    if ($sevenZip) {
      $oldEap = $ErrorActionPreference
      $ErrorActionPreference = 'Continue'
      try { & $sevenZip x -t7z -y ("-o" + $sdkDir) $sdk 2>&1 | Out-Null } finally { $ErrorActionPreference = $oldEap }
      $tlb = Find-File $sdkDir 'AcSmComponents24.tlb'
    }
    if (!$tlb) {
      $sig = Get-AuthenticodeSignature -FilePath $sdk
      if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Autodesk') {
        throw "Cannot verify Autodesk SFX signature: $($sig.Status)"
      }
      $p = Start-Process -FilePath $sdk -ArgumentList @('-suppresslaunch', '-d', ('"' + $sdkDir + '"')) -PassThru
      if (!$p.WaitForExit(240000)) { try { $p.Kill() } catch {}; throw 'Autodesk SDK extraction timed out.' }
      $tlb = Find-File $sdkDir 'AcSmComponents24.tlb'
      if (!$tlb -and (Test-Path 'C:\Autodesk')) { $tlb = Find-File 'C:\Autodesk' 'AcSmComponents24.tlb' }
    }
    if (!$tlb) { throw 'AcSmComponents24.tlb absent after official ObjectARX SDK extraction.' }
  }
  $searchRoot = Split-Path -Parent $tlb.FullName
  $axdb = Find-File $sdkDir 'axdb24enu.tlb'; if (!$axdb) { $axdb = Find-File 'C:\Autodesk' 'axdb24enu.tlb' }
  $acax = Find-File $sdkDir 'acax24enu.tlb'; if (!$acax) { $acax = Find-File 'C:\Autodesk' 'acax24enu.tlb' }
  if (!$axdb -or !$acax) { throw "ObjectARX ActiveX TLBs not found near $searchRoot" }

  $tools = Join-Path ${env:ProgramFiles(x86)} 'Microsoft SDKs\Windows'
  $tlbimp = Get-ChildItem -LiteralPath $tools -Filter TlbImp.exe -Recurse -File | Where-Object { $_.DirectoryName -match '\\x64$' } | Sort-Object FullName -Descending | Select-Object -First 1
  if (!$tlbimp) { throw 'TlbImp.exe (x64) not found under Windows SDKs.' }

  Run $tlbimp.FullName @($axdb.FullName, ("/out:" + $dbx), '/machine:X64')
  Run $tlbimp.FullName @($acax.FullName, ("/out:" + $activex), ("/reference:" + $dbx), ("/tlbreference:" + $axdb.FullName), '/machine:X64')
  Run $tlbimp.FullName @($tlb.FullName, ("/out:" + $sso), '/namespace:CadSso', '/machine:X64', ("/reference:" + $dbx), ("/reference:" + $activex), ("/tlbreference:" + $axdb.FullName), ("/tlbreference:" + $acax.FullName))
  foreach ($f in @($dbx, $activex, $sso)) { [void](Need $f) }

  # Verify COM import completeness
  $loaded = @([Reflection.Assembly]::LoadFrom($dbx), [Reflection.Assembly]::LoadFrom($activex), [Reflection.Assembly]::LoadFrom($sso))
  $type = $loaded[2].GetType('CadSso.AcSmAcDbLayoutReference', $true)
  $types = @($type) + @($type.GetInterfaces())
  if (!(@($types | ForEach-Object { $_.GetMethods() } | Where-Object { $_.Name -eq 'SetName' }).Count)) {
    throw 'Incomplete COM import: AcSmAcDbLayoutReference.SetName not available.'
  }
  Write-Host 'COM API check passed: AcSmAcDbLayoutReference.SetName'
  return $interop
}
function Ensure-Wix {
  $wixDir = Join-Path $WorkDir 'wix'
  $wix = Join-Path $wixDir 'wix.exe'
  if (!(Test-Path -LiteralPath $wix)) {
    New-Item -ItemType Directory -Force -Path $wixDir | Out-Null
    Run 'dotnet' @('tool', 'install', 'wix', '--version', '7.0.1', '--tool-path', $wixDir)
    Run $wix @('eula', 'accept', 'wix7')
    Run $wix @('extension', 'add', '-g', 'WixToolset.UI.wixext/7.0.1')
  }
  $env:PATH = "$wixDir;$env:PATH"
  return $wix
}

Push-Location -LiteralPath $root
try {
  # 1. Unit tests
  if (!$SkipTests) {
    Write-Host '=== Running Unit Tests ==='
    Run 'dotnet' @('run', '--project', '.\tests\CadSettings.Tests\Tests.csproj', '-c', 'Release')
    Run 'dotnet' @('run', '--project', '.\tests\CadUi.Tests\Tests.csproj', '-c', 'Release')
  }

  # 2. Build AP-BIM Tools Full host suite (also populates Nice3point Revit API NuGet packages)
  Write-Host '=== Building AP-BIM Tools Host Suite (Revit 2023-2027) ==='
  if ($Edition -in 'All', 'Full' -and !$SkipRevitFull) {
    foreach ($y in 23..27) {
      Run 'dotnet' @('build', '.\AP-BIM-Tools.slnx', '-c', "Release.R$y", '-p:DeployAddin=false', '-p:LaunchRevit=false')
    }
  } else {
    foreach ($y in 23..27) {
      Run 'dotnet' @('restore', '.\source\AP.BimTools\AP.BimTools.csproj', "-p:Configuration=Release.R$y")
    }
  }

  # 3. Prepare transient Autodesk SDK references & COM interop
  Write-Host '=== Preparing Autodesk SDK References ==='
  $cad21Ref = Get-CadRefs '2021' '24.0.0' '24.0.0' '24.0.0'
  $interop = Ensure-ObjectArxInterop
  $sso = Need (Join-Path $interop 'CadSso.dll')

  # 4. Compile CadSheetExport multi-host matrix directly from source/CadSheetExport
  Write-Host '=== Compiling CadSheetExport Multi-Host Matrix ==='
  $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
  $report = New-Object 'System.Collections.Generic.List[object]'
  function Record($hostName, $runtime, $state, $detail) {
    $report.Add([pscustomobject]@{ Host = $hostName; Runtime = $runtime; Compile = $state; RuntimeTest = 'NOT TESTED'; Detail = $detail })
    $report | Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $compatOut 'compile-matrix.csv')
  }

  Push-Location -LiteralPath $module
  try {
    foreach ($y in 2023..2027) {
      $tfm = if ($y -le 2024) { 'net48' } elseif ($y -le 2026) { 'net8.0-windows' } else { 'net10.0-windows' }
      try {
        $ref = Join-Path $WorkDir "revit-ref-$y"
        New-Item -ItemType Directory -Force -Path $ref | Out-Null
        foreach ($name in 'RevitAPI', 'RevitAPIUI') {
          $p = Need (Join-Path $nuget ('nice3point.revit.api.' + $name.ToLowerInvariant()))
          $versions = @(Get-ChildItem -LiteralPath $p -Directory | Where-Object { $_.Name -match ("^" + $y + "\.") } | Sort-Object { [version](($_.Name -split '-')[0]) })
          if (!$versions.Count) { throw "No Revit $y API package found: $name" }
          $f = Find-File $versions[0].FullName "$name.dll"
          if (!$f) { throw "API reference missing: $name" }
          Copy-Item -LiteralPath $f.FullName -Destination $ref -Force
        }
        $dest = Join-Path $compatOut "Revit\$y"
        Build-CadProject 'Revit\Revit.csproj' $tfm $dest @("-p:RevitPath=$($ref.Replace('\', '/').TrimEnd('/'))") (Join-Path $compatOut "Revit-$y.log")
        [void](Need (Join-Path $dest 'CadSheetExport.Revit.dll'))
        if (@(Get-ChildItem -LiteralPath $dest -Recurse -File | Where-Object { $_.Name -match '^RevitAPI(UI)?\.dll$' }).Count) {
          throw 'Autodesk Revit API leaked into candidate output.'
        }
        Record "Revit $y" $tfm 'PASS' 'Compiled directly from source/CadSheetExport'
      } catch {
        Record "Revit $y" $tfm 'FAIL' $_.Exception.Message
      }
    }

    $cadTargets = @(
      @{ Host = '2021'; Runtime = 'net48'; Desktop = '24.0.0'; Core = '24.0.0'; Model = '24.0.0' },
      @{ Host = '2025'; Runtime = 'net8.0-windows'; Desktop = '25.0.1'; Core = '25.0.0'; Model = '25.0.0' },
      @{ Host = '2026-net8'; Runtime = 'net8.0-windows'; Desktop = '25.1.0'; Core = '25.1.0'; Model = '25.1.0' },
      @{ Host = '2026-net10'; Runtime = 'net10.0-windows'; Desktop = '25.1.1'; Core = '25.1.1'; Model = '25.1.1' },
      @{ Host = '2027'; Runtime = 'net10.0-windows'; Desktop = '26.0.0'; Core = '26.0.0'; Model = '26.0.0' }
    )
    foreach ($t in $cadTargets) {
      try {
        $ref = Get-CadRefs $t.Host $t.Desktop $t.Core $t.Model
        foreach ($p in @(
            @('Cad\Cad.csproj', 'Desktop', 'CadSheetExport.AutoCAD.dll'),
            @('Core\Core.csproj', 'Headless', 'CadSheetExport.HeadlessEngine.dll'),
            @('CoreLoader\CoreLoader.csproj', 'Loader', 'CadSheetExport.HeadlessLoader.dll')
          )) {
          $dest = Join-Path $compatOut ("CAD\" + $t.Host + "\" + $p[1])
          Build-CadProject $p[0] $t.Runtime $dest @("-p:CadPath=$($ref.Replace('\', '/').TrimEnd('/'))", "-p:SsoPath=$($sso.Replace('\', '/'))") (Join-Path $compatOut ("CAD-" + $t.Host + "-" + $p[1] + ".log"))
          $dll = Need (Join-Path $dest $p[2])
          if (@(Get-ChildItem -LiteralPath $dest -Recurse -File | Where-Object { $_.Name -match '^(acmgd|accoremgd|acdbmgd|AcSmComponents)\.dll$' }).Count) {
            throw 'Autodesk AutoCAD API leaked into candidate output.'
          }
          if ($p[1] -in 'Headless', 'Loader') {
            if ($t.Runtime -eq 'net48') {
              $meta = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
              $refs = $meta.GetReferencedAssemblies() | ForEach-Object { $_.Name }
              if ($refs -contains 'acmgd' -or $refs -contains 'AcMgd') { throw "Headless module references AcMgd: $dll" }
              if ($p[1] -eq 'Loader' -and @($refs | Where-Object { $_ -in 'CadSso', 'AxDbInterop', 'AcadActiveXInterop', 'CadSheetExport.HeadlessEngine' }).Count) {
                throw "Loader has unexpected eager dependency: $($refs -join ', ')"
              }
            } else {
              $depsPath = [IO.Path]::ChangeExtension($dll, '.deps.json')
              if (Test-Path -LiteralPath $depsPath) {
                $depsText = Get-Content -LiteralPath $depsPath -Raw
                if ($depsText -match '(?i)"acmgd(\.dll)?"') { throw "Headless module deps.json references AcMgd: $depsPath" }
                if ($p[1] -eq 'Loader' -and $depsText -match '(?i)"(CadSso|AxDbInterop|AcadActiveXInterop|CadSheetExport\.HeadlessEngine)(\.dll)?"') {
                  throw "Loader deps.json has unexpected eager dependency: $depsPath"
                }
              }
            }
          }
        }
        Record ("AutoCAD " + $t.Host) $t.Runtime 'PASS' 'Compiled directly from source/CadSheetExport'
      } catch {
        Record ("AutoCAD " + $t.Host) $t.Runtime 'FAIL' $_.Exception.Message
      }
    }
  } finally { Pop-Location }

  $report | Format-Table -AutoSize | Out-Host
  if (@($report | Where-Object { $_.Compile -eq 'FAIL' }).Count) {
    throw 'One or more multi-host compile targets failed. See output/compatibility/*.log'
  }

  # 5. Stage multi-host payload
  Write-Host "=== Staging Multi-Host Payload ($Version) ==="
  $stage = Join-Path $WorkDir 'multihost-stage'
  if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
  New-Item -ItemType Directory -Path $stage -Force | Out-Null

  $cadManifest = @'
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns><AddIn Type="Application"><Name>AP-BIM Tools CAD Export</Name><Assembly>AP.CadExport\CadSheetExport.Revit.dll</Assembly><AddInId>CB70258D-1DD7-4C5C-B6C3-689F3A63E235</AddInId><FullClassName>CadSheetExport.App</FullClassName><VendorId>CSEX</VendorId><VendorDescription>AP-BIM Tools CAD Export module</VendorDescription></AddIn></RevitAddIns>
'@
  foreach ($y in 2023..2027) {
    $dst = Join-Path $stage "Revit\$y"
    Copy-Exact (Join-Path $compatOut "Revit\$y") (Join-Path $dst 'AP.CadExport') @('CadSheetExport.Revit.dll')
    Copy-Optional (Join-Path $compatOut "Revit\$y") (Join-Path $dst 'AP.CadExport') @('CadSheetExport.Revit.deps.json', 'CadSheetExport.Revit.dll.config')
    [IO.File]::WriteAllText((Join-Path $dst 'zzz.AP.BimTools.CadExport.addin'), $cadManifest, (New-Object System.Text.UTF8Encoding($false)))
  }

  $series = @('24.0', '24.1', '24.2', '24.3', '25.0', '25.1', '26.0')
  function Write-PackageXml([string]$dest, [string]$year, [string]$release, [bool]$headless) {
    $code = '{' + [guid]::NewGuid().ToString().ToUpperInvariant() + '}'
    if ($headless) {
      $xml = @"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AppVersion="$Version" ProductCode="$code" Name="AP CAD Headless $year" Description="AP CAD Export $Version runtime candidate">
  <CompanyDetails Name="AP" />
  <Components>
    <RuntimeRequirements OS="Win64" SeriesMin="R$release" SeriesMax="R$release" />
    <ComponentEntry AppName="AP CSE Headless" ModuleName="./Contents/CadSheetExport.HeadlessLoader.dll" AppType=".Net" LoadOnCommandInvocation="True" LoadOnAutoCADStartup="False">
      <Commands GroupName="AP_CSE_HEADLESS"><Command Global="CSEHEADLESS" Local="CSEHEADLESS" /></Commands>
    </ComponentEntry>
  </Components>
</ApplicationPackage>
"@
    } else {
      $xml = @"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="AutoCAD" Name="AP CAD Export $year" AppVersion="$Version" ProductCode="$code" Description="AP CAD Export $Version runtime candidate">
  <CompanyDetails Name="AP" />
  <Components>
    <RuntimeRequirements OS="Win64" Platform="AutoCAD*" SeriesMin="R$release" SeriesMax="R$release" />
    <ComponentEntry AppName="AP-BIM CAD Export" ModuleName="./Contents/CadSheetExport.AutoCAD.dll" AppType=".Net" LoadOnCommandInvocation="True" LoadOnAutoCADStartup="True">
      <Commands GroupName="CSE_COMMANDS"><Command Global="CSEPROCESS" Local="CSEPROCESS" /><Command Global="CSEHEALTH" Local="CSEHEALTH" /><Command Global="CSEAUTO" Local="CSEAUTO" /><Command Global="CSEPROBE" Local="CSEPROBE" /><Command Global="CSEOPENSET" Local="CSEOPENSET" /></Commands>
    </ComponentEntry>
  </Components>
</ApplicationPackage>
"@
    }
    [IO.File]::WriteAllText((Join-Path $dest 'PackageContents.xml'), $xml, (New-Object System.Text.UTF8Encoding($false)))
  }
  function Stage-Head([string]$year, [string]$runtime, [string]$release, [string]$slot) {
    $dest = Join-Path $stage "Headless\$year\$slot\AP.CSE.Headless.bundle"
    $contents = Join-Path $dest 'Contents'
    $base = Join-Path $compatOut "CAD\$runtime"
    Copy-Exact (Join-Path $base 'Headless') $contents @('CadSheetExport.HeadlessEngine.dll')
    Copy-Exact (Join-Path $base 'Loader') $contents @('CadSheetExport.HeadlessLoader.dll')
    Copy-Exact $interop $contents @('CadSso.dll', 'AxDbInterop.dll', 'AcadActiveXInterop.dll')
    Copy-Optional (Join-Path $base 'Headless') $contents @('CadSheetExport.HeadlessEngine.deps.json')
    Copy-Optional (Join-Path $base 'Loader') $contents @('CadSheetExport.HeadlessLoader.deps.json')
    Write-PackageXml $dest $year $release $true
  }

  foreach ($y in 2021..2027) {
    $release = $series[$y - 2021]
    $runtime = switch ($y) { 2025 { '2025' } 2026 { '2026-net8' } 2027 { '2027' } default { '2021' } }
    $dest = Join-Path $stage "Desktop\CADSheetExport.$y.bundle"
    $contents = Join-Path $dest 'Contents'
    $base = Join-Path $compatOut "CAD\$runtime\Desktop"
    Copy-Exact $base $contents @('CadSheetExport.AutoCAD.dll')
    Copy-Exact $interop $contents @('CadSso.dll', 'AxDbInterop.dll', 'AcadActiveXInterop.dll')
    Copy-Optional $base $contents @('CadSheetExport.AutoCAD.deps.json')
    Write-PackageXml $dest "$y" $release $false
    "$y" | Set-Content -LiteralPath (Join-Path $dest 'host.txt') -Encoding ASCII
    Stage-Head "$y" $runtime $release 'HeadlessApp'
    if ($y -eq 2026) { Stage-Head "$y" '2026-net10' $release 'HeadlessApp-net10' }
  }
  Write-Host "Staged 5 Revit addins, 7 Desktop bundles, 8 Headless bundles at $stage"

  # 6. Ensure WiX 7.0.1
  $wix = Ensure-Wix

  # 7. Build Standalone MSI
  if ($Edition -in 'All', 'Standalone') {
    Write-Host "=== Building Standalone MSI ($Version) ==="
    $ns = 'http://wixtoolset.org/schemas/v4/wxs'
    $doc = New-Object System.Xml.XmlDocument
    function Node($parent, [string]$name, [hashtable]$attrs) {
      $e = $doc.CreateElement($name, $ns)
      foreach ($key in $attrs.Keys) { $e.SetAttribute($key, [string]$attrs[$key]) }
      [void]$parent.AppendChild($e)
      return ,$e
    }
    function WId([string]$prefix, [string]$key) {
      $sha = [Security.Cryptography.SHA256]::Create()
      try { $hex = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($key.ToLowerInvariant())))).Replace('-', ''); return $prefix + $hex.Substring(0, 30) }
      finally { $sha.Dispose() }
    }
    $script:expected = @()
    $script:components = @()
    $top = Node $doc 'Wix' @{}
    $pkg = Node $top 'Package' @{ Name = "AP CAD Export $Version RC"; Manufacturer = 'AP BIM Tools'; Version = $Version; UpgradeCode = '39A83E67-0A17-48A0-B328-68386F8CE19B'; Scope = 'perMachine' }
    $null = Node $pkg 'MajorUpgrade' @{ AllowSameVersionUpgrades = 'yes'; IgnoreLanguage = 'yes'; MigrateFeatures = 'no'; Schedule = 'afterInstallInitialize'; DowngradeErrorMessage = 'A newer AP BIM Tools edition is installed. Uninstall it before switching editions.' }
    $null = Node $pkg 'MediaTemplate' @{ EmbedCab = 'yes' }
    function New-PayloadDir($parent, [string]$name, [string]$key) { return ,(Node $parent 'Directory' @{ Id = (WId 'D' $key); Name = $name }) }
    function PutFile($parent, [string]$source, [string]$key) {
      $file = Get-Item -LiteralPath $source
      if ($file.Name -match '^(AP\.BimTools|RevitAPI(UI)?|acmgd|acdbmgd|accoremgd|AcSmComponents)\.dll$') { throw "Disallowed standalone payload: $($file.Name)" }
      $cid = WId 'C' $key
      $component = Node $parent 'Component' @{ Id = $cid; Guid = '*'; Bitness = 'always64' }
      $null = Node $component 'File' @{ Id = (WId 'F' $key); Source = $file.FullName; Name = $file.Name; KeyPath = 'yes' }
      $script:components += $cid
      $script:expected += [pscustomobject]@{ Name = $file.Name; Hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash; Path = $key }
    }
    function PutTree($parent, [string]$source, [string]$key) {
      [void](Need $source)
      foreach ($f in Get-ChildItem -LiteralPath $source -File) { PutFile $parent $f.FullName ($key + '/' + $f.Name) }
      foreach ($d in Get-ChildItem -LiteralPath $source -Directory) { $k = $key + '/' + $d.Name; $child = New-PayloadDir $parent $d.Name $k; PutTree $child $d.FullName $k }
    }
    $common = Node $pkg 'StandardDirectory' @{ Id = 'CommonAppDataFolder' }
    $autodesk = New-PayloadDir $common 'Autodesk' 'ProgramData/Autodesk'
    $revit = New-PayloadDir $autodesk 'Revit' 'ProgramData/Autodesk/Revit'
    $addins = New-PayloadDir $revit 'Addins' 'ProgramData/Autodesk/Revit/Addins'
    foreach ($y in 2023..2027) {
      $key = "ProgramData/Autodesk/Revit/Addins/$y"
      $rd = New-PayloadDir $addins "$y" $key
      PutTree $rd (Join-Path $stage "Revit\$y") $key
    }
    $roam = Node $pkg 'StandardDirectory' @{ Id = 'AppDataFolder' }
    $legacyAutodesk = Node $roam 'Directory' @{ Id = 'ApLegacyAutodesk'; Name = 'Autodesk' }
    $legacyRevit = Node $legacyAutodesk 'Directory' @{ Id = 'ApLegacyRevit'; Name = 'Revit' }
    $legacyAddins = Node $legacyRevit 'Directory' @{ Id = 'ApLegacyAddins'; Name = 'Addins' }
    foreach ($y in 2023..2027) {
      $userDir = Node $legacyAddins 'Directory' @{ Id = "ApLegacyYear$y"; Name = "$y" }
      $id = WId 'C' "ProgramData/Autodesk/Revit/Addins/$y/zzz.AP.BimTools.CadExport.addin"
      $matches = @($doc.GetElementsByTagName('Component', $ns) | Where-Object { $_.GetAttribute('Id') -eq $id })
      if ($matches.Count -ne 1) { throw "Missing standalone CAD manifest component for $y" }
      $component = $matches[0]
      $null = Node $component 'RemoveFile' @{ Id = "ApLegacyUserFull$y"; Name = 'AP.BimTools.addin'; Directory = $userDir.GetAttribute('Id'); On = 'install' }
      $null = Node $component 'RemoveFile' @{ Id = "ApLegacyUserCad$y"; Name = 'zzz.AP.BimTools.CadExport.addin'; Directory = $userDir.GetAttribute('Id'); On = 'install' }
      $null = Node $component 'RemoveFile' @{ Id = "ApLegacyMachineFull$y"; Name = 'AP.BimTools.addin'; On = 'install' }
    }
    $plugins = New-PayloadDir $autodesk 'ApplicationPlugins' 'ProgramData/Autodesk/ApplicationPlugins'
    foreach ($y in 2021..2027) {
      $name = "CADSheetExport.$y.bundle"
      $key = "ProgramData/Autodesk/ApplicationPlugins/$name"
      $cd = New-PayloadDir $plugins $name $key
      PutTree $cd (Join-Path $stage "Desktop\$name") $key
    }
    $pf = Node $pkg 'StandardDirectory' @{ Id = 'ProgramFiles64Folder' }
    $ap = New-PayloadDir $pf 'AP-BIM Tools' 'ProgramFiles/AP-BIM Tools'
    $engine = New-PayloadDir $ap 'CAD Engine' 'ProgramFiles/AP-BIM Tools/CAD Engine'
    PutTree $engine (Join-Path $stage 'Headless') 'ProgramFiles/AP-BIM Tools/CAD Engine'
    $feature = Node $pkg 'Feature' @{ Id = 'CadExportOnly'; Title = 'CAD Export'; Level = '1' }
    foreach ($id in $script:components) { $null = Node $feature 'ComponentRef' @{ Id = $id } }

    $wxs = Join-Path $WorkDir "AP-CAD-Export-$tag-Standalone.wxs"
    $doc.Save($wxs)
    $standaloneMsi = Join-Path $outDir "AP-CAD-Export-$Version-Standalone-RC.msi"
    Run $wix @('build', '-arch', 'x64', '-o', $standaloneMsi, $wxs)
    [void](Need $standaloneMsi)

    $extract = Join-Path $WorkDir "standalone-$tag-admin-extract"
    if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
    New-Item -ItemType Directory -Path $extract -Force | Out-Null
    $p = Start-Process msiexec.exe -ArgumentList @('/a', ('"' + $standaloneMsi + '"'), '/qn', ('TARGETDIR="' + $extract + '"'), '/norestart') -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Standalone MSI extraction failed: $($p.ExitCode)" }
    $actual = @(Get-ChildItem -LiteralPath $extract -Recurse -File | Where-Object { $_.Extension -ne '.msi' } | ForEach-Object { [pscustomobject]@{ Name = $_.Name; Hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
    $expectedKeys = @($script:expected | ForEach-Object { $_.Name + '|' + $_.Hash } | Sort-Object)
    $actualKeys = @($actual | ForEach-Object { $_.Name + '|' + $_.Hash } | Sort-Object)
    if (Compare-Object $expectedKeys $actualKeys) { throw "Standalone MSI payload differs from staging files." }
    if (@($actual | Where-Object { $_.Name -like '*.addin' }).Count -ne 5) { throw 'Standalone MSI must contain exactly 5 Revit manifests.' }
    $script:expected | Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $outDir "Standalone-$tag-Payload.csv")
    $hash = (Get-FileHash -LiteralPath $standaloneMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  AP-CAD-Export-$Version-Standalone-RC.msi" | Set-Content -Encoding ASCII (Join-Path $outDir "Standalone-$tag-SHA256.txt")
    Write-Host "PASS Standalone MSI: $standaloneMsi | SHA256=$hash"
  }

  # 8. Build Full MSI via WixSharp (install/Installer.csproj)
  if ($Edition -in 'All', 'Full') {
    Write-Host "=== Building Full MSI ($Version) ==="
    $publish = @()
    foreach ($y in 2023..2027) {
      $dir = Join-Path $root "source\AP.BimTools\bin\publish\$y"
      [void](Need (Join-Path $dir 'AP.BimTools.addin'))
      if (!(Find-File $dir 'AP.BimTools.dll')) { throw "Missing AP.BimTools.dll under $dir" }
      $oldCad = Join-Path $dir 'AP.CadExport'
      if (Test-Path -LiteralPath $oldCad) { Remove-Item -LiteralPath $oldCad -Recurse -Force }
      Copy-Item -Path (Join-Path $stage "Revit\$y\*") -Destination $dir -Recurse -Force
      $publish += $dir
    }
    $env:AP_STAGE_DIR = $stage
    Run 'dotnet' (@('run', '--project', '.\install\Installer.csproj', '--', $Version) + $publish)
    $built = Need (Join-Path $outDir "AP-BIM-Tools-$Version.msi")
    $fullMsi = Join-Path $outDir "AP-BIM-Tools-$Version-Full-RC.msi"
    Move-Item -LiteralPath $built -Destination $fullMsi -Force

    $extract = Join-Path $WorkDir "full-$tag-admin-extract"
    if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
    New-Item -ItemType Directory -Path $extract -Force | Out-Null
    $p = Start-Process msiexec.exe -ArgumentList @('/a', ('"' + $fullMsi + '"'), '/qn', ('TARGETDIR="' + $extract + '"'), '/norestart') -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Full MSI extraction failed: $($p.ExitCode)" }
    $actual = @(Get-ChildItem -LiteralPath $extract -Recurse -File)
    $expected = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { $_.Name + '|' + (Get-FileHash -LiteralPath $_.FullName).Hash })
    $keys = @($actual | ForEach-Object { $_.Name + '|' + (Get-FileHash -LiteralPath $_.FullName).Hash })
    $actualCount = @{}
    foreach ($k in $keys) { if (!$actualCount.ContainsKey($k)) { $actualCount[$k] = 0 }; $actualCount[$k]++ }
    foreach ($k in $expected) {
      if (!$actualCount.ContainsKey($k) -or $actualCount[$k] -lt 1) { throw "Full MSI missing staged file: $k" }
      $actualCount[$k]--
    }
    foreach ($y in 2023..2027) {
      foreach ($n in @('AP.BimTools.addin', 'zzz.AP.BimTools.CadExport.addin')) {
        $found = @($actual | Where-Object { $_.Name -eq $n -and $_.FullName -match ('[\\/]Autodesk[\\/]Revit[\\/]Addins[\\/]' + $y + '[\\/]' + [regex]::Escape($n) + '$') -and $_.FullName -notmatch '[\\/](PFiles64|ProgramFiles64Folder|Program Files)[\\/]' })
        if ($found.Count -ne 1) { throw "Full MSI wrong host manifest location: $y/$n" }
      }
    }
    if (@($actual | Where-Object { $_.Name -eq 'AP.BimTools.dll' }).Count -ne 5) { throw 'Full MSI must retain all 5 AP BIM Tools host modules.' }
    if (@($actual | Where-Object { $_.Name -eq 'zzz.AP.BimTools.CadExport.addin' }).Count -ne 5) { throw 'Full MSI must contain all 5 CAD manifests.' }
    if (@($actual | Where-Object { $_.Name -match '^(RevitAPI(UI)?|acmgd|accoremgd|acdbmgd|AcSmComponents)\.dll$' }).Count) { throw 'Unexpected vendor reference packaged.' }
    $hash = (Get-FileHash -LiteralPath $fullMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  AP-BIM-Tools-$Version-Full-RC.msi" | Set-Content -LiteralPath (Join-Path $outDir "Full-$tag-SHA256.txt") -Encoding ASCII
    Write-Host "PASS Full MSI: $fullMsi | SHA256=$hash"
  }
} finally {
  Pop-Location
}
