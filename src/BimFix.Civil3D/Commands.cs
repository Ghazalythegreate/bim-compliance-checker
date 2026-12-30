using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using BimChecker.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(BimFix.Civil3D.Plugin))]
[assembly: CommandClass(typeof(BimFix.Civil3D.Commands))]

namespace BimFix.Civil3D
{
    public sealed class Plugin : IExtensionApplication
    {
        internal const string Tool = "BIM Fix, version " + ToolVersion.Number;

        public void Initialize()
        {
            try { AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n{Tool} loaded. Type BIMFIX to apply the ticked rows of a findings Excel to the open model.\n"); }
            catch (System.Exception) { }
        }

        public void Terminate() { }

        internal static string LogFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BimFix", "log.txt");

        internal static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {Tool}  {text}{Environment.NewLine}");
            }
            catch (System.Exception) { }
        }
    }

    public sealed class Commands
    {
        /// <summary>
        /// Pick the Excel, see every change, apply. All of it is one command, so one Undo takes everything back.
        /// The drawing is never saved here.
        /// </summary>
        [CommandMethod("BIMFIX", CommandFlags.Modal)]
        public void BimFix()
        {
            Document? doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc is null) return;
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                using var window = new FixWindow(doc);
                AcApp.ShowModalDialog(window);
                if (window.Changed) doc.Editor.Regen();
            }
            catch (System.Exception ex)
            {
                Plugin.Log(ex.ToString());
                System.Windows.Forms.MessageBox.Show($"BIM Fix stopped with an error: {ex.Message}\n\nThe details are in {Plugin.LogFile}.", "BIM Fix");
            }
        }
    }
}
