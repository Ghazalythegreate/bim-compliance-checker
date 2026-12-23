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
                    finally
                    {
                        foreach (var doc in stuck.ToList()) if (Close(doc)) stuck.Remove(doc);
                        try { if (start is not null && !start.IsDisposed) AcApp.DocumentManager.MdiActiveDocument = start; }
                        catch (System.Exception ex) { AddinSettings.Log("Collect from folder, back to the first drawing: " + ex.Message); }
                    }
                }
                if (stuck.Count > 0)
                    System.Windows.Forms.MessageBox.Show("Civil 3D could not close " + string.Join(", ", stuck.Select(d => Path.GetFileName(d.Name))) +
                        ". Close it yourself, without saving.", "Collect reference models");
                using var result = new FolderResultWindow(run);
                AcApp.ShowModalDialog(result);
            }
        }

        private static ReferenceModel Read(string path, Action<string> tell, List<Document> stuck)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The file is no longer there.");
            using var work = StepTrace.Work("Civil 3D | collect from a folder | " + Path.GetFileName(path));
            var doc = OpenDocument(path);
            bool mine = doc is null;
            StepTrace.Step("opening " + Path.GetFileName(path));
            if (doc is null) doc = AcApp.DocumentManager.Open(path, true);
            try
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc) AcApp.DocumentManager.MdiActiveDocument = doc;
                ReferenceModel m;
                using (doc.LockDocument())
                {
                    var before = HostApplicationServices.WorkingDatabase;
                    try
                    {
                        HostApplicationServices.WorkingDatabase = doc.Database;
                        m = new Civil3DModelHost(doc).CollectReference(tell);
                    }
                    finally { HostApplicationServices.WorkingDatabase = before; }
                }
                if (!mine) m.Notes.Add("This model was already open in Civil 3D: it was read as it is on screen, with any unsaved changes, and left open.");
                return m;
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
        private sealed class QuietOpening : IDisposable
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
