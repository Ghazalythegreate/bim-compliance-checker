BIM COMPLIANCE CHECKER - TEST VERSION 2 (work PC add-ins)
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

Remove
  Double-click Uninstall.cmd. Your rule sets and settings are kept in
  %APPDATA%\BimChecker\Rules.

Where things are
  Program:     %APPDATA%\BimChecker\Revit20xx and
               %APPDATA%\Autodesk\ApplicationPlugins\BimChecker.bundle
  Rule sets:   %APPDATA%\BimChecker\Rules   (add new .rules.json and profiles here)
  Log:         %APPDATA%\BimChecker\log.txt (send this if anything fails)
