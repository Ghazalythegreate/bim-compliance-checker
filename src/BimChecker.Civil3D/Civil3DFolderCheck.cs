using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using BimChecker.AddinUi;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// "Check a folder": the models are opened read-only one by one and closed without saving, the drawings (DWG and PDF)
    /// are read in the background, by the reader program, and by Civil 3D only when that one cannot. Then the tick list. Must run in the application context, like the folder collect.
    /// </summary>
    internal static class Civil3DFolderCheck
    {
        /// <returns>What another button of the window asked for (the open model, collect data); the caller opens it.</returns>
        public static BimCheckNext Run()
        {
            var ext = new[] { ".dwg", ".pdf" };
            using (var pick = new FolderReviewPickWindow("Civil 3D", ext, true, AcApp.DocumentManager.MdiActiveDocument is not null))
            {
                if (AcApp.ShowModalDialog(pick) != System.Windows.Forms.DialogResult.OK || pick.Run is null || pick.Checks is null) return pick.Next;
                var run = pick.Run;
                var checks = pick.Checks;
                if (run.Left > 0)
                {
                    var start = AcApp.DocumentManager.MdiActiveDocument;
                    var stuck = new List<Document>();
                    var parameters = checks.ParameterNames();
                    var tolerances = checks.Tolerances();
                    using (new Civil3DFolderCollect.QuietOpening())
                    using (var window = new RunProgress("Checking the folder", "File"))
                    using (var drawings = new BackgroundDrawings(() => run.Files.Where(f => f.Drawing && f.State is BimChecker.Core.Review.ReviewFile.Waiting or BimChecker.Core.Review.ReviewFile.Reading).Select(f => f.Path), checks.Profile, Civil3DDrawings.Read))
                    {
                        try
                        {
                            run.CheckAll(checks,
                                (path, tell) => Civil3DFolderCollect.With(path, "check a folder", stuck, (host, open) =>
                                {
                                    host.ListObjects = true;
                                    var m = host.ReadModel(parameters, tolerances, tell);
                                    if (open) m.ReadNotes.Add("This model was already open in Civil 3D: it was checked as it is on screen, with any unsaved changes.");
                                    return m;
                                }),
                                drawings.Read,
                                () => window.StopPressed, window.Tell, FolderReviewPickWindow.JustificationsFolder, pick.DrawingChecksOff, AddinSettings.Log);
                        }
                        finally { Civil3DFolderCollect.Finish(stuck, start); }
                    }
                    Civil3DFolderCollect.SayStuck(stuck, "Check a folder");
                }
                using var result = new FolderReviewWindow(run);
                AcApp.ShowModalDialog(result);
            }
            return BimCheckNext.None;
        }
    }
}
