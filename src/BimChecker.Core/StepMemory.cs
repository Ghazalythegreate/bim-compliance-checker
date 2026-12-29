using System.Globalization;

namespace BimChecker.Core;

/// <summary>
/// Remembers the steps during which Revit or Civil 3D closed by itself, per file. The next time the same file is checked
/// that step is left out and the result says so, so one bad file does not close the program on every run. Kept as a small
/// text file (one line per file and step), which the person can delete to try everything again.
/// </summary>
public sealed class StepMemory
{
    public const string FileName = "left-out-steps.txt";
    private readonly string _path;

    public StepMemory(string folder) { _path = Path.Combine(folder, FileName); }

    public sealed record Entry(string File, string Step, DateTime When);

    public List<Entry> All()
    {
        var list = new List<Entry>();
        try
        {
            if (!File.Exists(_path)) return list;
            foreach (var line in File.ReadAllLines(_path))
            {
                var p = line.Split('\t');
                if (p.Length < 3 || p[0].Length == 0 || p[1].Length == 0) continue;
                DateTime.TryParseExact(p[2], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when);
                list.Add(new Entry(p[0], p[1], when));
            }
        }
        catch (Exception) { /* an unreadable memory only means nothing is left out */ }
        return list;
    }

    /// <summary>Notes that the program closed during <paramref name="step"/> while working on <paramref name="file"/> (a file name).</summary>
    public void Remember(string file, string step, DateTime when)
    {
        file = Clean(Path.GetFileName(file));
        step = Clean(step);
        if (file.Length == 0 || step.Length == 0 || When(file, step) is not null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, $"{file}\t{step}\t{when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{Environment.NewLine}");
        }
        catch (Exception) { }
    }

    /// <summary>When the program closed during this step on this file; null when it never did.</summary>
    public DateTime? When(string file, string step)
    {
        file = Clean(Path.GetFileName(file));
        step = Clean(step);
        foreach (var e in All())
            if (string.Equals(e.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Step, step, StringComparison.OrdinalIgnoreCase)) return e.When;
        return null;
    }

    /// <summary>Steps the readers know how to leave out. Any other step is not remembered: leaving it out is not possible.</summary>
    public static bool CanLeaveOut(string step) =>
        new[] { "reading ", "asking which ", "finding what holds", "counting the objects", "opening " }.Any(p => step.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>A step is remembered for this file, so checking it again will leave that step out instead of closing the program.</summary>
    public bool Knows(string file)
    {
        file = Clean(Path.GetFileName(file));
        return All().Any(e => string.Equals(e.File, file, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Forgets everything, so every step is tried again.</summary>
    public void Forget()
    {
        try { File.Delete(_path); } catch (Exception) { }
    }

    /// <summary>The sentence for the result: what was left out, why, and how to try it again.</summary>
    public static string Note(string step, DateTime when, string product) =>
        $"Left out on this file: {step}. {product} closed by itself during this step on {when:d MMM yyyy}, so the checker did not try it again on this file. " +
        "Everything else was checked. To try it again, press \"Try left-out steps again\" in the BIM Check window.";

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
