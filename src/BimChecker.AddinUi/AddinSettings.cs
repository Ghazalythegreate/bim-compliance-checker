using System;
using System.IO;
using System.Text.Json;

namespace BimChecker.AddinUi
{
    /// <summary>Choices remembered between runs, in %APPDATA%\BimChecker\settings.json.</summary>
    public sealed class AddinSettings
    {
        public string? RulesPath { get; set; }
        public string? ProfilePath { get; set; }
        /// <summary>The project's deliverables register (MIDP Excel export) last used.</summary>
        public string? RegisterPath { get; set; }
        /// <summary>Drawing check: the last folder of DWGs and PDFs, and the extra checks switched off.</summary>
        public string? DrawingsFolder { get; set; }
        public bool DrawingsSubfolders { get; set; } = true;
        public System.Collections.Generic.List<string>? DrawingChecksOff { get; set; }
        /// <summary>Collect from a folder: the last folder of models.</summary>
        public string? CollectFolder { get; set; }
        public bool CollectSubfolders { get; set; }
        public bool IncludeProposed { get; set; } = true;
        public bool HidePassed { get; set; }
        public bool IncludeGeometry { get; set; } = true;

        /// <summary>%APPDATA%\BimChecker: settings, rule sets, logs.</summary>
        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BimChecker");

        /// <summary>Where the installer puts rule sets and project profiles, and where the window looks for them.</summary>
        public static string RulesFolder => Path.Combine(Folder, "Rules");

        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static AddinSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AddinSettings>(File.ReadAllText(FilePath)) ?? new AddinSettings();
            }
            catch (Exception) { /* a damaged settings file only loses the last choices */ }
            return new AddinSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception) { /* not worth interrupting the user */ }
        }

        /// <summary>Appends a line to %APPDATA%\BimChecker\log.txt (errors and timings, for support).</summary>
        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch (Exception) { }
        }
    }
}
