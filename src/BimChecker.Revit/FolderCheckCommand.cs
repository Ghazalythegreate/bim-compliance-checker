using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BimChecker.AddinUi;
using BimChecker.Core.Engine;

namespace BimChecker.Revit
{
    /// <summary>"Check a folder" works without a model open.</summary>
    public sealed class AlwaysAvailable : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
    }

    /// <summary>
    /// "Check a folder": opens each model detached from its central file, checks it and closes it without saving, then
    /// shows the tick list for the ACC comments.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class FolderCheckCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            DependencyResolver.Register(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "");
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                return Run(commandData.Application);
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Revit check a folder: " + ex);
                message = "Checking the folder stopped with an error: " + ex.Message + " The files checked so far are kept. Check the same folder again to go on.";
                return Result.Failed;
            }
        }

        private static Result Run(UIApplication ui)
        {
            var owner = new WindowOwner(ui.MainWindowHandle);
            using var pick = new FolderReviewPickWindow("Revit", new[] { ".rvt" });
            if (pick.ShowDialog(owner) != DialogResult.OK || pick.Run is null || pick.Checks is null) return Result.Cancelled;
            var run = pick.Run;
            var checks = pick.Checks;
            if (run.Left > 0)
            {
                var app = ui.Application;
                var parameters = checks.ParameterNames();
                var tolerances = checks.Tolerances();
                using var window = new RunProgress("Checking the folder", "File");
                run.CheckAll(checks, (path, tell) => Read(app, path, parameters, tolerances, tell),
                    path => new Core.Drawings.DrawingFile { Path = path, Error = "Drawings are checked in Civil 3D." },
                    () => window.StopPressed, window.Tell, FolderReviewPickWindow.JustificationsFolder, null, AddinSettings.Log);
            }
            using var result = new FolderReviewWindow(run);
            result.ShowDialog(owner);
            return Result.Succeeded;
        }

        private static ModelSnapshot Read(Autodesk.Revit.ApplicationServices.Application app, string path, ICollection<string> parameters, IDictionary<string, double> tolerances, Action<string> tell)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The file is no longer there.");
            using var work = StepTrace.Work("Revit | check a folder | " + Path.GetFileName(path));
            foreach (Document d in app.Documents)
                if (!d.IsLinked && string.Equals(d.PathName, path, StringComparison.OrdinalIgnoreCase))
                {
                    var m = new RevitModelHost(d, path).ReadModel(parameters, tolerances, tell);
                    m.ReadNotes.Add("This model was already open in Revit: it was checked as it is on screen, with any unsaved changes.");
                    return m;
                }

            var info = BasicFileInfo.Extract(path);
            if (info.IsSavedInLaterVersion) throw new InvalidOperationException($"This model was saved in Revit {info.Format}. Check it with that version.");
            // Revit upgrades an older model while opening it; the checks would then see the wrong version.
            if (!info.IsSavedInCurrentVersion) throw new InvalidOperationException($"This model was saved in Revit {info.Format}, and this is Revit {app.VersionNumber}. Check it with Revit {info.Format}.");
            if (StepTrace.LeftOut("opening " + Path.GetFileName(path)) is { } closed)
                throw new InvalidOperationException($"Not opened. Revit closed by itself while opening this file on {closed:d MMM yyyy}, so the checker did not open it again. Open the file yourself to see what is wrong. To try it here again, press \"Try left-out steps again\" in the BIM Check window.");
            StepTrace.Step("opening " + Path.GetFileName(path));
            using var options = new OpenOptions();
            if (info.IsWorkshared)
            {
                options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                options.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
            }
            var doc = app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), options);
            try { return new RevitModelHost(doc, path).ReadModel(parameters, tolerances, tell); }
            finally
            {
                StepTrace.Step("closing " + Path.GetFileName(path) + " without saving");
                try { doc.Close(false); }
                catch (Exception ex) { AddinSettings.Log("Check a folder, close: " + ex.Message); }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
