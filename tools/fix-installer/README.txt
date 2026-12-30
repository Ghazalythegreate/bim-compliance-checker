BIM FIX - TEST VERSION @VERSION@ (for the modeler)
==================================================

What it does
  Applies the rows you ticked in the findings Excel to the open Civil 3D
  model: object names, layers, Uniclass, IFC and COBie values.
  It changes ONLY the rows you ticked, and it never saves the model.
  It has no AI and makes no internet connections.
  TEST VERSION: use it on a copy of the model first.

Install (once)
  1. Close Civil 3D.
  2. Unzip this folder and double-click Install.cmd.
     If Windows shows "Windows protected your PC": More info > Run anyway.

In the Excel (sheet "Fixes to apply")
  1. Check the column "New value". Correct it if needed.
     Yellow rows need a look, or a value from you.
  2. Choose Yes under "Apply?" for each row you accept.
     Many rows: filter the column "Field" or "New value", then fill Yes down.
  3. Save the Excel. Do not rename or delete its sheets or columns.

In Civil 3D
  1. Open the model the Excel was made for (same file name).
  2. Type BIMFIX, press "Choose the Excel..." and pick the file.
  3. Read the list: what will change, what is skipped and why.
  4. Press "Apply". Check the model, then save it yourself.
     One Undo (Ctrl+Z) takes everything back.
  The result of each row is saved in an Excel beside the one you picked.

What is skipped
  - The object or value changed since the check, or is not there any more.
  - The new name breaks the naming convention, or is already used.
  - Objects that come from another drawing (data shortcuts, xrefs):
    correct them in their own drawing.
  - A Uniclass code or title that is not in the project LOIN Matrix.
  - Fields Civil 3D fills in itself.
  It never deletes anything. If a layer with the new name exists already,
  the objects move to it and the old layer stays, empty, for you to purge.

After renaming objects that other drawings use
  Save the model. In the Prospector, right-click Data Shortcuts > Validate
  Data Shortcuts. Then synchronise each drawing that uses them and choose
  "Update the reference name".

Problems: send %APPDATA%\BimFix\log.txt
Remove: close Civil 3D and run Uninstall.cmd.
