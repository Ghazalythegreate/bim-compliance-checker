BIM Agent - test version 1 (phase A)
====================================

The BIM Agent is the AI part. It runs on YOUR OWN computer (Mac or Windows), never on the work PC.
It reads model packages exported from Revit / Civil 3D on the work PC, checks them against the
client rules, finds the causes, proposes fixes for you to approve, and writes the QC report and
the client comment sheet.

Before using it with real project data, please get your IT's and employer's OK: a package holds
element names, values, findings and pictures from the model (not the model file itself), and the
BIM Agent sends what it reads to Claude. Until then, use the sample package that comes with it.

What you need
-------------
- A Claude API key: sign in at https://platform.claude.com, add a little credit (Billing),
  then Settings > API keys > Create key. This is separate from your Claude subscription.
  A QC run usually costs a few dollars; the app shows the running cost at the top.

Start it on a Mac
-----------------
1. Unzip this file (double-click it). Move the "BIM Agent" folder somewhere you like, e.g. Applications or Documents.
2. The first time only: right-click "Start BIM Agent.command" > Open, then click Open in the warning.
   (macOS warns because the app isn't from the App Store.) After that, double-click it.
3. A Terminal window opens and your browser shows the BIM Agent. Keep the Terminal window open
   while you use it; close it to stop.
4. Click Settings (top right) and paste your Claude API key.

Start it on Windows
-------------------
1. Unzip this file. Open the "BIM Agent" folder.
2. Double-click "Start BIM Agent.cmd". If Windows SmartScreen warns, click More info > Run anyway.
3. Your browser shows the BIM Agent. Keep the black window open while you use it.
4. Click Settings (top right) and paste your Claude API key.

Try it with the sample
----------------------
Click the suggestion "QC the sample storm network package for KSIA, workflow 1", or type it.
The sample is made-up Civil 3D storm network data (not a real project) with problems on purpose:
pipe names, a pipe not connected to its manhole, a backfall, a structure on layer 0.
The agent will: check it, show pictures, ask you to approve renames on a card, and write
the QC report (web page) and comment sheet (Excel). Open them from the links in the chat.

Use it with a real model (after IT's OK)
----------------------------------------
1. On the work PC: in Revit (BIM Checker tab > Check model) or Civil 3D (command BIMCHECK),
   run the check, then click "Export package for BIM Agent..." and save the .bimpkg file.
2. Copy the .bimpkg file to this computer (USB drive or a shared folder your IT allows).
3. Drag it onto the left side of the BIM Agent and ask, e.g. "QC this for KSIA, workflow 1".

Where your files are
--------------------
Mac: your home folder > BIM Agent. Windows: Documents\BIM Agent.
  Packages   model packages you added
  Rules      client rule sets and project profiles (KSIA and HSR are included)
  Documents  client documents you added (BEP, EIR, naming standards, checklists)
  Outputs    QC reports, comment sheets, approved fixes, review sheets
  Log        every conversation: what the agent read, proposed, and what you approved
The Folder button (top right) opens it.

New client
----------
Drop their checklist (Excel) and standards (BEP, EIR, naming convention, LOIN: PDF, Word or Excel)
into the BIM Agent and say e.g. "Set up a new client called ABC from these documents".
It reads them, then shows you the rules and project values it found on approval cards.
Nothing is saved until you approve it.

If something goes wrong
-----------------------
Send the newest file from the Log folder, and a screenshot of the window.
