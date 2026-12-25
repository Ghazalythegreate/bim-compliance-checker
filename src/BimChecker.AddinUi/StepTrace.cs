using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using BimChecker.Core;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// Leaves a trace when Revit or Civil 3D closes by itself. Before each step that calls into the product a line goes to
    /// log.txt and the step is written to a small file per running product; the file is removed when the work ends normally.
    /// If the file is still there when the product starts again, the product closed during that step, and we can say which.
    /// </summary>
    public static class StepTrace
    {
        private static readonly string Id = OwnId();
        private static string File_ => Path.Combine(AddinSettings.Folder, "running-" + Id + ".txt");
        private static int _depth;

        private static string OwnId()
        {
            try { using var p = Process.GetCurrentProcess(); return p.Id.ToString(); } catch (Exception) { return "0"; }
        }

        /// <summary>Work that calls into the product, e.g. "Civil 3D 2024 | drawing.dwg". Dispose when it has ended.</summary>
        public static IDisposable Work(string what)
        {
            _depth++;
            AddinSettings.Log("START " + what + " | checker version " + ToolVersion.Number);
            return new Ended(what);
        }

        /// <summary>Call before a step. <paramref name="log"/> false: only the running file (for steps that repeat many times).</summary>
        public static void Step(string step, bool log = true)
        {
            if (log) AddinSettings.Log("  step: " + step);
            try
            {
                Directory.CreateDirectory(AddinSettings.Folder);
                File.WriteAllText(File_, step);
            }
            catch (Exception) { }
        }

        private sealed class Ended : IDisposable
        {
            private readonly string _what;
            private bool _done;
            public Ended(string what) { _what = what; }
            public void Dispose()
            {
                if (_done) return;
                _done = true;
                AddinSettings.Log("END " + _what);
                if (--_depth > 0) return;
                _depth = 0;
                try { File.Delete(File_); } catch (Exception) { }
            }
        }

        /// <summary>
        /// The steps during which the product closed by itself since the last look (normally none). Each is logged and its file
        /// removed. When it closed while making pictures, pictures in reports are switched off until the user ticks them again.
        /// </summary>
        public static IReadOnlyList<string> Unfinished()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(AddinSettings.Folder)) return list;
                foreach (var f in Directory.GetFiles(AddinSettings.Folder, "running-*.txt"))
                {
                    var id = Path.GetFileNameWithoutExtension(f).Substring("running-".Length);
                    if (id == Id || StillRunning(id, f)) continue;
                    var step = File.ReadAllText(f).Trim();
                    File.Delete(f);
                    list.Add(step);
                    AddinSettings.Log("The program closed by itself during this step of the checker: " + step);
                    bool pictures = step.IndexOf("picture", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool styles = step.IndexOf("layers of the Civil 3D styles", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!pictures && !styles) continue;
                    var s = AddinSettings.Load();
                    if (pictures) s.Pictures = false;
                    if (styles) s.StyleLayers = false;
                    s.Save();
                }
            }
            catch (Exception ex) { AddinSettings.Log("Reading the last step: " + ex.Message); }
            return list;
        }

        /// <summary>That process is still alive and is older than its file (Windows gives old numbers to new programs).</summary>
        private static bool StillRunning(string id, string file)
        {
            try
            {
                using var p = Process.GetProcessById(int.Parse(id));
                return p.StartTime <= File.GetLastWriteTime(file);
            }
            catch (ArgumentException) { return false; }
            catch (Exception) { return true; }
        }
    }
}
