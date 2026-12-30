using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BimChecker.AddinUi;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace BimChecker.Revit
{
    /// <summary>
    /// Opens the checker window on the active model. Nothing is changed: the only transactions are the temporary
    /// snapshot views, which are rolled back before the command ends.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class CheckCommand : IExternalCommand
    {
        /// <summary>Last check per tool and Revit session, so reopening the window shows it again.</summary>
        private static readonly Dictionary<string, CheckSession> Sessions = new Dictionary<string, CheckSession>();

        /// <summary>The checking tool this button opens ("splash", "titleblocks", "model", "graphical", "nongraphical"); null: the last rule set.</summary>
        protected virtual string? Tool => null;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            DependencyResolver.Register(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "");
            var uiDoc = commandData.Application.ActiveUIDocument;
            if (uiDoc?.Document is null)
            {
                TaskDialog.Show("BIM compliance checker", "Open a model first.");
                return Result.Cancelled;
            }
            if (uiDoc.Document.IsFamilyDocument)
            {
                TaskDialog.Show("BIM compliance checker", "The checker works on project models and templates, not on families.");
                return Result.Cancelled;
            }

            try
            {
                Application.EnableVisualStyles();
                var host = new RevitModelHost(uiDoc.Document);
                var key = Tool ?? "";
                if (!Sessions.TryGetValue(key, out var session)) Sessions[key] = session = new CheckSession();
                using var window = new CheckerWindow(host, session, Tool);
                var result = window.ShowDialog(new WindowOwner(commandData.Application.MainWindowHandle));
                if (result == DialogResult.OK && window.ShowRequest.Count > 0) Show(uiDoc, window.ShowRequest);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Revit command: " + ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        /// <summary>Selects the elements and zooms to them.</summary>
        private static void Show(UIDocument uiDoc, IEnumerable<string> ids)
        {
            var doc = uiDoc.Document;
            var list = new List<ElementId>();
            foreach (var s in ids)
                if (long.TryParse(s, out var v))
                {
                    var id = new ElementId(v);
                    if (doc.GetElement(id) is not null) list.Add(id);
                }
            if (list.Count == 0)
            {
                TaskDialog.Show("BIM compliance checker", "These items are not elements that can be shown in a view (for example worksets or settings).");
                return;
            }
            uiDoc.Selection.SetElementIds(list);
            try { uiDoc.ShowElements(list); }
            catch (Exception) { /* some elements (types, families) are selectable but cannot be zoomed to */ }
        }
    }

    [Transaction(TransactionMode.Manual)] [Regeneration(RegenerationOption.Manual)]
    public sealed class GraphicalCheckCommand : CheckCommand { protected override string? Tool => "graphical"; }

    /// <summary>Non-graphical elements: Uniclass, LOI and shared parameters.</summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class NonGraphicalCheckCommand : CheckCommand { protected override string? Tool => "nongraphical"; }
    [Transaction(TransactionMode.Manual)] [Regeneration(RegenerationOption.Manual)]
    public sealed class SplashCheckCommand : CheckCommand { protected override string? Tool => "splash"; }
    [Transaction(TransactionMode.Manual)] [Regeneration(RegenerationOption.Manual)]
    public sealed class ModelCheckCommand : CheckCommand { protected override string? Tool => "model"; }
    [Transaction(TransactionMode.Manual)] [Regeneration(RegenerationOption.Manual)]
    public sealed class TitleBlockCheckCommand : CheckCommand { protected override string? Tool => "titleblocks"; }

    internal sealed class WindowOwner : IWin32Window
    {
        public WindowOwner(IntPtr handle) { Handle = handle; }
        public IntPtr Handle { get; }
    }
}
