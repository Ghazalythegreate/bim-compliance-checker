using System.Windows.Forms;
using BimChecker.AddinUi;
using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Review;

namespace BimChecker.App;

/// <summary>
/// The standalone BIM Checker: "Check a folder" without opening Civil 3D. The windows are those of the add-ins.
/// Drawings are read by the background reader; Civil 3D models by Civil 3D's Core Console, one model at a time.
/// It reads only, has no AI and makes no internet connection.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Failed(e.Exception);
        try
        {
            AddinSettings.Log($"App started | {ToolVersion.Name}");
            var engine = Engine();
            while (CheckFolder(engine)) { }
        }
        catch (Exception ex) { Failed(ex); }
    }

    private static void Failed(Exception ex)
    {
        AddinSettings.Log("App: " + ex);
        MessageBox.Show("The check stopped with an error: " + ex.Message + "\n\nThe files checked so far are kept. Check the same folder again to go on.", "BIM Checker");
    }

    private static ModelEngine Engine()
    {
        var install = EngineInstall.Pick(Civil3DFinder.Find(AddinSettings.Log), out var why);
        var engine = new ModelEngine(install, why, AddinSettings.Log);
        // "2026:1" or "2026:1:w": what worked the last time, so the first model does not wait for the trying again.
        var last = (AddinSettings.Load().EngineWay ?? "").Split(':');
        if (install is not null && last.Length >= 2 && last[0] == install.Version)
        {
            engine.Way = last[1];
            engine.ReadOnly = !(last.Length > 2 && last[2] == "w");
        }
        if (install is null) AddinSettings.Log("Model engine: not available, " + why);
        return engine;
    }

    private static void Remember(ModelEngine engine, string version)
    {
        if (engine.Way is null) return;
        var now = version + ":" + engine.Way + (engine.ReadOnly ? "" : ":w");
        var settings = AddinSettings.Load();
        if (settings.EngineWay == now) return;
        settings.EngineWay = now;
        settings.Save();
    }

    /// <returns>False when the person closed the first window: the app ends.</returns>
    private static bool CheckFolder(ModelEngine engine)
    {
        var how = engine.Install is { } civil
            ? $"Models are read by Civil 3D {civil.Version} on this computer, one after the other. Drawings (DWG and PDF) are read by the checker itself, several at once."
            : $"Models cannot be read here: {engine.Why}. Drawings (DWG and PDF) can.";
        using var pick = new FolderReviewPickWindow("Civil 3D", [".dwg", ".pdf"], background: how) { ShowInTaskbar = true, ShowIcon = false };
        if (pick.ShowDialog() != DialogResult.OK || pick.Run is null || pick.Checks is null) return false;
        var run = pick.Run;
        var checks = pick.Checks;
        if (run.Left > 0)
        {
            var parameters = checks.ParameterNames();
            var tolerances = checks.Tolerances();
            Action<string> telling = _ => { };
            using var window = new RunProgress("Checking the folder", "File", taskbar: true);
            using var drawings = new BackgroundDrawings(
                () => run.Files.Where(f => f.Drawing && f.State is ReviewFile.Waiting or ReviewFile.Reading).Select(f => f.Path), checks.Profile,
                // A DWG the background reader cannot read: Civil 3D's own reader, in the Core Console.
                path => engine.ReadDrawing(path, telling, out var problem) ?? new DrawingFile { Path = path, Error = "This DWG could not be read. " + problem });
            try
            {
                run.CheckAll(checks,
                    (path, tell) => engine.ReadModel(path, parameters, tolerances, tell),
                    (path, tell) => { telling = tell; return drawings.Read(path, tell); },
                    () => window.StopPressed, window.Tell, FolderReviewPickWindow.JustificationsFolder, pick.DrawingChecksOff, AddinSettings.Log);
            }
            finally { if (Version(engine) is { } v) Remember(engine, v); }
        }
        using var result = new FolderReviewWindow(run) { ShowInTaskbar = true, ShowIcon = false };
        result.ShowDialog();
        return true;
    }

    private static string? Version(ModelEngine engine) => engine.Install?.Version;
}
