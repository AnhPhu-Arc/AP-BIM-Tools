AP-STR 1.17.0 LIVE UPDATE FOUNDATION
Stage using OPEN_UPDATE_CENTER.cmd (or AP_Update.ps1 -Action Stage). No open host or legacy DLL/manifest is modified during staging.
Close only the selected host when convenient, choose Activate, version 1.17.0, then launch that host. Do not launch a host during activation/rollback/recovery.
Rollback restores previous manifest bytes; Recover restores an interrupted switch. No hot reload or bootstrap DLL yet. SHA256 verifies integrity, not publisher identity. Obtain package from trusted repository.
Existing MSI remains installed; do not repair, upgrade or uninstall it while using the parallel update channel. To return to MSI, restore original legacy manifests for both hosts first, close both, then install conventional MSI. Actual Autodesk runtime tests not included in CI.
