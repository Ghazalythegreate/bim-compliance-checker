using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Reference;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// "Collect from a folder": opens each model read-only in Civil 3D, reads it and closes it without saving.
    /// Must run in the application context (a Session command): only there can drawings be opened and closed, and no
    /// window of ours may be open over Civil 3D meanwhile.
    /// </summary>
    internal static class Civil3DFolderCollect
    {
        public static void Run()
        {
            using (var pick = new FolderPickWindow())
            {
                if (AcApp.ShowModalDialog(pick) != System.Windows.Forms.DialogResult.OK || pick.Run is null) return;
                var run = pick.Run;
                var start = AcApp.DocumentManager.MdiActiveDocument;
                var stuck = new List<Document>();
                using (new QuietOpening())
                using (var window = new RunProgress())
                {
                    try
                    {
                        run.ReadAll((path, tell) => Read(path, tell, stuck), () => window.StopPressed, window.Tell, AddinSettings.Log);
                    }
                    finally { Finish(stuck, start); }
                }
                SayStuck(stuck, "Collect reference models");
                using var result = new FolderResultWindow(run);
                AcApp.ShowModalDialog(result);
            }
        }

        private static ReferenceModel Read(string path, Action<string> tell, List<Document> stuck) =>
            With(path, "collect from a folder", stuck, (host, open) =>
            {
                var m = host.CollectReference(tell);
                if (open) m.Notes.Add("This model was already open in Civil 3D: it was read as it is on screen, with any unsaved changes, and left open.");
                return m;
            });

        /// <summary>
        /// Opens a drawing read-only, runs <paramref name="work"/> on it and closes it without saving. A drawing the person
        /// already has open is used as it is on screen (second argument true) and left open.
        /// </summary>
        internal static T With<T>(string path, string what, List<Document> stuck, Func<Civil3DModelHost, bool, T> work)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The file is no longer there.");
            using var trace = StepTrace.Work("Civil 3D | " + what + " | " + Path.GetFileName(path));
            var doc = OpenDocument(path);
            bool mine = doc is null;
            string opening = "opening " + Path.GetFileName(path);
            if (mine && StepTrace.LeftOut(opening) is { } when)
                throw new InvalidOperationException($"Not opened. Civil 3D closed by itself while opening this file on {when:d MMM yyyy}, so the checker did not open it again. Open the file yourself to see what is wrong. To try it here again, press \"Try left-out steps again\" in the BIM Check window.");
            StepTrace.Step(opening);
            if (doc is null) doc = AcApp.DocumentManager.Open(path, true);
            try
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc) AcApp.DocumentManager.MdiActiveDocument = doc;
                using (doc.LockDocument())
                {
                    var before = HostApplicationServices.WorkingDatabase;
                    try
                    {
                        HostApplicationServices.WorkingDatabase = doc.Database;
                        return work(new Civil3DModelHost(doc), !mine);
                    }
                    finally { HostApplicationServices.WorkingDatabase = before; }
                }
            }
            finally
            {
                StepTrace.Step("closing " + Path.GetFileName(path) + " without saving");
                if (mine && !Close(doc)) stuck.Add(doc);
                // Give the memory of this model back before the next one is opened.
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        /// <summary>After a run: closes what could not be closed before and goes back to the drawing the person was in.</summary>
        internal static void Finish(List<Document> stuck, Document? start)
        {
            foreach (var doc in stuck.ToList()) if (Close(doc)) stuck.Remove(doc);
            try { if (start is not null && !start.IsDisposed) AcApp.DocumentManager.MdiActiveDocument = start; }
            catch (System.Exception ex) { AddinSettings.Log("Folder run, back to the first drawing: " + ex.Message); }
        }

        internal static void SayStuck(List<Document> stuck, string title)
        {
            if (stuck.Count > 0)
                System.Windows.Forms.MessageBox.Show("Civil 3D could not close " + string.Join(", ", stuck.Select(d => Path.GetFileName(d.Name))) +
                    ". Close it yourself, without saving.", title);
        }

        /// <summary>The drawing if the person already has it open; it is read there and never closed.</summary>
        private static Document? OpenDocument(string path)
        {
            foreach (Document d in AcApp.DocumentManager)
                if (string.Equals(d.Name, path, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        private static bool Close(Document doc)
        {
            try { doc.CloseAndDiscard(); return true; }
            catch (System.Exception ex) { AddinSettings.Log("Collect from folder, close: " + ex.Message); return false; }
        }

        /// <summary>Switches off notices that would wait for a click while files are opened, and puts them back after.</summary>
        internal sealed class QuietOpening : IDisposable
        {
            private readonly Dictionary<string, object> _before = new Dictionary<string, object>();

            public QuietOpening()
            {
                foreach (var name in new[] { "PROXYNOTICE", "XREFNOTIFY", "STANDARDSVIOLATION" })
                {
                    try
                    {
                        var old = AcApp.GetSystemVariable(name);
                        AcApp.SetSystemVariable(name, (short)0);
                        _before[name] = old;
                    }
                    catch (System.Exception ex) { AddinSettings.Log($"Collect from folder, {name}: {ex.Message}"); }
                }
            }

            public void Dispose()
            {
                foreach (var kv in _before)
                    try { AcApp.SetSystemVariable(kv.Key, kv.Value); } catch (System.Exception ex) { AddinSettings.Log($"Collect from folder, {kv.Key}: {ex.Message}"); }
            }
        }
    }
}
