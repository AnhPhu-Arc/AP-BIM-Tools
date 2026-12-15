from pathlib import Path
import sys
root=Path(sys.argv[1])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.16.3" in s;p.write_text(s.replace("1.16.3","1.17.0"),encoding="utf-8")
print("V1.17.0: versioned update packaging; functional engines unchanged.")
