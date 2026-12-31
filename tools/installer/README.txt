BIM COMPLIANCE CHECKER - TEST VERSION @VERSION@ (app and work PC add-ins)
=========================================================

What it does
  Checks the open Revit model or Civil 3D drawing against a client rule set
  (KSIA, HSR...) and its project profile, plus built-in geometry checks.
  It lists every issue with a suggested fix, selects and zooms to the issue
  in the model, and saves a report (web page with snapshot pictures, or CSV).
  It is read-only: it never changes your model or drawing.
  It contains no AI and makes no internet connections. To use the BIM Agent
  (the AI, on your own computer), export a package (see below).

The app (new in test version 11.0)
  Start "BIM Checker" from the desktop or the Start menu. Civil 3D does not
  have to be open, and its window is never opened.
  1. Pick the folder with the files of the review and the MIDP export, and
     press "Check files". The windows, the checks, the comment history and
     the Excel files are those of "Check a folder" (see below).
  2. Drawings (DWG and PDF) are read by the checker itself, several at once.
  3. Models are read by Civil 3D on this computer, in the background: for
     each model the app starts Civil 3D's Core Console (accoreconsole.exe, a
     part of Civil 3D without a window), which opens the model read-only,
     reads it and ends. So Civil 3D 2024, 2025 or 2026 must be installed; the
     newest one is used. Without it only drawings can be checked.
  4. The first model takes a little longer: the app tries up to four ways of
     starting the Core Console on an empty drawing and keeps the one that
     works. log.txt says which.
  5. A model that cannot be read this way is listed as "could not be
     checked", with the reason. Open Civil 3D, type BIMCHECK and check the
     same folder: answer Yes to go on, and only those files are checked there.
  6. You can work in Civil 3D while the app checks.
  Not in the app yet: "Check the open model", "Collect data", and Revit
  models (Revit has no part like the Core Console; use the Revit add-in).
  The app only reads, has no AI and makes no internet connection. It is not
  signed, so IT protection may block it; the add-ins below still work then.

Install (once)
  1. Close Revit and Civil 3D. The installer stops if one is still open.
  2. Unzip this folder anywhere (for example your Downloads folder).
  3. Double-click Install.cmd. A black window lists what was installed and
     its version. Press any key to close it. No administrator rights are needed.
     If Windows shows "Windows protected your PC", click More info > Run anyway.

Which version am I running?
  The number is in the window title, in the line Civil 3D writes when it
  starts, in every report and Excel, and in the log.

Use in Revit 2024 / 2025 / 2026
  1. Open the model (or a template .rte / .rvt).
  2. If Revit asks about loading "BIM compliance checker", click
     "Always Load".
  3. Go to the "BIM Checker" tab. There is one button per check:
     Splash screen, Title blocks, Model, Graphical elements,
     Non-graphical elements.
  4. The tool's rule set and the matching project profile are picked for
     you (for KSIA pick ksia-qa.rules.json). Click "Run check".
  5. Click a rule to see its findings. Double-click a finding (or select some
     and click "Show in model") to select and zoom to the elements.
  6. "Save report..." writes the web page report, with a picture of each
     geometry problem. "Save model data..." saves what was read (send this
     file if something looks wrong).
  7. "Export package for BIM Agent..." saves one .bimpkg file: the model data,
     pictures of the geometry problems, and the rule set and profile you chose.
     It is only a file on this PC; nothing is sent anywhere. Copy it to the
     computer that runs the BIM Agent (only once your IT and employer agree).

Use in Civil 3D 2024 / 2025 / 2026
  1. Open the drawing. If Civil 3D asks about loading the BIM compliance
     checker, choose "Always Load".
  2. Type BIMCHECK and press Enter. The folder check opens (see "Check a
     folder" below): start there. BIMCHECK is the only command to type; the
     rest are buttons in that window. To check only the open drawing, press
     "Check the open model...". That window has a tab per check:
       Summary                 "ACC summary" (see below), "Run all checks",
                               each check's score
       Splash screen           models: the splash screen against the MIDP
       Model                   set-up and naming: units, coordinates, purge,
                               file size (500 MB), layers, object names
       Graphical elements      geometry: duplicates, pipe and structure
                               connections, modelling wrong to the eye
       Non-graphical elements  Uniclass against the project LOIN, LOI
                               parameters
       Drawings (DWG + PDF)    title blocks and layers of a folder of
                               drawings (see below)
     Each tab has its own rule set, report and findings file.

ACC summary (Civil 3D, from test version 9.8)
  On the Summary tab press "ACC summary". It runs the four checks in one go
  and gives:
    - a short text for ACC, already copied: Splash screen, Model, Graphical,
      Non-graphical, one sentence per kind of finding with its count and one
      example. A part without findings says "no issues found"; a part that
      could not be checked says so.
    - an Excel with every finding for the team: the current value and the
      complete suggested one. Yellow cells are for the team to confirm.
  Pick the full MIDP export first: it also gives the design stage of the
  model (DCP2, DCP3). What is not required at that stage is not listed.
  Title blocks are not in it: they belong to the drawings (Drawings tab).

Check a folder (from test version 10.0)
  For the files of an ACC review: checks them all in one go, then you tick
  what goes into each file's comment and copy it.
  1. Download the files of the review from ACC into one folder. The tool does
     not download from ACC and does not connect to it.
  2. Civil 3D: type BIMCHECK. Revit: BIM Checker tab > "BIM Check".
  3. Pick the folder and the MIDP export. Each file is listed as Model or
     Drawing; correct it where it is wrong, and untick xrefs. "Check files".
  4. Models are opened one after the other, read-only, and closed without
     saving. You can stop; the next run on the same folder and MIDP asks to go
     on. Only new or changed files are checked again. If Civil 3D or Revit
     closes on a file, that file is skipped and named.
  5. In the list, pick a file and tick the findings to send (nothing is ticked
     for you). Double-click a finding to change its words.
  6. "Copy comment", then paste it in the Comments column of the review in
     ACC. "Next file" goes on. "Save all comments..." writes them in one file.
  A tick is for a kind of finding, with its count and one example. "Open
  Excel" shows every finding of the file. "Open all findings (Excel)" shows
  all files in one Excel (from 10.10).
  Revit: .rvt files saved in the same Revit version only; drawings are checked
  in Civil 3D.
  The runs are kept in Documents\BIM Checker\Reviews.

Check exports: the NWC and IFC against the model (from test version 10.1)
  Part of "Check a folder", Civil 3D network models only. Put each model's NWC
  and IFC in the same folder (or a subfolder), with the same file name as the
  model: P2426-1A1-EBH-DD-55001.dwg, .nwc and .ifc. Nothing else is needed.
  In the folder window, the column "NWC / IFC" shows for each model what was
  found, before you start.
  The comparison is 3D against 3D: pipes, structures, pressure parts, solids
  and 3D blocks. For each model the list then has lines under "Exports":
    - "Missing from ...": objects of the model that an export does not hold;
    - "Extra in ...": objects in an export that are not in the model;
    - a pipe or structure whose values in an export are not those of the
      model (from 10.5): start and end point with level, outer and inner
      size, position, rim and sump level, part size name. The line gives the
      value in the model and in the export. Tolerance 5 mm;
    - "Surface in ...": a surface exported from a network model;
    - an IFC that is not the version the project asks for, and, as a hint
      only, an IFC exported before the model was last saved.
  Under the list, for each export: on how many pipes and structures which
  values were checked, and what is "there, but not checked" (pressure parts,
  blocks, solids, and a pipe too short to measure). Not checked is never
  shown as fine.
  An object that is wrong in both exports is said once ("the NWC and the IFC").
  Nothing is said about 2D objects, alignments, profiles, labels, assemblies
  and subassemblies, in the model or in an export: they are not compared.
  Objects are matched by their Civil 3D id (handle), which both exports keep.
  "Open exports plan" shows a plan of the model with every finding marked and
  numbered. Every finding is also in the Excel, sheet "Exports".
  Known limits:
    - Road models (a model with a corridor) are not compared yet. The tool
      says so and gives no findings for their exports.
    - No Navisworks is needed: the NWC is read directly. An NWC over 400 MB
      is not read, and the tool says so.
    - An NWC or IFC that cannot be understood is "not compared", with the
      reason under the list. Nothing is guessed.
    - An IFC without Civil 3D ids is matched by position and size, and says so.
    - A model with no NWC and no IFC in the folder gets no "Exports" lines.
    - Revit models are not compared yet.

What changed in test version 11.0
  The app "BIM Checker": the folder check without opening Civil 3D. See
  "The app" at the top. Nothing else changed: the checks, the findings and
  the add-ins are those of 10.10.
  log.txt has, for every model, a line "Model engine | file | seconds, of
  which reading ...", and a line "Background reader | ..." for every drawing.

What changed in test version 10.10
  1. Comments are followed from one review to the next. When a model or a
     drawing comes back, the tool finds its last review by the document
     number (the revision or stage ending does not matter) and shows what
     became of each comment that was COPIED then:
       Fixed                       the check ran again and no longer finds it
       Still open                  found again, same words
       Changed, still wrong        found again, other values
       Could not check             the check behind it did not run this time
                                   (the reason is given). Never counted as fixed.
       Withdrawn, our rule changed the checker was wrong in that version; the
                                   comment should be taken back
       Not found again, check by eye   a comment of an older version in words
                                   the tool cannot follow
     Findings of today are marked New, Still open, Changed, or "Seen before,
     not sent". Comments that were not copied are not followed.
     It uses the reviews you already made, from version 10.0 on. They are in
     Documents\BIM Checker\Reviews. Install and Uninstall never touch that
     folder. Do not delete it if you want the history.
     In the window: column "Earlier comments" in the file list, column "Since
     the last review" in the findings, and "Tick open and new". The first line
     over the findings gives the date and the version of the earlier review.
  2. "Drawing not found in the MIDP" (and "Model not found in the MIDP") is now
     one clear finding, first in the list, with the number that was searched
     and the MIDP file. What is compared with the MIDP (title, status, stage,
     revision, package) is then "Not checked, drawing is not in the MIDP".
     Same words in the window, the Excel and the comment.
  3. Marked PDF, new look. On the plan: a thin cloud round the item and a
     number disc with a short leader, no text. The words are on list pages
     added after the sheet. Click a disc to go to its line, click the number
     in the list to go back. Items that are close together share one number.
     A mark never touches a letter of the sheet or another mark: the cloud is
     made smaller, then a dot is used, and if no place is free the item is in
     the list only ("No mark on the sheet"). The log says what the check of
     the finished marks found.
  4. Drawing against model: every sheet has a status. "Same as the model",
     "3 differences" or "Not compared" with the reason and what to do. Column
     "Against model" in the file list, sheet "Against model - status" in the
     Excel of the drawings, and one line per sheet in log.txt.
  5. One Excel for all files: "All files - findings.xlsx" in the folder of the
     run. Sheets: Files, Findings, Earlier comments, Not checked, then the
     sheets of every file put together. Button "Open all findings (Excel)".
     The Excel of each file stays as it was (BIM Fix reads that one).
     Button "Open results folder" opens the folder of the run.
  6. Box "Rules of" in the first window: it shows whose rules are used. With
     the rules of two clients installed the tool no longer picks one by
     itself. A client that has no folder check yet (KSIA) is listed, and the
     window says to use "Check the open model" for it.
  Not in this version: drawing against model for irrigation and power sheets.

What changed in test version 10.9 (speed of the drawings)
  1. Drawings (DWG and PDF) are read in the background by a small program of
     the tool, several files at once, and no longer by Civil 3D. Nothing
     changes for you: same "Check a folder" window, same list, same Excel.
     The Drawings tab uses it too.
  2. If the program cannot read a file, or is not allowed to start on your PC,
     Civil 3D reads that DWG as in 10.8. The window and log.txt say so.
  3. How many at once depends on the processor (half of its cores, at most 6)
     and on the free memory: a very large DWG needs up to about 2 GB while it
     is read. The programs run at low priority and close by themselves.
  4. Models are still opened in Civil 3D, one after the other, as before.
  5. log.txt now has the time of each step for every drawing, read in the
     background or by Civil 3D.
  The program is %APPDATA%\BimChecker\App\BimChecker.Reader.exe (from 11.0). It only
  reads, has no AI and no internet connection. It is not signed, so IT
  protection may block it; point 2 then applies.
  It uses ACadSharp to read DWG files (MIT licence, see the end).

What changed in test version 10.8 (corrections only)
  1. Title block values that are fields (DWG).
     A drawing number is often a field: it shows the name of the layout. The
     file keeps the old text until somebody opens it, so a sheet copied from
     another one was reported with the other sheet's number. The tool now
     works the field out again: layout name, file name, sums on them, and
     fields on objects. Any other field keeps its saved text, and is never
     "To fix" on that text alone.
  2. Document status is read from both boxes, SH_SUITABILITY1 and
     SH_SUITABILITY2.
  3. A title block inside another block (a bound drawing) is found. With
     several title blocks on one layout, the one with the sheet's own number
     is taken.
  4. When the DWG and the PDF disagree, "To fix" is only for what is proven
     against the MIDP. Otherwise it is "To check", with the reason.
  5. "Check a folder" no longer stops because review.json is in use by
     another program (OneDrive). It tries again and goes on. An Excel that is
     open or in use is saved beside it as "... (2).xlsx". A file is no longer
     skipped as "the program closed" after an ordinary error.
  log.txt names each field whose saved text was old, and each field that could
  not be updated.

What changed in test version 10.7
  - New sheet "Fixes to apply" in the findings Excel of a Civil 3D model:
    one row per value to change, with the suggested value and a Yes / No
    column. The modeler ticks it and applies it with BIM Fix, a separate
    small add-in. This checker itself still never changes a model.
  - IFC suggestions are read from the part name (for a structure, also its
    own name, e.g. MH-01): a structure is a manhole
    only when its name says so. A plain box is read as a tank, an elbow as
    a bend. When the name does not say it, the team picks.

What changed in test version 10.6
  1. NEW: drawing against model, for layout plans.
     In "Check a folder", tick the 3D model together with the PDFs of its
     layout plans. For each PDF the tool:
       - reads the layer names inside the PDF and finds the model the sheet
         is drawn from (model DD-55001 is drawn through sheet model DM-55001);
       - places the sheet on the model from the coordinate grid printed on
         it (each grid cross with its E and N values);
       - compares both ways: every manhole, outfall, pipe and channel drawn
         must be in the model at the same place (0.5 m), and everything the
         model has inside the sheet's view must be drawn;
       - compares printed text only when the sheet prints it: structure
         names, cover and invert levels, pipe diameter and length (length
         in plan), tank size, channel invert levels (5 mm).
     Only the PDF and the model are used. No DWG is needed.
     How the differences are shared:
       - "<drawing> - marked.pdf" in the run folder (button "Open marked
         PDF"): a copy of the sheet with a numbered cloud at each
         difference and a note with the drawing value and the model value.
         Solid pink = the drawing and the model differ. Dashed orange = a
         point for the team to confirm. The sheet itself is not redrawn:
         the clouds are PDF comments, so they can be moved or deleted.
       - "Drawings - findings.xlsx", sheet "Drawing against model": the
         same numbers, what to do, what was the same, what was not compared,
         and where each difference is on the page and on the ground.
       - the lines in the list, part "Drawing against model": tick them and
         copy the comment for ACC as for every other check.
     What it needs, and what it says when it cannot compare:
       - The PDF must be plotted with "Include layer information". Without
         it: "could not compare".
       - Fewer than 3 grid crosses, a grid that does not fit its printed
         values within 0.10 m, or a scale that is not the printed one:
         "could not place". The place is never guessed. Sections and
         profiles sheets have no grid and are not compared.
       - The model must be checked in the same run (or an earlier run in
         the same run folder): "no 3D model was checked in this run".
     Not compared, and said under the list: channel cover levels, STOP IL
     values, roads and background, anything drawn from another file.
     The layers and legend colours are in the project profile
     (hsr.project-profile.json, "drawingMatch"), taken from the storm
     water sheets 55119 and 55120. Other disciplines need their own lines
     there before their sheets can be compared.
  2. NWC and IFC against the model:
     - Findings are written as plain sentences (what, why, what to do), and
       findings that belong together are one row: a pipe that is longer in
       the model is one row with the deleted pipe and manhole at its end.
       A value that is the same in the NWC and the IFC is said once.
     - NEW: the data fields of the property sets (Uniclass, IFC entity,
       clash test code, COBie) that are filled in the model are compared
       with the NWC and the IFC. A field that is missing or different is a
       finding; a field missing on every object is one finding.
     - Box culverts and other rectangular pipes are compared by width and
       height (10.5 compared the diagonal and gave a false finding).
     - The Summary sheet of the Excel has a line for the exports.
  3. False results from the first 10.5 run, corrected:
     - A profile taken from a surface gets the name of its alignment with
       EGL, as an existing ground line.
     - Uniclass is not asked on a surface that the same report says to
       remove before submission.
     - Coordinate system: a model with no coordinate system (code "." or
       empty) gets the finding "No coordinate system is set in this model"
       with the zone to set. "Could not be read" is used only when a code
       is there and cannot be read, and then it is "not checked".
     - Splash screen: when the stage differs from the MIDP, the rows say
       that either one may be wrong, and what to change in each case.
     - Graphical: an open pipe end at a structure is said once.
  4. Names: HV and 132 kV are EL-TRAN, MV is EL-DIST, plain "electrical"
     with no clue is EL. The Why cell has one line per wrong part. The
     question "proposed or existing?" is asked once per model. A surface in
     a network model reads "Remove before submission (no new name)".
  5. Splash screen values must be exactly as in the MIDP: "&" against
     "and" is a finding. Only capitals and extra spaces are ignored.
  6. First screen of "Check a folder": buttons "Tick all", "Untick all",
     "Models only" and "Drawings only". Several rows can be selected and
     ticked or unticked with the space bar.
  Not run in real Civil 3D or Revit by us: see the message this came with.

What changed in test version 10.5
  1. NWC and IFC against the model: real values, not boxes.
     For every pipe and structure the tool now compares the values of the
     model with the values written in the NWC and measured on the IFC body
     (see "Check exports" above). Everything it cannot check is listed as
     "there, but not checked". The line about the IFC date now says it is
     only a hint: a save alone changes nothing. Road models are left out before
     their exports are read, and the exports are read in a lighter way.
  2. Civil 3D closing on a model (found on 44001, step "asking which layers
     can be purged").
     - That step now asks only about empty layers that are not 0, Defpoints
       or xref layers, and only once.
     - Safety net: when Civil 3D closes by itself during a step, the tool
       remembers the file and the step. At the next run that step is left
       out for that file, and a note says which check could not run because
       of it. Nothing is left out quietly. The button "Try left-out steps
       again" forgets the list.
     - A drawing that cannot be read: the tool first checks that it is
       really downloaded (not only a cloud placeholder), then opens it
       read-only as it does with models. If it still cannot be read, the
       drawing is red in the list, with the reason and what to do, and the
       count is said at the top.
  3. One command: BIMCHECK. All other commands are gone (BIMCHECKOPEN,
     BIMCHECKGENERAL, BIMCHECKSPLASH, BIMCHECKMODEL, BIMCHECKDRAWINGS,
     BIMCHECKGRAPHICAL, BIMCHECKNONGRAPHICAL, BIMCHECKTITLE, BIMCHECKFOLDER,
     BIMCOLLECT, BIMCOLLECTFOLDER). In the BIMCHECK window:
       "Check the open model..."  the window with a tab per check
       "Collect data..."          from the open model, or from a folder
     Where this file says to type one of the old commands, use the button.
  4. Drawing titles: a line may be 45 characters (was 40, our mistake).
     The plot stamp under the frame is not checked any more.
  5. Names: MV is EL-DIST for utility alignments, profiles and profile
     views. A name suggestion now reads:
       Rename to: JCB_UTI_M_PR_EL-DIST_1B1_009
       Why: The name doesn't follow the JCB-HSR-TMP-C3D-Object Naming
       Convention, Revision 2.
       - one short line per wrong part
       Question: one direct question, only where a part cannot be known
     The Excel sheet "Object names" has the columns Rename to, Why, Question.
  6. Design stage: when the splash screen (PROJECT STAGE, or the -1 / -2 /
     -3 at the end of its model number) and the MIDP (Current Design Stage)
     do not say the same stage, the first line of the results says so, for
     example "Splash screen says DCP3, MIDP says DCP1", and the model is
     checked as the higher stage. Nothing is skipped as "not required" then.
     When the MIDP export lists the same number on several rows, the row
     with the highest stage is used, and a note says so.
  Not run in real Civil 3D or Revit by us: see the message this came with.

What changed in test version 10.4
  - A network (gravity or pressure) is only a container: nothing is said
    about the network object or its layer, in the model or in an export. Its
    parts (pipes, structures, fittings) are still compared, and a part that
    is really on layer 0 is still listed with that layer.
  - Everything else is as in 10.3.

What changed in test version 10.3
  One simple window to start from.
  - Civil 3D: type BIMCHECK. It now opens straight to the folder check:
    1. pick the folder, 2. press "Check files", 3. read the results per file
    (splash screen, model, graphical, non-graphical, exports) and tick what
    goes into the comment.
  - The old window with a tab per check, for the one model that is open, is
    behind the small button "Check the open model..." in that window, or type
    BIMCHECKOPEN. Use it when you fix a model and want to zoom to a problem.
  - Revit: the BIM Checker tab has two buttons: "BIM Check" (the folder
    check) and "Check the open model" (a list with the five checks).
  - Where this file says "type BIMCHECK" for the window with the tabs, type
    BIMCHECKOPEN from this version on. BIMCHECKFOLDER still works too.

What changed in test version 10.2
  - Exports: 3D is compared with 3D only. Nothing is said any more about 2D
    objects or road subassemblies in an export.
  - Exports: the findings are written in plain words, one line per kind.
  - The folder window says what the NWC / IFC check needs and shows, per
    model, whether its NWC and IFC were found. The button on the Summary tab
    is now "Check a folder, with NWC / IFC...".
  - Model check: in a network model (pipes or pressure parts, no corridor) a
    surface is to be removed before submission. No name is suggested for it.
  - Road models: their exports are not compared yet, and the tool says so.

What changed in test version 10.1
  - "Check exports" (see above), inside "Check a folder".
  - Everything else is as in 10.0.

What changed in test version 10.0
  - "Check a folder" (see above), in Civil 3D and in Revit.
  - Everything else is as in 9.9.

What changed in test version 9.9
  - Suggested names: the discipline is decided first and fits the model. In
    this order: a valid discipline already in the name stays; a profile
    follows its alignment; the Discipline Name of the model in the MIDP (or
    the code in the file name when the model is not in the MIDP: EBH is
    drainage, EUT utilities, ECH roads); the pipe networks of the model.
    The function is then taken only from that discipline. A drainage profile
    is never renamed to TRN any more.
  - No guess: when nothing says the discipline or the function, no single
    name is suggested. "Team to confirm" lists what to pick from. When two
    clues do not agree, both are shown.
  - "Taken from" names the clue that was used for each part of the name.
  - The naming document is written with its full name: JCB-HSR-TMP-C3D-Object
    Naming Convention, Revision 2.
  - Uniclass: a filled value shows only what is wrong, as "Change ... from
    ... to ...", and says when the code is right. A title that is only
    spelled differently is Minor, apart from missing or wrong codes.

What changed in test version 9.8
  - ACC summary with its Excel (above).
  - Suggested names are always complete: type from the kind of object,
    service from the model's own network, number from the name or its
    alignment. Two objects never get the same name.
  - Uniclass: only the wrong field is corrected. Alignment codes follow the
    new name.
  - IFC entity, IFC enumeration, clash test code and COBie fields that still
    hold PH or TBC are listed when the model's stage requires them.
  - Layers: the JCB template layers pass, a wrong name gets a full new name,
    and for an empty layer that purge keeps, the checker says what uses it.
  - "Team to confirm" says which suggestions are our reading of the
    standards and not written in them.
  - The by-eye list 1.8.1 to 1.8.5 is gone from the Graphical tab.
  - Safer in Civil 3D: bent pipes are no longer read by cutting solids. The
    log gets a line before each step, and if Civil 3D closes by itself the
    next start says during which step. Untick "Pictures in reports" to leave
    pictures out.
  - The version number is shown everywhere.
  - Uninstall says "removed" only after checking that nothing is left.

What changed in test version 9.5
  - Layers: a layer with a valid discipline, status and structure passes and
    is not listed, also when its minor group is not in the Excel sheet. Same
    in the Drawings tab and its ACC comment.
  - Splash title: the MIDP description is the only reference.
  - The Title blocks tab is gone (Civil 3D): title blocks are checked in the
    Drawings tab. BIMCHECKTITLE opens that tab.
  - Civil 3D version: read from Civil 3D itself when the splash screen has
    no version that can be read.
  - Drawing titles over 40 characters show how to split them; a wrong scale
    shows the MIDP scale; NOT TO SCALE is accepted.
  - Open pipe ends are not listed for power, lighting and telecom networks
    (known from the network or part names, layers or Uniclass codes).
  - Purge is one check. A model that is not in a review folder is "not
    checked" for its package folder.
  - Default names ("Alignment - (1)") get the naming pattern filled in as
    far as it is known; the parts in [brackets] are yours to fill in.
  - The panel on the right says what is on the model, what it should be and
    where that comes from, and what to do.

Drawing check: DWG and PDF
  In "Check the open model...", open the "Drawings (DWG + PDF)" tab.
  1. Browse to the folder with the DWGs and PDFs, and pick the MIDP export.
  2. Press "Check drawings". The DWGs are read without opening them on
     screen, and no file is changed.
  3. Pick a drawing in the list to see what was found and the comment for
     ACC. Edit the comment if you like, press "Copy comment", paste it in
     ACC. "Save results..." saves all comments (.txt) or the findings (.json).
  Checked on every drawing: the title block against its MIDP row, on the DWG
  and on the PDF, and the layers of the elements on the DWG. No model checks.
  Hidden title block fields and template placeholders (XX, XXX,
  DD/MM/YYYY) are ignored or listed as not filled in, only real attribute
  values are read, and layers with nothing on them are left out.
  Extra checks, each with its own tick box: DWG and PDF both there with the
  same values; file name against the MIDP number; scale against the main
  viewport; missing xrefs; drawings missing from the MIDP or from the
  folder (same packages as the drawings in the folder).
  Scale, xrefs and other stage wording are "to check", not wrong.
  A PDF that is a scan, or has another title block, is listed as not read.

Collect reference model (Civil 3D, from test version 9.2)
  In the BIMCHECK window press "Collect data..." > "From the open model...".
  It reads the drawing's geometry and saves ONE file (a .zip) to send, so
  the graphical check can learn what good networks of each type look like:
    - pipe and duct centrelines (start and end points, levels), inner and
      outer sizes, cover, structures (position, rim, sump, size), pressure
      pipes, fittings and appurtenances, and the 3D box of every part
    - alignments and their profiles (every 5 m), surfaces and the ground
      level under every part and block, blocks such as poles (name, layer,
      position, attributes), lines, polylines and feature lines
    - the Uniclass and other property set values of the parts
    - a plan picture of the whole model and of each network
  Each network gets a type (street lighting, power, ICT, storm, foul,
  potable water, irrigation, fire, gas, other). The checker suggests it
  from the function code in the name (SL, SW, PW-DIST, EL...), the
  Uniclass code and the layer, and says why. LV, MV and HV are all
  "Power". When there is no clue or the clues disagree, the cell is
  yellow and you pick the type. Then say whether the model is an approved
  example or one with problems (add a comment), and save.
  The drawing is not changed and is not included in the file.

False geometry checks (Civil 3D, from test version 9.7)
  They run in the Graphical elements tab with "Include geometry and
  connection checks" ticked. They look for modelling that is wrong to the
  eye, never at design values such as cover or spacing. Each finding is an
  issue, minor, or can be ignored. Click a finding to see it in 3D and from
  the side. For a minor finding, type the reason in the Justification
  column: it goes into the report and comes back on the next check.
  Bent cables and ducts are checked only when their route could be read;
  the report notes say which could not.

Collect from a folder (Civil 3D, from test version 9.6)
  In the BIMCHECK window press "Collect data..." > "From a folder of models...".
  Pick the folder, untick what is not a model, and press Collect.
    - Civil 3D opens each model read-only, one after the other, reads it and
      closes it without saving. It is busy meanwhile. A model you already
      have open is read as it is on screen and left open.
    - A small window at the bottom right shows the progress. Stop works at
      the next step (opening a file cannot be interrupted).
    - A model that cannot be read is listed with the reason and the next one
      is read. Data references whose source is not found are listed too.
    - Each model is kept as soon as it is read. After a Stop, or if Civil 3D
      closes, collect the same folder again and choose Yes to go on. The
      model that was being read when it closed is not tried again.
    - Then one window: the models (what was read, approved / with problems /
      leave out, comment) and all their networks (check the type).
      "Save all in one file" makes ONE .zip to send.
  Nothing is written to the folder with the models. The results are in
  Documents\BIM Checker\Reference models.

What changed in test version 9.1
  - Civil 3D: one window with tabs (above) and a Summary tab.
  - The HSR checks are five rule files, one per tab: hsr-splash,
    hsr-titleblocks, hsr-model, hsr-graphical, hsr-nongraphical
    .rules.json. Old files (hsr-qa, hsr-general) are moved to a backup
    folder when you install, backup folders are never listed, and the
    window warns if you Browse to an old rule file.
  - Model: model file size limit 500 MB (checklist item 1.7.10).
  - "Save report..." can also save the findings as JSON (pick "Findings
    for the BIM Agent"): the same output for every tab, ready for the
    future agent / MCP server.

HSR checks - from test version 9
  Uniclass is checked on pipes, structures and pressure parts (not on the
  networks), codes listed in the project LOIN Matrix are accepted, and
  layers fail only for a wrong discipline, a wrong status or a broken
  structure.
  Title blocks (Drawings tab): each sheet is found in the MIDP by its DRAWINGNUMBER and
  its title (SH_TITLE1-3), sheet no, scale, size, stage, status, revision,
  package, revision table and drawn / checked / approved are checked.

Splash screen check (HSR) - new in test version 3
  1. In MIDP Manager, export the Documents list to Excel.
  2. Open the Splash screen tab (Revit: Splash screen button), then next to
     "MIDP (register)" click Browse and pick that Excel file. It is
     remembered for next time.
  3. Run check. The HSR-SPLASH rules compare the splash screen (Civil 3D:
     the SPLASH SCREEN layout; Revit: the splash screen title block) with
     the model's MIDP row: model number + stage ending (-1/-2/-3), title,
     project stage, discipline, package, revision and the revision table,
     version, and that author / checker / approver / date are filled in.
     A wrong value shows the MIDP value as the fix, with a picture of the
     splash screen.
  4. If a rule says "Field ... not found", it lists the field names it did
     find on the splash screen. Send that line (or "Save model data") so the
     field names can be set in the HSR profile.

Review comments for ACC (new in test version 4)
  After a check, click "Review comments for ACC...". It saves, next to
  the model (or where you choose):
  - <name>.txt: one numbered line per problem, ready to paste into the
    ACC review comment (also copied to the clipboard).
  - <name> - SPLASH SCREEN marked up.png: the splash screen with each wrong
    field circled, numbered like the comments, and the correct value
    beside it. Attach it to your review comment.
  - <name>.json and "<name> - for Claude in Chrome.md": for Claude in
    Chrome on your own computer, to place the comments and markups in the
    ACC review for you. It shows you everything first and posts only after
    you say OK. It never approves, rejects or submits the review.
  ACC has no way yet for programs to add review comments directly, so
  nothing is posted by the checker itself.

Remove
  Double-click Uninstall.cmd. Your rule sets and settings are kept in
  %APPDATA%\BimChecker\Rules.

Where things are
  App:         %APPDATA%\BimChecker\App\BIM Checker.exe
  Program:     %APPDATA%\BimChecker\Revit20xx and
               %APPDATA%\Autodesk\ApplicationPlugins\BimChecker.bundle
  Rule sets:   %APPDATA%\BimChecker\Rules   (add new .rules.json and profiles here)
  Log:         %APPDATA%\BimChecker\log.txt (send this if anything fails)

ACadSharp (reads the DWG files), used in the background reader

MIT License

Copyright (c) 2021 Albert Domenech

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
