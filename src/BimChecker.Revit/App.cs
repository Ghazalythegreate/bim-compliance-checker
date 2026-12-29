using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using BimChecker.AddinUi;

namespace BimChecker.Revit
{
    /// <summary>Adds the "BIM Checker" tab with the "Check model" button.</summary>
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            var assembly = Assembly.GetExecutingAssembly().Location;
            DependencyResolver.Register(Path.GetDirectoryName(assembly) ?? "");
            // A step during which Revit closed by itself last time is remembered, and left out for that file from now on.
            try { StepTrace.Unfinished(); } catch (Exception) { }
            try
            {
                const string tab = "BIM Checker";
                try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* already there */ }
                var panel = application.CreateRibbonPanel(tab, "Compliance");
                var icon = Icons.Load("check32.png");
                var small = Icons.Load("check16.png");
                // Two buttons only (test version 10.3): the folder check to start from, and the open model with its tabs.
                var folder = new PushButtonData("BimCheckerFolder", "BIM\nCheck", assembly, typeof(FolderCheckCommand).FullName)
                {
                    ToolTip = "Start here. Pick a folder: every model in it is checked, then you tick what goes into each file's comment. Read-only. Version " + BimChecker.Core.ToolVersion.Number + ".",
                    LongDescription = "Opens each model detached, checks it and closes it without saving. Nothing is sent to ACC: you copy each comment and paste it yourself.",
                    AvailabilityClassName = typeof(AlwaysAvailable).FullName,
                };
                if (icon is not null) folder.LargeImage = icon;
                if (small is not null) folder.Image = small;
                panel.AddItem(folder);
                // The checks of the open model sit behind one button, as a list.
                var open = new PulldownButtonData("BimCheckerOpenModel", "Check the\nopen model")
                {
                    ToolTip = "Checks only the model that is open now, one check at a time. Read-only. Version " + BimChecker.Core.ToolVersion.Number + ".",
                };
                if (icon is not null) open.LargeImage = icon;
                if (small is not null) open.Image = small;
                if (panel.AddItem(open) is PulldownButton list)
                    foreach (var (id, text, type, tip) in new[]
                    {
                        ("BimCheckerSplash", "Splash screen", typeof(SplashCheckCommand), "The splash screen against the MIDP and the BEP."),
                        ("BimCheckerCheckModel", "Model", typeof(ModelCheckCommand), "Set-up and naming: units, coordinates, purging, warnings, file size, names."),
                        ("BimCheckerGraphical", "Graphical elements", typeof(GraphicalCheckCommand), "Geometry: duplicates, connections, levels and slopes."),
                        ("BimCheckerNonGraphical", "Non-graphical elements", typeof(NonGraphicalCheckCommand), "Information: Uniclass, LOI and shared parameters."),
                        ("BimCheckerTitleBlocks", "Title blocks", typeof(TitleBlockCheckCommand), "Drawings: every sheet's title block against the MIDP."),
                    })
                    {
                        var button = new PushButtonData(id, text, assembly, type.FullName)
                        {
                            ToolTip = tip + " Read-only. Version " + BimChecker.Core.ToolVersion.Number + ".",
                            LongDescription = "Runs the checking tool's rules on the open model and lists every issue with a suggested fix. Nothing in the model is changed.",
                        };
                        if (small is not null) button.Image = small;
                        if (icon is not null) button.LargeImage = icon;
                        list.AddPushButton(button);
                    }
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Revit ribbon: " + ex);
            }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }

    internal static class Icons
    {
        /// <summary>Loads a PNG that sits next to the add-in; null when it is missing.</summary>
        public static System.Windows.Media.ImageSource? Load(string file)
        {
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "", file);
                if (!File.Exists(path)) return null;
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(path);
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.EndInit();
                return image;
            }
            catch (Exception) { return null; }
        }
    }
}
