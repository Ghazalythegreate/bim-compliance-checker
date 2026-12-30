FEDERATED MODEL READER FOR NAVISWORKS - TEST VERSION 1

Needs Navisworks Manage or Simulate 2024, 2025 or 2026. It does not work in Navisworks Freedom.
It only reads. It never changes or saves the model, and sends nothing anywhere.

INSTALL
1. Unzip the whole folder.
2. Close Navisworks and double-click Install.cmd. No administrator rights are needed.

USE
1. Open the federated model (NWD or NWF) in Navisworks.
2. Open the "Tool add-ins" tab and press "Read federated model".
3. A list opens. Check that the finished road and finished ground are ticked, then press "Read and save...".
4. Choose where to save the zip file, and send that file.

WHAT THE FILE HOLDS
Names of the files, layers, categories and objects, their positions, up to three example values of each property,
and the shapes of the road and ground you ticked. The model file itself is not included.

A large model can take a while. The progress window has a Cancel button. One very large surface can hold the
progress still while it is read.

If something goes wrong, send %APPDATA%\BimChecker\navisworks-log.txt

To remove it, run Uninstall.cmd.
