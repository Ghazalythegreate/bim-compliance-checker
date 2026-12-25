using System.Text.Json;

namespace BimChecker.Core.Engine;

/// <summary>
/// The reasons people wrote for minor findings, one small file per model. They come back on the next check of the same
/// model as long as the same parts have the same finding.
/// </summary>
public sealed class Justifications
{
    private readonly string _path;
    private readonly Dictionary<string, string> _texts;

    private Justifications(string path, Dictionary<string, string> texts) { _path = path; _texts = texts; }

    public static Justifications Load(string folder, string? modelName)
    {
        var name = new string((string.IsNullOrWhiteSpace(modelName) ? "model" : modelName!).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        var path = Path.Combine(folder, name + ".json");
        Dictionary<string, string>? texts = null;
        if (File.Exists(path)) texts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        return new Justifications(path, new Dictionary<string, string>(texts ?? [], StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The same finding on the next run: the check and its parts, whichever part is listed first.</summary>
    private static string Key(string ruleId, Finding f) =>
        ruleId + "|" + string.Join("+", new[] { f.ElementId ?? "" }.Concat(f.OtherIds ?? []).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

    /// <summary>Puts the saved reasons on the report's findings.</summary>
    public void Apply(CheckReport report)
    {
        foreach (var r in report.Results)
            foreach (var f in r.Findings.Where(f => f.Level == Reference.FindingLevels.Minor))
                f.Justification = _texts.TryGetValue(Key(r.Rule.Id, f), out var t) ? t : null;
    }

    /// <summary>Keeps (or, when empty, forgets) the reason of one finding and saves the file.</summary>
    public void Set(string ruleId, Finding f, string? text)
    {
        f.Justification = string.IsNullOrWhiteSpace(text) ? null : text!.Trim();
        if (f.Justification is null) _texts.Remove(Key(ruleId, f)); else _texts[Key(ruleId, f)] = f.Justification;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(_texts, new JsonSerializerOptions { WriteIndented = true }));
    }
}
