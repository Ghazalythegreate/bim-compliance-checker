using BimChecker.Core.Engine;
using Microsoft.Win32;

namespace BimChecker.App;

/// <summary>Finds the Civil 3D versions on this computer that the engine is built for.</summary>
internal static class Civil3DFinder
{
    private static readonly (string Release, string Version)[] Releases = [("R24.3", "2024"), ("R25.0", "2025"), ("R25.1", "2026")];

    public static List<EngineInstall> Find(Action<string> log)
    {
        var found = new List<EngineInstall>();
        foreach (var (release, version) in Releases)
        {
            try
            {
                string? folder = null, product = null;
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Autodesk\AutoCAD\" + release))
                    foreach (var name in key?.GetSubKeyNames() ?? [])
                    {
                        using var sub = key!.OpenSubKey(name);
                        if (sub?.GetValue("AcadLocation") is not string location || !IsCivil(location)) continue;
                        folder = location;
                        product = name;
                        break;
                    }
                // Not in the registry (or not readable): the usual place.
                if (folder is null)
                {
                    var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "AutoCAD " + version);
                    if (IsCivil(usual)) folder = usual;
                }
                if (folder is null) continue;
                var install = new EngineInstall
                {
                    Version = version, Folder = folder, Console = Path.Combine(folder, "accoreconsole.exe"), Profile = product is null ? null : Profile(release, product),
                    EngineDll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins", "BimChecker.bundle", "Contents", version, "BimChecker.Civil3D.Engine.dll"),
                };
                found.Add(install);
                log($"Civil 3D {version} found in {folder} | Core Console {(File.Exists(install.Console) ? "there" : "MISSING")} | profile {install.Profile ?? "(none found)"} | engine {(File.Exists(install.EngineDll) ? "installed" : "NOT installed")}");
            }
            catch (Exception ex) { log($"Looking for Civil 3D {version}: {ex.Message}"); }
        }
        if (found.Count == 0) log("No Civil 3D 2024, 2025 or 2026 was found on this computer: models cannot be read here, drawings can.");
        return found;
    }

    private static bool IsCivil(string folder) => File.Exists(Path.Combine(folder, "C3D", "AeccDbMgd.dll"));

    /// <summary>The Civil 3D profile of this person, metric first ("&lt;&lt;C3D_Metric&gt;&gt;").</summary>
    private static string? Profile(string release, string product)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Autodesk\AutoCAD\{release}\{product}\Profiles");
            var names = (key?.GetSubKeyNames() ?? []).Where(n => n.Contains("C3D", StringComparison.OrdinalIgnoreCase)).ToList();
            return names.FirstOrDefault(n => n.Contains("Metric", StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        }
        catch (Exception) { return null; }
    }
}
