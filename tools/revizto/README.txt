REVIZTO SEARCH SET CHECK - TEST VERSION 2
=========================================

Finds the search sets in a Revizto folder that collect no objects, and saves a
report. It only reads from Revizto and never changes the project. No AI.

Before the first run (once, by a Revizto account owner or admin)
  1. ws.revizto.com > Tools > Manage account info > Developer Portal >
     + Add custom app. Redirect URI, exactly:  http://127.0.0.1/callback
     Keep the client ID and client secret, then activate the app.
  2. For each project: Tools > My projects > open the project > Extended API
     access > Edit > select "Enable API access to object properties" > Apply.
     Then sync a new version of the project from the Revizto app: Revizto
     prepares the object data when a version is synced.

Start
  Windows: unzip, then double-click "Start search set check.cmd".
           If Windows shows "Windows protected your PC": More info > Run anyway.
  Mac:     unzip, then right-click "Start search set check.command" > Open.
           If the Mac blocks it: System Settings > Privacy & Security > Open Anyway.
  Your browser opens. Keep the black window open while you use it.

Use
  1. First time: choose your region, paste the client ID and secret, Save.
  2. Sign in to Revizto (on Revizto's own page).
  3. Pick the project and the search set folder. Subfolders are included.
  4. Click "Check search sets", then "Save report" or "Save for Excel".

What the results mean
  Empty          the set finds no objects in the project version last synced.
  Not checked    Revizto could not run this set for the tool; the reason is
                 shown. Open it in Revizto to see for yourself.
  Finds objects  the set finds at least one object.
  Only search sets your own Revizto user can see are checked. Another person's
  private sets are not listed.

Your data
  The client ID and secret are stored on this computer, in the folder
  .revizto-search-set-check in your user folder. Delete that folder to remove them.
  The Revizto sign-in is forgotten when you close the tool.
