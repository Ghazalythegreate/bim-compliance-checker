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
        /// <summary>The file the running work is about ("P2426-1B1-EUT-DD-44001.dwg"), the last part of the work's title.</summary>
        private static string _file = "";
        private static string _product = "The program";

        public static StepMemory Memory => new StepMemory(AddinSettings.Folder);

        /// <summary>
        /// When the program closed by itself during this step on the file now being worked on: the date, and the step must
        /// be left out. Null: go on. Call before <see cref="Step"/>.
        /// </summary>
        public static DateTime? LeftOut(string step)
        {
            if (_file.Length == 0) return null;
            var when = Memory.When(_file, step);
            if (when is not null) AddinSettings.Log($"  left out: {step} (the program closed during it on {_file} before)");
            return when;
        }

        /// <summary>The sentence for the result of a step that <see cref="LeftOut"/> said to leave out.</summary>
        public static string LeftOutNote(string step, DateTime when) => StepMemory.Note(step, when, _product);

        private static string OwnId()
        {
            try { using var p = Process.GetCurrentProcess(); return p.Id.ToString(); } catch (Exception) { return "0"; }
        }

        /// <summary>Work that calls into the product, e.g. "Civil 3D 2024 | drawing.dwg". Dispose when it has ended.</summary>
        public static IDisposable Work(string what)
        {
            _depth++;
            var parts = what.Split('|');
            foreach (var part in parts)
            {
                var name = part.Trim();
                if (name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) _file = name;
            }
            if (parts.Length > 1 && parts[0].Trim().Length > 0) _product = parts[0].Trim().StartsWith("Civil 3D", StringComparison.Ordinal) ? "Civil 3D" : parts[0].Trim().StartsWith("Revit", StringComparison.Ordinal) ? "Revit" : _product;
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
                File.WriteAllText(File_, step + Environment.NewLine + _file);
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
                _file = "";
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
                    var lines = File.ReadAllText(f).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    var when = File.GetLastWriteTime(f);
                    File.Delete(f);
                    if (lines.Length == 0) continue;
                    var step = lines[0].Trim();
                    var file = lines.Length > 1 ? lines[1].Trim() : "";
                    list.Add(file.Length > 0 ? step + " (" + file + ")" : step);
                    AddinSettings.Log("The program closed by itself during this step of the checker: " + step + (file.Length > 0 ? " | file " + file : ""));
                    // The same step is left out the next time this file is checked, so it does not close the program again.
                    if (file.Length > 0 && StepMemory.CanLeaveOut(step)) Memory.Remember(file, step, when);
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
