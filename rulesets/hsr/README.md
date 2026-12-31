# HSR pack (Etihad Rail HSR, contract P2426)

What the BIM agent checks on HSR models, taught from Ghazaly's own validation work.

| File | What |
|---|---|
| `hsr-splash`, `hsr-titleblocks`, `hsr-model`, `hsr-graphical`, `hsr-nongraphical` `.rules.json` | HSR P2426 BIM QA/QC (Appendix D) rules and the splash screen / title block rules, one file per check (until test version 8: one `hsr-qa.rules.json`; in 9: hsr-general instead of graphical / non-graphical) |
| `hsr.project-profile.json` | BEP values (PL-00004 rev AB), `register` (MIDP export) and `splashScreen` settings |

## Splash screen (approved 2026-12-16)

Civil 3D: layout `SPLASH SCREEN` (template `JCB-HSR-TMP-C3D-Template - HomeScreen.dwg`).
Revit: title block family `JCB-HSR-TMP-RVT-Splash Screen` on the starting view sheet.
Values come from the MIDP Manager export (Documents sheet), matched by file name = Number.

1. Layout exists and is the open tab (C3D) / starting view (Revit).
2. Model listed in the MIDP.
3. Model number = MIDP Number + `-1/-2/-3` for DCP1/2/3 (only on the splash screen, never in the file name or MIDP).
4. Title = Description, stage = Current Design Stage Name, discipline = Discipline Name, package = WBS 3 - Package.
5. Revision box and latest revision table row = Document to be Issued Revision; the rest of that row filled in (Option A).
6. Version box = the version the model runs in, and allowed by the BEP (C3D 2024; Revit 2024, 2026 from DCP2).
7. Author, checked by, approved by, date filled in.

Case and extra spaces are ignored. The field names in `splashScreen.fields` are first guesses: the first run on a
real model lists the names it found when one is missing.

General patterns (register checks, revision table) live in the shared engine (`field_match`) for other projects.

## Review of test version 6 (agreed with Ghazaly 2026-12-18)

- **Model checks only.** Checks on the submission package (formats submitted, federated NWD, clash report, CRS,
  NWC/IFC exports: 1.1.1-1.1.6, 1.5.3, 1.5.5, 1.6.3, 1.6.4) moved to `hsr-submission.rules.json`, for a separate
  submission checker to be built. 1.5.2 was removed: splash checks 04-06 cover it.
- **Every check fits its platform.** Revit checks show "Not applicable" on Civil 3D models, and Civil 3D has its own
  version: 1.3.2-C3D (duplicated linework), 1.6.2-C3D (Uniclass in property sets), 1.3.3-C3D and 1.7.2-C3D (purgeable
  blocks, layers, linetypes, text and dimension styles).
- **Layers (1.7.5)** are checked against the HSR Layer Naming Tool Guide v2 list. Each flagged layer says what to do:
  purge it (nothing uses it), move its objects to a named approved layer (chosen by what is on the layer and the
  Layer Database description, same discipline and major group), or move/log it when no layer clearly fits.
- **Civil 3D object names** use "_" as in JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2. Profiles and profile views named with
  their alignment (Civil 3D default) are listed for the team to accept or reject.
- **Explanation box:** clicking a finding shows why it is flagged, what is expected and why the fix was chosen.
- Open, with defaults: logos are checked by eye; SPLASH-13 (C3D version) waits until Ghazaly says where the version is
  written; 1.7.10 file size waits for the DAIR limit.

## Review of test version 7 (agreed with Ghazaly 2026-12-18)

- **Other-platform checks are hidden.** Revit-only checks are left out of a Civil 3D run (and Civil 3D-only checks out
  of a Revit run): not in the list, the counts or the score. One line says how many were skipped.
- **Uniclass (1.6.2-C3D)** is checked on alignments, surfaces, corridors, pipe and pressure networks and their pipes and
  structures. Profiles and profile views are not checked: the team puts the codes on the alignment itself.
- **Uniclass suggestions** come from the LOIN Matrix (P2426-AUH-GAM-PL-00003 Appendix A), table `uniclass.civil3d` in
  the profile, matched on object kind and the type and function codes of the object's name (or its network's name).
  The explanation quotes the LOIN Matrix rows. When no row fits, the values the team already used on other objects of
  the same kind and function are suggested, if they all agree. Otherwise nothing is suggested.

## Test version 9: four tools (agreed with Ghazaly 2026-12-21)

The old `hsr-qa.rules.json` is split into one rule file per tool. Each runs on its own (own button / command,
own report) on the same engine, and writes the same findings JSON (`--json` on the command line, "Findings for the
BIM Agent" in the add-in), so each can become an MCP tool later. Client content stays in the rule files and profile.

| Tool | File | Command (Civil 3D) | What |
|---|---|---|---|
| General checks | `hsr-general.rules.json` | BIMCHECKGENERAL | coordinates, units, purge, file, views, exports... (+ built-in geometry) |
| Splash screen | `hsr-splash.rules.json` | BIMCHECKSPLASH | the splash screen against the MIDP and BEP |
| Model check | `hsr-model.rules.json` | BIMCHECKMODEL | layer naming, object naming, Uniclass |
| Title blocks | `hsr-titleblocks.rules.json` | BIMCHECKTITLE | every drawing sheet's title block against its MIDP row |

Changes agreed from the version 7 findings:
- Uniclass (1.6.2-C3D): pipes, structures and pressure parts, never the pipe / pressure networks (containers, no
  property sets). Encasements take the Ss of the service inside + the duct's Pr (street lighting: Ss_70_80_25_70 +
  Pr_65_70_11_25 Duct banks, LOIN rows 152/157). Filled codes that are in the project LOIN Matrix are accepted; other
  codes are listed for review. Roads: Ss_30_14_05 + Pr_35_31_05 (LOIN rows 142-151).
- Layers: fail only for a wrong discipline, a wrong status letter or a broken structure. A layer that follows the
  structure but is not in the guide is listed to log (add the new major / minor code to DATA and the layer to the New
  Layers Log). A layer is never suggested with another type number or status.
- Splash screen: messages say "splash screen" (not "title block"). New SPLASH-16 (model title follows the drawing title
  convention SECTION <WBS 1>-<WBS 2 name>_<WBS 1>- <title>) and SPLASH-17 (the model's folder names its package; a miss
  is for review). Plain texts on the splash layout (C3D VERSION 2024, PKG. ...) are read as fields.
- Title blocks (new tool, HSR-TB-01 to 13): attribute tags from JCB-HSR-TMP-DWG-A1 Title Block Attributes.dwg
  (DRAWINGNUMBER, SH_TITLE1-3, SHEETNUMBER, DRAWINGSCALE, CUSTOM1, PURPOSEOFISSUE, SH_SUITABILITY(2), NR1,
  PACKAGENUMBER, DRAWN / CHECKED / APPROVED + dates, revision table REVn...). Each sheet is looked up in the MIDP by its
  drawing number (stage ending ignored; else by file name). Title = MIDP description with "_" and line breaks ignored,
  each line at most 40 characters.

## Test version 9.1: tabs (agreed with Ghazaly 2026-12-21)

Civil 3D opens one window (BIMCHECK) with a tab per check and a Summary tab; Revit keeps one button per check.
`hsr-general.rules.json` is gone: its rules moved by what they check.

| Tab | File | Rules |
|---|---|---|
| Splash screen (models) | `hsr-splash.rules.json` | HSR-SPLASH-01..17 |
| Title blocks (drawings) | `hsr-titleblocks.rules.json` | HSR-TB-01..13 |
| Model (set-up and naming) | `hsr-model.rules.json` | 1.3.3-1.3.5, 1.4.x, 1.5.1-1.5.9, 1.7.1-1.7.10, 1.8.6, 1.8.9, 1.8.10 |
| Graphical elements | `hsr-graphical.rules.json` | 1.3.2, 1.6.1, 1.8.1-1.8.5 + built-in geometry checks |
| Non-graphical elements | `hsr-nongraphical.rules.json` | 1.3.1, 1.5.10, 1.6.2, 1.6.2-C3D, 1.8.7, 1.8.8 |

File size (1.7.10): 500 MB for a discipline model, from the checklist item itself (the BEP and AIDP give no figure).

## Drawing check, DWG and PDF (test version 9.3)

Civil 3D tab "Drawings (DWG + PDF)" (in 9.3 the command BIMCHECKDRAWINGS; from 10.5 BIMCHECK is the only command), or `bimcheck drawings <folder>` for PDFs only.
It uses `hsr-titleblocks` on every sheet of a folder of DWGs and PDFs, and the layer rule 1.7.5 of `hsr-model` on the DWGs.
No Uniclass and no 3D checks. Agreed with Ghazaly 2026-12-22:

- Each drawing is compared with the MIDP row of its own file name (several sheets in one DWG: of each sheet's number).
- PDF title blocks are read by box position: `titleBlock.pdf` in the profile, lined up by the printed labels.
- Extra checks, each can be switched off: DWG / PDF pair with the same values, file name = MIDP number, scale against the
  main viewport, missing xrefs, drawings missing from the MIDP or from the folder (same package and type).
- Scale, xrefs and a stage with the right control point in other words are "to check", not wrong.
- Left out on purpose: PDF older than the DWG, status / dates against the revision row, duplicate or missing sheet
  numbers, model objects in a drawing DWG.
- Test version 9.4: hidden title block fields are not read (the JCB template has a hidden revision row 5 with "XX"), XX / XXX /
  DD/MM/YYYY count as not filled in, no plain text instead of an attribute, and only layers of elements on the drawing.
- One comment per drawing to copy into ACC, written by code (no AI) and edited by the reviewer.

## Test version 9.9: names that fit the model, clearer Uniclass (agreed with Ghazaly 2026-12-26)

- **Discipline first** (`naming.civil3d.modelDiscipline`): a valid discipline in the name, the alignment of a profile, the MIDP
  "Discipline Name" (or the discipline code in the file name), the networks of the model. Then the function, only from the codes
  of that discipline. The old default "TRN R" is gone.
- **No guess**: with no clue there is no suggested name; "Team to confirm" lists the complete names or the codes to pick from.
  Clues that do not agree are both shown.
- **Uniclass**: a filled value shows only the wrong field, now and should be. A title with a spelling difference is minor.
- SW for drainage alignments and profiles is approved by Ghazaly; the convention itself has no row for them.

## Test version 9.8: complete names, ACC summary, safer in Civil 3D (agreed with Ghazaly 2026-12-23)

- **Names**: a suggested name is always complete. The type comes from the kind of object, the service from the name or the
  model's own networks, the number from the name or the alignment. All codes are in JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2; what it does
  not say (SW for drainage alignments, IL/OGL/PGL profiles, EL-DIST for kV names) carries "Team to confirm".
- **Stage**: what is not required at the model's design stage is not listed. The stage is the MIDP column
  "Current Design Stage", otherwise the splash screen. IFC, clash code and COBie rules use it (`stages` / `notAtStages`).
- **Uniclass**: only the wrong field is corrected. Codes and values are accepted when they are in the project LOIN.
- **Layers**: a wrong name gets a full new name from the guide; template layers pass (`naming.layerFixes`).
- **ACC summary**: four parts (splash screen, model, graphical, non-graphical), one sentence and one example per kind of
  finding, with an Excel of every finding. Never title blocks: those belong to the drawing check.
- **By eye**: the rows for checklist 1.8.1 to 1.8.5 and 1.6.1 are out of the Graphical tab (design criteria; our proposal).
- **Civil 3D**: no solid cutting; a line in log.txt before each step, and the next start reports an unfinished step.
- The version is set only in `src/BimChecker.Core/ToolVersion.cs`.

## Test version 10.5 (go from Ghazaly 2026-12-29)

- BIMCHECK is the only typed command in Civil 3D; "Check the open model..." and "Collect data..." are buttons in its window.
  The command names in the older sections above are history.
- Title line limit 45 (HSR-TB-03, `titleBlock.titleLineLength`); the plot stamp check is removed.
- MV = EL-DIST for utility alignments, profiles and profile views (accepted). Name suggestions read "Rename to", "Why" with one
  line per wrong part, and one direct question where a part cannot be known.
- Design stage: splash screen against MIDP; when they differ a warning comes first and the higher stage is checked. Several
  MIDP rows for one number: the highest stage is used and said.
- NWC / IFC: values per pipe and structure against the model, the rest "there, but not checked".

## Test version 10.6 (go from Ghazaly 2026-12-29)

- **Drawing against model, layout plans** (`drawingMatch` in `hsr.project-profile.json`; code in `src/BimChecker.Core/DrawingMatch`,
  PDF reading in `src/BimChecker.Pdf/PdfSheetReader.cs`). Inputs: the drawing PDF plotted with layer information, and the model.
  The sheet is paired with the model by the attached file in the PDF's layer names (DD in the model name = DM on the sheet),
  placed from the printed grid crosses (at least 3, misfit at most 0.10 m, scale as printed, else "could not place"), and compared
  both ways (position 0.5 m; a model pipe counts as drawn within 1.6 m of a pipe line, a channel within 1.0 m; levels 0.005 m;
  printed pipe length against the length in plan). Text is compared only when printed, following the leader from the label.
  Output: a marked copy of the PDF (numbered clouds as PDF comments, solid = sure, dashed = team to confirm), the Excel sheet
  "Drawing against model" with the same numbers, and lines to tick for ACC. Each difference keeps its page and point in
  `review.json` (`matches`), for sending marks to ACC later.
- Layer names and legend colours are from sheets P2426-1A1-EBH-DG-55119 and 55120 (storm water). Other disciplines need their
  own entries before their sheets can be compared.
- NWC / IFC: plain sentences with related findings joined; property set fields compared; rectangular pipes by width and height.
- HV and 132 kV = EL-TRAN, MV = EL-DIST, no clue = EL. Splash values exactly as the MIDP ("&" against "and" is a finding).
- Coordinate system "." or empty = finding "No coordinate system is set in this model".

## Test version 10.7 (go from Ghazaly 2026-12-30)
- Sheet "Fixes to apply" + hidden sheet "Fix data" (naming pattern, layer codes, LOIN codes, so the fix tool needs no rule files). Code: `Core/Review/FixSheet.cs`, `Core/Fixes`.
- BIM Fix: a separate add-in (`src/BimFix.Civil3D`, command BIMFIX, `tools/build-fix.sh`). The Excel and the decisions are in `Core/Fixes`; only `Drawing.cs` and `FixWindow.cs` know Civil 3D.
- `loin.ifcByKind`: rows can match the part family and size name (`family`) and can leave a value to the team (`ask`). Values checked against the IFC4X3_ADD2 schema. Our proposal, not a client document.

## Test version 10.8 (go from Ghazaly 2026-12-30, corrections only)
- **Fields in title blocks** (`Core/Drawings/FieldText.cs`, `Civil3DFields.cs`): a DWG read from disk keeps the old text of its fields. Layout name, file name and
  DIESEL sums on them are worked out from the field code; object property fields are evaluated in memory; any other field is `Unsure` and never "To fix" on its own.
  Proven on P2426-1A1-EBH-DG-55119.dwg: DRAWINGNUMBER is `\AcVar ctab \f "%tc1"` on layout 55119-2, with the saved text 55118-2.
- `documentStatus` is `SH_SUITABILITY*`: all boxes, joined. Same file: status in SH_SUITABILITY1, SH_SUITABILITY2 empty.
- Title blocks inside other blocks, and the right one of several (`TitleBlockPick`).
- DWG / PDF difference: "To fix" only when a rule fails on the PDF, or on a DWG value that is sure and not empty.
- `SafeFile`: run files are replaced with retries; a run never stops for `review.json`.

## Test version 10.9 (go from Ghazaly 2026-12-30, speed of the drawings)
- Drawings are read by a separate program (`src/BimChecker.Reader`, one process per file), several at once, started by `Core/Drawings/BackgroundReader.cs`.
  `src/BimChecker.Dwg` reads the DWG with ACadSharp (MIT). Civil 3D (`Civil3DDrawings.Read`) only reads a file the program could not read.
- Why: in the log of 2026-12-30 the bound sheets 42054 and 42150 to 42164 take 166 to 219 s each in Civil 3D, most of it after the title block.
- One process per file, because reading several large DWGs in one process gave no gain. `KeepUnknownEntities` must stay on: without it the layers of Civil 3D objects are lost.
- log.txt has the time of each step for both ways of reading.
- Test on a real sheet: set `BIMCHECK_DRAWINGS` to a folder with P2426-1A1-EBH-DG-55119.dwg and .pdf.

## Corrections (from test version 10.10)

`hsr.corrections.json` lists checks of earlier checker versions that were wrong and have been corrected. The comment history
uses it: a comment copied with such a version that is no longer found is shown as "Withdrawn, our rule changed", never as
"Fixed". Each entry has `before` (the first version with the corrected check), `part` (the part of the review, or empty),
`match` (a pattern for the words of the old comment) and `reason` (plain words, shown to the reviewer). Add an entry whenever
a check is corrected in a way that makes old findings disappear. Another client gets its own `<client>.corrections.json`.

## Test version 11.0: the standalone app
- `src/BimChecker.App` ("BIM Checker.exe"): the folder check windows of `AddinUi`, started from the desktop. No Autodesk reference.
- Models: `Core/Engine/ModelEngine.cs` starts Civil 3D's Core Console (accoreconsole.exe) once per model, with the model as `/i`, read-only.
  A script loads `BimChecker.Civil3D.Engine.dll` and runs `BIMCHECKENGINE`; the job file is named by the environment variable `BIMCHECK_JOB`;
  the answer (model snapshot + reference geometry, as JSON) comes back in a file. The checks run in the app.
- `src/BimChecker.Civil3D.Engine`: the add-in's readers compiled with `ENGINE` defined, without windows and without AcMgd.dll
  (Autodesk: a reference to it can crash the Core Console; a test looks at the built DLL). It is installed beside the add-in, in the bundle folder, which Civil 3D trusts.
- How the console must be started for Civil 3D objects is not fully documented, so `ModelEngine.Ways` holds four ways; `Prove` tries them on an empty drawing and the one that works is saved in settings (`EngineWay`).
- Never run with a real Core Console in our environment. `tests/FakeCoreConsole` stands in for it (also as a Windows program under Wine, with the registry keys `Civil3DFinder` reads).
- A model the engine cannot read is `Failed` without `ClosedProduct`, so BIMCHECK in Civil 3D takes it up when the person goes on with the same folder.
