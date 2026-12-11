param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.15 source mismatch: $a"};return $s.Replace($a,$b)}
$root=Split-Path $PSScriptRoot -Parent
Copy-Item -LiteralPath (Join-Path $root 'cad-editable\EditableLayouts.cs') -Destination (Join-Path $CadExportRoot 'Cad\EditableLayouts.cs') -Force
$core=Join-Path $CadExportRoot 'Core\Core.csproj'
$cs=[IO.File]::ReadAllText($core,$utf8)
$cs=One $cs '</Project>' ('<ItemGroup><Compile Include="..\Cad\EditableLayouts.cs" Link="EditableLayouts.cs" /></ItemGroup>'+[Environment]::NewLine+'</Project>')
[IO.File]::WriteAllText($core,$cs,$utf8)
$p=Join-Path $CadExportRoot 'Cad\Processor.cs'
$s=[IO.File]::ReadAllText($p,$utf8)
$s=One $s 's.FinalDwg=Normalize(final,s.Layout,v,Say,!j.Model);' 'if(!j.Model&&j.Combine)s.FinalDwg=PrepareFastNativeABSheet(final,s.Layout,v,Say);else{s.FinalDwg=Normalize(final,s.Layout,v,Say,!j.Model);if(!j.Model)PrepareEditableLayoutFile(s.FinalDwg,s.Layout,v,Say);}'
# Build native per-sheet layer groups before the first (and only) viewport pass.
$pos=$s.IndexOf('string sheetLayout=sheets[i].Layout;')
if($pos -lt 0){throw 'Mode B viewport activation anchor missing'}
$loop=$s.LastIndexOf('for(int i=0;i<parts.Count;i++){',$pos)
if($loop -lt 0){throw 'Mode B viewport loop anchor missing'}
$s=$s.Insert($loop,('say("AB B MERGE EXPAND BEGIN");var nativeGroups=ExpandNativeLayoutMerge(target,parts,say,expectedNativeDims,expectedNativeTexts);var nativeLayers=new HashSet<ObjectId>(nativeGroups.SelectMany(g=>g.Layers.Values));say("AB B SINGLE VIEWPORT PASS BEGIN | sheets="+parts.Count+" | layers="+nativeLayers.Count);'+[Environment]::NewLine+'   '))
$s=One $s 'if(allFrozen.Count>0)vp.FreezeLayersInViewport(allFrozen.GetEnumerator());' 'allFrozen=NativeABCombinedFreeze(tr,vp,nativeGroups[i],nativeLayers,allFrozen.Cast<ObjectId>());if(allFrozen.Count>0)vp.FreezeLayersInViewport(allFrozen.GetEnumerator());'
$s=One $s 'if(modelIds.Count>0)src.WblockCloneObjects(modelIds,modelBlock,map,DuplicateRecordCloning.MangleName,paperIds.Count>0);if(paperIds.Count>0)src.WblockCloneObjects(paperIds,pid,map,DuplicateRecordCloning.MangleName,false);' 'if(modelIds.Count>0)src.WblockCloneObjects(modelIds,modelBlock,map,DuplicateRecordCloning.MangleName,paperIds.Count>0);if(paperIds.Count>0)src.WblockCloneObjects(paperIds,pid,map,DuplicateRecordCloning.MangleName,false);VerifyNativeABSourceClone(src,target,st,dt,modelIds,map,say);'
$s=One $s 'var expectedViewports=new List<ViewportSnapshot>();' 'var expectedViewports=new List<ViewportSnapshot>();var expectedNativeDims=new Dictionary<string,NativeABPlacement>(StringComparer.OrdinalIgnoreCase);var expectedNativeTexts=new Dictionary<string,NativeABTextMark>(StringComparer.OrdinalIgnoreCase);'
$s=One $s 'VerifyModelIsolation(verify);VerifyViewportSnapshots(verify,expectedViewports,say);' 'VerifyModelIsolation(verify);VerifyNativeABMergedDimPositions(verify,expectedNativeDims,say,expectedNativeTexts);VerifyViewportSnapshots(verify,expectedViewports,say);'
$s=One $s 'expectedViewports.AddRange(parts.SelectMany(x=>x.ViewportStates));InDb(target,()=>LayoutManager.Current.CurrentLayout="Model");' 'say("AB B SINGLE VIEWPORT PASS COMPLETE");expectedViewports.AddRange(parts.SelectMany(x=>x.ViewportStates));InDb(target,()=>LayoutManager.Current.CurrentLayout="Model");'
$s=One $s '    var job=Job.Read(plan);' @'
    if(string.Equals(Environment.GetEnvironmentVariable("CSE_AB_PREPARE_PLAN"),plan,StringComparison.OrdinalIgnoreCase)){
     File.WriteAllText(state,"PROCESSING");
     if(string.Equals(Environment.GetEnvironmentVariable("CSE_AB_SESSION_PLAN"),plan,StringComparison.OrdinalIgnoreCase))RunNativeABSession(plan,say);
     else RunNativeABSheetPlan(plan,say);
     File.WriteAllText(state,"SUCCESS | AB SHEET PREPARED");
     return;
    }
    var job=Job.Read(plan);
'@
$s=One $s 'string merged=Path.Combine(stage,"M.dwg");' 'if(!j.Model)CloseNativeABSession();string merged=Path.Combine(stage,"M.dwg");'
$s=One $s 'finally{if(publishGate!=null)publishGate.Dispose();}' 'finally{try{if(publishGate!=null)publishGate.Dispose();}finally{CloseNativeABSession();}}'
[IO.File]::WriteAllText($p,$s,$utf8)
$m=Join-Path $CadExportRoot 'Cad\ModelMerge.cs'
$s=[IO.File]::ReadAllText($m,$utf8)
$a=$s.IndexOf('  static void VerifyModelIsolation(Database db){')
$b=$s.IndexOf('  static bool IsTop2D(', $a)
if($a -lt 0 -or $b -le $a){throw 'Layout isolation source anchor missing'}
$s=$s.Substring(0,$a)+'  static void VerifyModelIsolation(Database db){VerifyNativeLayoutIsolation(db);}'+[Environment]::NewLine+$s.Substring($b)
$s=One $s 'Normalize(aDwg,layoutTests[0].Layout,DwgVersion.AC1032);' 'Normalize(aDwg,layoutTests[0].Layout,DwgVersion.AC1032);PrepareEditableLayoutFile(aDwg,layoutTests[0].Layout,DwgVersion.AC1032,report);NativeABDimProbe(report);'
$s=One $s 'if(mode=="B"||mode=="ALL"){CheckPersistedViewportFlagsParser();' 'if(mode=="B"||mode=="ALL"){if(mode=="B"){NativeABDimProbe(report);NativeABPlacementProbe(report);string isolated=Path.Combine(folder,"Bisolation.dwg");File.Copy(layoutTests[0].FinalDwg,isolated);PrepareIsolatedNativeABSheet(isolated,layoutTests[0].Layout,DwgVersion.AC1032,report,true);report("PASS: B isolated sheet worker recovered from controlled child exit");string fast1=Path.Combine(folder,"Bfast1.dwg"),fast2=Path.Combine(folder,"Bfast2.dwg"),fast3=Path.Combine(folder,"Bfast3.dwg");File.Copy(layoutTests[0].FinalDwg,fast1);File.Copy(layoutTests[0].FinalDwg,fast2);File.Copy(layoutTests[0].FinalDwg,fast3);try{PrepareFastNativeABSheet(fast1,layoutTests[0].Layout,DwgVersion.AC1032,report);PrepareFastNativeABSheet(fast2,layoutTests[0].Layout,DwgVersion.AC1032,report);PrepareFastNativeABSheet(fast3,layoutTests[0].Layout,DwgVersion.AC1032,report,true);report("PASS: B reusable worker sequence and isolated recovery");}finally{CloseNativeABSession();}}CheckPersistedViewportFlagsParser();'
# The real B preflight uses the unchanged Merge/Layout lifecycle and now
# verifies direct entity isolation after reopen instead of wrapper extents.
[IO.File]::WriteAllText($m,$s,$utf8)
# Successful A/B exports may retain original blocks or skip optional conversion
# for specific sheets. Surface that fact before the normal work-folder cleanup.
$c=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($c,$utf8)
$s=One $s 'const string marker="EDITABLE NATIVE RETAINED | ";' @'
const string safeMarker="AB SAFE SOURCE | ";
    var safe=File.ReadLines(path).Where(x=>x.Contains(safeMarker)).Select(x=>x.Substring(x.IndexOf(safeMarker,StringComparison.Ordinal)+safeMarker.Length)).Distinct().ToList();
    if(safe.Count>0){
     string sampleSafe=string.Join(Environment.NewLine,safe.Take(12));
     if(safe.Count>12)sampleSafe+=Environment.NewLine+"... và "+(safe.Count-12)+" Sheet khác.";
     WF.MessageBox.Show(this,"Xuất CAD hoàn tất. "+safe.Count+" Sheet sử dụng chế độ bảo toàn DWG: một số Block được giữ nguyên hoặc bỏ qua chuyển đổi chỉnh sửa trực tiếp. Không xóa hình học để vượt lỗi. Kiểm tra các Sheet sau trước khi phát hành."+Environment.NewLine+Environment.NewLine+sampleSafe,"AP CAD Export – bảo toàn bản vẽ",WF.MessageBoxButtons.OK,WF.MessageBoxIcon.Information);
    }
    const string marker="EDITABLE NATIVE RETAINED | ";
'@
[IO.File]::WriteAllText($c,$s,$utf8)
Write-Host 'V2.7.15 A/B: native editable model, preserve layout/viewport scale, preserve native DIM style and text gap; reuse bounded B sheet worker with isolated recovery and verify per-sheet layer isolation.'
