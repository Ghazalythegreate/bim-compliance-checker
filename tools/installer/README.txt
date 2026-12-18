BIM COMPLIANCE CHECKER - TEST VERSION 8 (work PC add-ins)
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
  3. Go to the "BIM Checker" tab and click "Check model".
  4. Pick the rule set (e.g. ksia-qa.rules.json). The matching project profile
     is picked for you. Click "Run check".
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
  2. Type BIMCHECK and press Enter. The same window opens.

Splash screen check (HSR) - new in test version 3
  1. In MIDP Manager, export the Documents list to Excel.
  2. In the checker window, pick hsr-qa.rules.json, then next to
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
