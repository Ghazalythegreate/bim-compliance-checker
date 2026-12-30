using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using BimChecker.AddinUi;
using BimChecker.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(BimChecker.Civil3D.Plugin))]
[assembly: CommandClass(typeof(BimChecker.Civil3D.Commands))]

namespace BimChecker.Civil3D
{
    public sealed class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            DependencyResolver.Register(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "");
            // In its own method: the DLLs beside this one can only be found after the line above.
            try { Hello(); } catch (System.Exception) { }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void Hello()
        {
            var editor = AcApp.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                AddinSettings.Log($"Civil 3D started | {ToolVersion.Name}");
                foreach (var step in StepTrace.Unfinished())
                    editor?.WriteMessage($"\nBIM compliance checker: last time Civil 3D closed by itself while the checker was {step}. That step is left out on that file from now on, and the result says so. Please send {Path.Combine(AddinSettings.Folder, "log.txt")}." +
                        (step.IndexOf("picture", StringComparison.OrdinalIgnoreCase) >= 0 ? " Pictures in reports are switched off for now; tick them again in the window if you want to try." : "") + "\n");
            }
            catch (System.Exception ex) { AddinSettings.Log("Start: " + ex.Message); }
            try
            {
                editor?.WriteMessage($"\n{ToolVersion.Name} loaded. Type BIMCHECK to start. It is the only command: checking the open model and collecting data are buttons in its window.\n");
            }
            catch (System.Exception) { }
        }

        public void Terminate() { }
    }

    public sealed class Commands
    {
        /// <summary>Last check per tool and Civil 3D session, so reopening the window shows it again.</summary>
        private static readonly Dictionary<string, CheckSession> Sessions = new Dictionary<string, CheckSession>();

        /// <summary>What BIMCHECK opens next, when a window of the checker asked for another one ("collect-folder").</summary>
        private static string? _next;

        /// <summary>
        /// Not a command to type: the button "Check the open model" starts it. The window with the tabs selects objects and
        /// zooms to them, which Civil 3D only allows from a command of the drawing itself, and BIMCHECK is a command of the
        /// whole program (it opens and closes drawings). The name is kept away from "BIMCHECK" so typing that offers one command.
        /// </summary>
        internal const string OpenModelTabs = "ZZOPENMODELTABS";

        /// <summary>
        /// The only command to type (test version 10.5). It opens the BIM Check window: check a folder, and buttons for
        /// "Check the open model" and "Collect data". Session: only there can drawings be opened and closed.
        /// </summary>
        [CommandMethod("BIMCHECK", CommandFlags.Session)]
        public void BimCheck()
        {
            var next = _next;
            _next = null;
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                if (next == "collect-folder") { CollectFolder(); return; }
                switch (Civil3DFolderCheck.Run())
                {
                    case BimCheckNext.OpenModel:
                        AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute(OpenModelTabs + " ", true, false, false);
                        break;
                    case BimCheckNext.CollectModel: CollectModel(); break;
                    case BimCheckNext.CollectFolder: CollectFolder(); break;
                }
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D BIMCHECK: " + ex);
                System.Windows.Forms.MessageBox.Show("Checking the folder stopped with an error: " + ex.Message +
                    "\n\nThe files checked so far are kept. Check the same folder again to go on.", "BIM Check");
            }
        }

        /// <summary>Opens the checker on the open drawing: one tab per check and a Summary tab. Read-only. Started by the button only.</summary>
        [CommandMethod(OpenModelTabs, CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw | CommandFlags.NoHistory)]
        public void OpenModelTabsCommand() => Open(null);

        /// <summary>Collect reference model: saves the open drawing's geometry and network types in one file, for learning. Read-only.</summary>
        private static void CollectModel()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc is null) return;
            try
            {
                using (doc.LockDocument())
                using (var window = new ReferenceWindow(new Civil3DModelHost(doc), Path.GetFileName(doc.Name)))
                    AcApp.ShowModalDialog(window);
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D collect reference model: " + ex);
                System.Windows.Forms.MessageBox.Show("Collect reference model stopped with an error: " + ex.Message, "Collect reference model");
            }
        }

        /// <summary>Collect from a folder: opens each model read-only, reads it and closes it without saving, then one table for all.</summary>
        private static void CollectFolder()
        {
            try { Civil3DFolderCollect.Run(); }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D collect from a folder: " + ex);
                System.Windows.Forms.MessageBox.Show("Collecting from the folder stopped with an error: " + ex.Message +
                    "\n\nThe models read so far are kept. Collect the same folder again to go on.", "Collect reference models");
            }
        }

        private static void Open(string? tool)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc is null) return;
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                var host = new Civil3DModelHost(doc);
                using var window = new CheckerTabsWindow(host, SessionFor, tool);
                var result = AcApp.ShowModalDialog(window);
                // Both need the command of the whole program: BIMCHECK is started again, told what to open.
                if (window.FolderCollectRequested) { _next = "collect-folder"; doc.SendStringToExecute("BIMCHECK ", true, false, false); return; }
                if (window.FolderCheckRequested) { doc.SendStringToExecute("BIMCHECK ", true, false, false); return; }
                if (result == System.Windows.Forms.DialogResult.OK && window.ShowRequest.Count > 0) Show(doc, window.ShowRequest);
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D command: " + ex);
                doc.Editor.WriteMessage("\nBIM compliance checker stopped with an error: " + ex.Message + "\n");
            }
        }

        private static CheckSession SessionFor(string tool)
        {
            if (!Sessions.TryGetValue(tool, out var session)) Sessions[tool] = session = new CheckSession();
            return session;
        }

        /// <summary>Selects the objects (ids are handles) and zooms to them.</summary>
        private static void Show(Autodesk.AutoCAD.ApplicationServices.Document doc, IEnumerable<string> handles)
        {
            var db = doc.Database;
            var ids = new List<ObjectId>();
            Extents3d? extents = null;
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (var h in handles)
                {
                    if (!long.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var value)) continue;
                    if (!db.TryGetObjectId(new Handle(value), out var id) || id.IsErased) continue;
                    if (tr.GetObject(id, OpenMode.ForRead) is not Entity e) continue;
                    ids.Add(id);
                    try
                    {
                        var x = e.GeometricExtents;
                        if (extents is null) extents = x;
                        else { var t = extents.Value; t.AddExtents(x); extents = t; }
                    }
                    catch (System.Exception) { }
                }
                tr.Commit();
            }
            if (ids.Count == 0)
            {
                doc.Editor.WriteMessage("\nThese items are not drawing objects that can be shown (for example layers or settings).\n");
                return;
            }
            if (extents is { } ex) Zoom(doc.Editor, ex);
            doc.Editor.SetImpliedSelection(ids.ToArray());
            doc.Editor.WriteMessage($"\n{ids.Count} object(s) selected by the BIM compliance checker.\n");
        }

        private static void Zoom(Editor ed, Extents3d ex)
        {
            using var view = ed.GetCurrentView();
            var min = ex.MinPoint; var max = ex.MaxPoint;
            var w = Math.Max(max.X - min.X, 1.0) * 1.6;
            var h = Math.Max(max.Y - min.Y, 1.0) * 1.6;
            var ratio = view.Width / view.Height;
            if (w / h > ratio) h = w / ratio; else w = h * ratio;
            view.Target = Point3d.Origin;
            view.ViewDirection = Vector3d.ZAxis;
            view.ViewTwist = 0;
            view.CenterPoint = new Point2d((min.X + max.X) / 2, (min.Y + max.Y) / 2);
            view.Width = w;
            view.Height = h;
            ed.SetCurrentView(view);
        }
    }
}
