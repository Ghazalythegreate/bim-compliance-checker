BIM COMPLIANCE CHECKER - TEST VERSION 9 (work PC add-ins)
=========================================================

What it does
  Checks the open Revit model or Civil 3D drawing against a client rule set
  (KSIA, HSR...) and its project profile, plus built-in geometry checks.
  It lists every issue with a suggested fix, selects and zooms to the issue
  in the model, and saves a report (web page with snapshot pictures, or CSV).
  It is read-only: it never changes your model or drawing.
  It contains no AI and makes no internet connections. To use the BIM Agent
  (the AI, on your own computer), export a package (see below).

Install (once)
  1. Close Revit and Civil 3D.
  2. Unzip this folder anywhere (for example your Downloads folder).
  3. Double-click Install.cmd. A black window lists what was installed.
     Press any key to close it. No administrator rights are needed.
     If Windows shows "Windows protected your PC", click More info > Run anyway.

Use in Revit 2024 / 2025 / 2026
  1. Open the model (or a template .rte / .rvt).
  2. If Revit asks about loading "BIM compliance checker", click
     "Always Load".
  3. Go to the "BIM Checker" tab. There is one button per tool:
     General checks, Splash screen, Model check, Title blocks (the old
     "Check model" button still opens the window with any rule set).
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
  2. Type one of these commands and press Enter. The same window opens,
     with that tool's rule set picked:
       BIMCHECKGENERAL  general checks (coordinates, units, purge, file...)
       BIMCHECKSPLASH   splash screen against the MIDP
       BIMCHECKMODEL    layers, object names and Uniclass
       BIMCHECKTITLE    every drawing sheet's title block against the MIDP
       BIMCHECK         any rule set (as before)

Four HSR tools - new in test version 9
  The HSR checks are now four rule files, one per tool, each with its own
  report: hsr-general, hsr-splash, hsr-model and hsr-titleblocks
  .rules.json. The old hsr-qa.rules.json is moved to the Rules backup
  folder when you install. "Save report..." can also save the findings
  as JSON (pick "Findings for the BIM Agent"): the same output for every
  tool, ready for the future agent / MCP server.
  Model check: Uniclass is checked on pipes, structures and pressure parts
  (not on the networks), codes listed in the project LOIN Matrix are
  accepted, and layers fail only for a wrong discipline, a wrong status
  or a broken structure; new codes are listed to log in the guide.
  Title blocks: each sheet is found in the MIDP by its DRAWINGNUMBER and
  its title (SH_TITLE1-3), sheet no, scale, size, stage, status, revision,
  package, revision table and drawn / checked / approved are checked.

Splash screen check (HSR) - new in test version 3
  1. In MIDP Manager, export the Documents list to Excel.
  2. Run BIMCHECKSPLASH (Revit: Splash screen button), then next to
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
  Program:     %APPDATA%\BimChecker\Revit20xx and
               %APPDATA%\Autodesk\ApplicationPlugins\BimChecker.bundle
  Rule sets:   %APPDATA%\BimChecker\Rules   (add new .rules.json and profiles here)
  Log:         %APPDATA%\BimChecker\log.txt (send this if anything fails)
