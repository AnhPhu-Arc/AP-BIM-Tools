# AP CAD PDF EXPORT — research handover (2026-12-09)
Status: PAUSED at user's instruction; no PDF module build, no production changes.
Standalone AutoCAD 2021–2027, C# managed API, AP-GEN ribbon, APPDF command, independent MSI, later Full integration. No Revit/BIMSpeed/paid API dependency.
## Requirements
- Model: select multiple title blocks directly, by sample block/dynamic block effective name, by layer/closed rectangle, or manual two-point window. Detect nested transforms, rectangle from polyline/lines; do not use global Model extents as frame.
- Layout: select many layouts across drawings; keep source page setup or override per sheet/group.
- Sheet Set: read DST, subsets and ordered DWG/layout references, flag missing paths; select subset/sheets. Read-only.
- Select installed PDF PC3, canonical media, orientation, CTB/STB, lineweights, transparency, center/offset, exact/custom scale or explicit Fit. A0–A4 and device-specific paper; mixed paper sizes.
- Model plot windows transform WCS to DCS; handle rotated frames, drawing units, printable margins; do not guess scale when ambiguous.
- Sort by row/column coordinates, title attributes, selection order, manual reorder; single PDF, separate PDFs, or both.
- Native PlotSettingsValidator/PlotInfoValidator/PlotEngine, PublishDsd/DsdEntry; AcSmSheetSetMgr COM for DST. Evaluate local PDF merging license/dependency.
- Save successful export settings and folder in %LOCALAPPDATA%\AP-BIM Tools\CAD PDF Export\settings.xml, independent from CAD Export 2.7.1. No persisted overwrite approval or selected sheet IDs. Missing media/device/path fallback or block safely.
- Stage output, verify pages and names, confirm overwrite, stop safely, preserve source DWG, error log in output only when failure.
## Acceptance
100+ frames, blocks/dynamic blocks, lines/polylines, rotated frames, mixed sizes/scales, multiple viewports, Xrefs/images/Excel, DST with multiple DWGs, ordered combined PDF, no blank/cropped pages, persistent settings, cancel/locked files and source unchanged.
## Needed fixtures
Model C DWG, Model B DWG, DST with related DWGs and Links, optional CTB. User supplied a Model C combined DWG for overlap debugging on 2026-12-09; no permission to publish that DWG to GitHub, so no file committed.
## Next stage when resumed
Build functional Model-to-PDF first, then Layout/DST and scaling/merge; runtime tests in actual AutoCAD. Current priority: correct overlap in Model C, preserve CAD Export 2.7.1 behavior and AP Beam standalone.
