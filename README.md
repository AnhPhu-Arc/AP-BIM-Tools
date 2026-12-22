# AP-BIM-Tools

AP BIM Tools for Autodesk Revit (branch `feature/cad-export-v2715-editable-ab` — clean C# layout).

## Structure

- `source/AP.BimTools*` — AP-BIM Tools Revit suite (Revit 2023–2027)
- `source/CadSheetExport/` — CAD Sheet Export module (multi-host Revit 2023–2027 & AutoCAD 2021–2027)
  - `Revit/` — Revit addin UI, settings persistence (`LastExportSettings.cs`), responsive layout (`ExportUiLayout.cs`)
  - `Cad/` — AutoCAD desktop worker (`CadSheetExport.AutoCAD.dll`)
  - `Core/` — AutoCAD Core Console headless worker (`CadSheetExport.HeadlessEngine.dll`)
  - `CoreLoader/` — Lazy Core Console loader (`CadSheetExport.HeadlessLoader.dll`)
  - `Shared/` — Shared code (`Job.cs`, `EditableModel.cs`, `EditableLayouts.cs`)
- `tests/CadSettings.Tests/` — Unit tests for `last-export.xml` and per-project `last-sheet-selections.xml`
- `tests/CadUi.Tests/` — WinForms responsive layout tests
- `install/` — WixSharp Full MSI installer project (multi-host Revit 2023–2027 + CAD workers)
- `build/` — Direct build & MSI packaging scripts (`Build-CadExportMsi.ps1`, `Test-MsiEditionSwitch.ps1`)
- `docs/` — Release & engineering notes

## Build MSI Directly (Windows)

Requires .NET 10 SDK (and Windows SDK `TlbImp.exe` x64 for generating transient ObjectARX COM interop).

```powershell
# Build & verify both Standalone and Full MSIs + run unit tests
.\build\Build-CadExportMsi.ps1 -Version 2.7.21 -Edition All

# Standalone CAD Export MSI only
.\build\Build-CadExportMsi.ps1 -Version 2.7.21 -Edition Standalone
```

Outputs are written to `output/`:
- `output/AP-CAD-Export-<Version>-Standalone-RC.msi`
- `output/AP-BIM-Tools-<Version>-Full-RC.msi`
- `output/compatibility/compile-matrix.csv`

## Run Unit Tests

```powershell
dotnet run --project .\tests\CadSettings.Tests\Tests.csproj -c Release
dotnet run --project .\tests\CadUi.Tests\Tests.csproj -c Release
```
