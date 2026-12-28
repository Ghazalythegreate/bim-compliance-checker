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
                    editor?.WriteMessage($"\nBIM compliance checker: last time Civil 3D closed by itself while the checker was {step}. Please send {Path.Combine(AddinSettings.Folder, "log.txt")}." +
                        (step.IndexOf("picture", StringComparison.OrdinalIgnoreCase) >= 0 ? " Pictures in reports are switched off for now; tick them again in the window if you want to try." : "") + "\n");
            }
            catch (System.Exception ex) { AddinSettings.Log("Start: " + ex.Message); }
            try
            {
                editor?.WriteMessage($"\n{ToolVersion.Name} loaded. Type BIMCHECK to start: pick a folder and check its models, drawings and NWC / IFC exports. (BIMCHECKOPEN checks only the open drawing, with a tab per check.)\n");
            }
            catch (System.Exception) { }
        }

        public void Terminate() { }
    }

    public sealed class Commands
    {
        /// <summary>Last check per tool and Civil 3D session, so reopening the window shows it again.</summary>
        private static readonly Dictionary<string, CheckSession> Sessions = new Dictionary<string, CheckSession>();

        /// <summary>
        /// The one window to start from (test version 10.3): the folder check. The window with a tab per check, for the
        /// open drawing only, is behind its "Check the open model" button, or BIMCHECKOPEN.
        /// </summary>
        [CommandMethod("BIMCHECK", CommandFlags.Session)]
        public void BimCheck() => BimCheckFolder();

        /// <summary>Opens the checker on the active drawing: one tab per check and a Summary tab. Read-only.</summary>
        [CommandMethod("BIMCHECKOPEN", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckOpen() => Open(null);

        /// <summary>Opens the checker on the Splash screen tab (models).</summary>
        [CommandMethod("BIMCHECKSPLASH", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckSplash() => Open("splash");

        /// <summary>Title blocks are checked in the Drawings tab (from test version 9.5); the old command opens it.</summary>
        [CommandMethod("BIMCHECKTITLE", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckTitle() => Open("drawings");

        /// <summary>Opens the checker on the Model tab: set-up and naming.</summary>
        [CommandMethod("BIMCHECKMODEL", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckModel() => Open("model");

        /// <summary>Opens the checker on the Graphical elements tab: geometry and connections.</summary>
        [CommandMethod("BIMCHECKGRAPHICAL", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckGraphical() => Open("graphical");

        /// <summary>Opens the checker on the Non-graphical elements tab: Uniclass and LOI parameters.</summary>
        [CommandMethod("BIMCHECKNONGRAPHICAL", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckNonGraphical() => Open("nongraphical");

        /// <summary>Opens the checker on the Drawings tab: a folder of DWGs and PDFs.</summary>
        [CommandMethod("BIMCHECKDRAWINGS", CommandFlags.Modal | CommandFlags.Redraw)]
        public void BimCheckDrawings() => Open("drawings");

        /// <summary>Collect reference model: saves the drawing's geometry and network types in one file, for learning. Read-only.</summary>
        [CommandMethod("BIMCOLLECT", CommandFlags.Modal | CommandFlags.Redraw)]
        public void BimCollect()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc is null) return;
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                using var window = new ReferenceWindow(new Civil3DModelHost(doc), Path.GetFileName(doc.Name));
                AcApp.ShowModalDialog(window);
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D BIMCOLLECT: " + ex);
                doc.Editor.WriteMessage("\nCollect reference model stopped with an error: " + ex.Message + "\n");
            }
        }

        /// <summary>
        /// Collect from a folder: opens each model read-only, reads it and closes it without saving, then one table for all.
        /// Session: only in the application context can drawings be opened and closed.
        /// </summary>
        [CommandMethod("BIMCOLLECTFOLDER", CommandFlags.Session)]
        public void BimCollectFolder()
        {
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                Civil3DFolderCollect.Run();
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D BIMCOLLECTFOLDER: " + ex);
                System.Windows.Forms.MessageBox.Show("Collecting from the folder stopped with an error: " + ex.Message +
                    "\n\nThe models read so far are kept. Collect the same folder again to go on.", "Collect reference models");
            }
        }

        /// <summary>
        /// Check a folder: checks every model and drawing of an ACC review, then one tick list for the comments. Opens the
        /// models read-only and closes them without saving. Session: see BIMCOLLECTFOLDER.
        /// </summary>
        [CommandMethod("BIMCHECKFOLDER", CommandFlags.Session)]
        public void BimCheckFolder()
        {
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                if (Civil3DFolderCheck.Run()) AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute("BIMCHECKOPEN ", true, false, false);
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Civil 3D BIMCHECKFOLDER: " + ex);
                System.Windows.Forms.MessageBox.Show("Checking the folder stopped with an error: " + ex.Message +
                    "\n\nThe files checked so far are kept. Check the same folder again to go on.", "Check a folder");
            }
        }

        /// <summary>Test version 9 command, kept so it still works: its checks are now on the Model tab.</summary>
        [CommandMethod("BIMCHECKGENERAL", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void BimCheckGeneral() => Open("model");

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
                if (window.FolderCollectRequested) { doc.SendStringToExecute("BIMCOLLECTFOLDER ", true, false, false); return; }
                if (window.FolderCheckRequested) { doc.SendStringToExecute("BIMCHECKFOLDER ", true, false, false); return; }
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
