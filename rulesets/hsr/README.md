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
- **Civil 3D object names** use "_" as in the C3D Object Naming Convention R2. Profiles and profile views named with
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
