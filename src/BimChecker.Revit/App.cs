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
            try
            {
                const string tab = "BIM Checker";
                try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* already there */ }
                var panel = application.CreateRibbonPanel(tab, "Compliance");
                var icon = Icons.Load("check32.png");
                var small = Icons.Load("check16.png");
                foreach (var (id, text, type, tip) in new[]
                {
                    ("BimCheckerGeneral", "General\nchecks", typeof(GeneralCheckCommand), "Units, coordinates, purging, warnings, file size and geometry."),
                    ("BimCheckerSplash", "Splash\nscreen", typeof(SplashCheckCommand), "The splash screen against the MIDP and the BEP."),
                    ("BimCheckerCheckModel", "Model\ncheck", typeof(ModelCheckCommand), "The client's naming and classification (names, parameters, Uniclass)."),
                    ("BimCheckerTitleBlocks", "Title\nblocks", typeof(TitleBlockCheckCommand), "Every sheet's title block against the MIDP."),
                })
                {
                    var button = new PushButtonData(id, text, assembly, type.FullName)
                    {
                        ToolTip = tip + " Read-only.",
                        LongDescription = "Runs the checking tool's rules on the open model and lists every issue with a suggested fix. Nothing in the model is changed.",
                    };
                    if (icon is not null) button.LargeImage = icon;
                    if (small is not null) button.Image = small;
                    panel.AddItem(button);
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
