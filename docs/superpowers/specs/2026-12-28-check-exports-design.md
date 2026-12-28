# Check exports: the NWC and IFC match the model

Approved by Ghazaly on 2026-12-28 ("yes" to the design posted in the project chat).

## Why
A submission holds each model with its NWC and IFC exports. The HSR checklist asks to "verify that geometry is
preserved and consistent between the native models and the exported NWC & IFC files". Ghazaly's words: both exports
match the 3D model, "there is no extra, there is no less". Today that is done by eye.

## What it does
- Input is a folder ("Check a folder", test version 10.0). Each model DWG is paired with the `.nwc` and `.ifc` of the
  same file name, found anywhere under the folder. No other files are asked for.
- Only physical objects are compared: pipes, structures, pressure parts, 3D solids, bodies, corridors, 3D blocks.
  Alignments, profiles, labels and views are not expected in an export.
- Objects are matched by id. Civil 3D writes the object's handle into both exports: the IFC GlobalId holds it in its
  last 64 bits, the NWC holds it as the entity handle. When an IFC does not carry handles, objects are matched by
  position and size instead, and the report says so.
- Findings per model, in their own part "Exports":
  - missing: a physical object of the model is not in the export (with the reason when its layer is off or frozen);
  - extra: an export object is not in the model;
  - should not be there: a 2D object, a surface, or a non-model object (assembly, label) in an export;
  - moved or changed size: the IFC box differs from the model box by more than the tolerance (5 cm);
  - the export is older than the model; the IFC version is not the one the project asks for; an export file is missing.
- A surface in a submitted network model is a finding too (Ghazaly, 2026-12-28): surfaces are data shortcuts used in
  production and are removed for submission.
- Each model gets a plan picture with the findings marked, and the findings go into its Excel.

## Not in this version
- Position and size in the NWC: the NWC is read directly for its ids (the format is not documented, so the reader
  refuses a file it does not understand). Comparing NWC geometry needs Navisworks Manage or Simulate.
- Revit models. IFC 4.3 files and exports without handles are handled by the position match but were not seen yet.
- Levels are compared only where the model gives them (pipes, structures, solids).

## Approaches considered
1. Match by id, read the files directly (chosen): exact, no AI, nothing to install, tested here on two real sets.
2. Read the NWC through a Navisworks add-in: gives NWC geometry too, but needs Manage or Simulate, a second install
   and a second program to start; cannot be tested here. Kept for later.
3. Match by position only: works without ids but cannot tell a moved object from a missing plus an extra one. Kept
   as the fallback when ids are absent.

## Parts
- `BimChecker.Core/Exports`: `IfcExportReader`, `NwcExportReader`, `ModelObject` list, `ExportMatch` (the comparison),
  `ExportPicture`. No Autodesk API, all unit tested.
- Civil 3D add-in: one more read step lists the model space objects (handle, class, layer, hidden, box).
- `FolderReview`: pairs the files, runs the comparison, adds the part "Exports" to the tick list and the Excel.
