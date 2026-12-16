# HSR pack (Etihad Rail HSR, contract P2426)

What the BIM agent checks on HSR models, taught from Ghazaly's own validation work.

| File | What |
|---|---|
| `hsr-qa.rules.json` | HSR P2426 BIM QA/QC (Appendix D) rules, plus the splash screen rules `HSR-SPLASH-01..15` |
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
