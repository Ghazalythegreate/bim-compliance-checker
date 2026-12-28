# Check exports Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** "Check a folder" also compares each model with its NWC and IFC export and lists what is missing, extra, misplaced or should not be there.

**Architecture:** Readers and the comparison live in `BimChecker.Core/Exports` with no Autodesk API. The Civil 3D add-in adds a list of model space objects to the `ModelSnapshot`. `FolderReview` pairs the files and adds a part "Exports" to each model's entry.

**Tech Stack:** C# (Core: net8.0, net48, netstandard2.0), xunit, System.IO.Compression for the NWC streams.

**Spec:** `docs/superpowers/specs/2026-12-28-check-exports-design.md`

## Global Constraints
- Core stays free of Autodesk references and builds for net48 and netstandard2.0 (no `Convert.FromHexString`, no ranges on strings).
- Findings are plain English, name the object (name, kind, layer, id) and say why; never "R2"-style short names.
- The tool never writes to the checked folder. A file that cannot be read gives a note, never a guess.
- Position tolerance 0.05 m, from `$profile.exports.toleranceM` when set. Required IFC version from `$profile.exports.ifcSchema` when set.
- Version number 10.1, set only in `ToolVersion.cs`.
- Client files stay out of the repository: real-file tests read from `BIMCHECK_SAMPLES` and are skipped when it is not set.

## Review Focus
- An IFC whose GlobalIds do not hold handles (IFC 4.3 exporter, Revit): matched by position, said in a note, no flood of missing plus extra.
- An NWC the reader does not understand (no handle records, other exporter): "could not be read", no findings.
- Model objects on off or frozen layers: missing from an export is reported with that reason.
- IFC in millimetres, or with a placement rotation: boxes still land on the model.
- Model with no export files beside it: one line per missing export, not a failure of the file.

---

### Task 1: IFC reader
**Files:** Create `src/BimChecker.Core/Exports/IfcExportReader.cs`, `src/BimChecker.Core/Exports/ExportObject.cs`; Test `tests/BimChecker.Tests/ExportsTests.cs`
**Produces:** `ExportFile { string Path; string Kind ("IFC"/"NWC"); string? Schema; DateTime? MadeAt; bool HasHandles; List<ExportObject> Objects; List<string> Notes; string? Error }`, `ExportObject { string? Handle; string? Name; string? Type; string? Layer; double[]? Min; double[]? Max; bool Flat; bool SurfaceOnly }` (metres), `IfcExportReader.Read(string path)`.
- [ ] Tests on a small IFC text written in the test: handle from GlobalId, world box through a rotated placement, millimetre unit, flat object, schema and date; GlobalIds without a common prefix give `HasHandles == false`.
- [ ] Implement, run, commit.

### Task 2: NWC reader
**Files:** Create `src/BimChecker.Core/Exports/NwcExportReader.cs`; Test same file.
**Produces:** `NwcExportReader.Read(string path)` returning `ExportFile` with handles only (no boxes).
- [ ] Tests: a synthetic file of zlib streams with the handle record (`FF FF FF FF 01 00 00 00 73 00 00 00 00 00 00 01`, optional 4 zero bytes, 8-byte handle) is read; a file without streams or records gives `Error`.
- [ ] Implement, run, commit.

### Task 3: Comparison
**Files:** Create `src/BimChecker.Core/Exports/ModelObject.cs`, `src/BimChecker.Core/Exports/ExportMatch.cs`; Modify `src/BimChecker.Core/Engine/ModelSnapshot.cs` (add `List<ModelObject>? Objects`); Test same file.
**Produces:** `ModelObject { string Handle; string Class (DXF name); string? Name; string? Layer; bool Hidden; string? HiddenWhy; double[]? Min; double[]? Max }`, `ModelObjects.KindOf(ModelObject) -> Physical | Surface | NotModel | Flat`, `ExportMatch.Compare(ModelSnapshot model, DateTime? modelSaved, ExportFile? ifc, ExportFile? nwc, ExportOptions options) -> ExportReport { List<ExportFinding> Findings; List<string> Notes; counts }`, `ExportFinding { string Export; string Kind (missing/extra/not-model/flat/surface/moved/older/version/no-file/model-surface); string Text; string? Handle; double[]? At }`.
- [ ] Tests for each finding kind, the hidden-layer reason, the handle that is a layer (ignored), and the position fallback.
- [ ] Implement, run, commit.

### Task 4: Real files
**Files:** Test `tests/BimChecker.Tests/ExportsRealTests.cs`; fixtures made by `tools/export-samples/model_objects.py` from a DWG read with LibreDWG.
- [ ] KSIA 998051: 619 of 619 in both exports, no findings other than dates and version.
- [ ] HSR 55001: 2 extra in both, 3 + 5 more in the IFC, 1 moved, IFC2X3, exports older, 6 surfaces in the model.
- [ ] Planted mistakes on copies: remove an object from the IFC and the NWC, shift one, add one.

### Task 5: Folder check, Excel, picture
**Files:** Modify `src/BimChecker.Core/Review/FolderReview.cs`, `ModelCheckSet.cs`, `AccSummary.cs` as needed; Create `src/BimChecker.Core/Exports/ExportPicture.cs`; Modify `src/BimChecker.AddinUi/FolderReviewWindows.cs` (tick "Exports"); Test `FolderReviewTests.cs`.
- [ ] Pairing by file name under the folder; part "Exports" with lines per kind; notes; sheet "Exports" in the model's Excel; PNG or SVG plan picture saved beside it.
- [ ] Tests, run, commit.

### Task 6: Civil 3D read step
**Files:** Create `src/BimChecker.Civil3D/Civil3DExportObjects.cs`; Modify `Civil3DModelHost.cs` (one more `Step`).
- [ ] Every model space entity: handle, `GetRXClass().DxfName`, name, layer, hidden (entity invisible, layer off or frozen), box (pipes and structures from the Civil API, others from `GeometricExtents`), saved time from `Database.Tduupdate`.
- [ ] Builds for 2024, 2025 and 2026.

### Task 7: Version 10.1 package
- [ ] `ToolVersion.Number = "10.1"`, README lines, full test run, `tools/build-addins.sh`, zip to project files.
