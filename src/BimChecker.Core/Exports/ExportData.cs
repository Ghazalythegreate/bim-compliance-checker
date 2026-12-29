using System.Globalization;
using BimChecker.Core.Engine;

namespace BimChecker.Core.Exports;

/// <summary>
/// The data fields (property sets) of an object: taken from the model, and compared with what an export carries.
/// </summary>
public static class ExportData
{
    /// <summary>How the add-in marks a property set field among an element's values: "_pset|set|field".</summary>
    public const string Mark = "_pset|";

    /// <summary>
    /// Gives every model object the property set fields the add-in read for it. An object whose fields were not read
    /// keeps null, so nothing is concluded for it.
    /// </summary>
    public static void Fill(ModelSnapshot model)
    {
        if (model.Objects is null) return;
        if (!model.Document.TryGetValue("CustomPropertiesRead", out var read) || !string.Equals(read, "true", StringComparison.OrdinalIgnoreCase)) return;
        var byId = new Dictionary<string, SnapshotElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in model.Elements) if (!string.IsNullOrEmpty(e.Id)) byId[e.Id.TrimStart('0')] = e;
        foreach (var o in model.Objects)
        {
            if (o.Data is not null || !byId.TryGetValue(o.Handle.TrimStart('0'), out var e)) continue;
            var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in e.Props)
                if (kv.Key.StartsWith(Mark, StringComparison.Ordinal)) data[kv.Key.Substring(Mark.Length)] = kv.Value ?? "";
            o.Data = data;
        }
    }

    /// <summary>
    /// The fields that are filled in the model and are not the same in the export: missing, empty or another value.
    /// Returns how many fields were compared.
    /// </summary>
    public static int Compare(ModelObject m, ExportObject e, string kind, List<ExportDiff> diffs)
    {
        if (m.Data is null || e.Data is null) return 0;
        // The export may name the set differently (or not at all): a field is then found by its own name, when only one has it.
        ILookup<string, KeyValuePair<string, string>> byField = e.Data.ToLookup(kv => Field(kv.Key), StringComparer.OrdinalIgnoreCase);
        int compared = 0;
        foreach (var kv in m.Data.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            string want = (kv.Value ?? "").Trim();
            if (want.Length == 0) continue;
            compared++;
            string field = Field(kv.Key);
            string? have = e.Data.TryGetValue(kv.Key, out var exact) ? exact : byField[field].Count() == 1 ? byField[field].First().Value : null;
            if (have is null) diffs.Add(new ExportDiff("data fields", $"its field {field} is \"{want}\" in the model and missing in the {kind}"));
            else if (have.Trim().Length == 0) diffs.Add(new ExportDiff("data fields", $"its field {field} is \"{want}\" in the model and empty in the {kind}"));
            else if (!Same(want, have.Trim())) diffs.Add(new ExportDiff("data fields", $"its field {field} is \"{want}\" in the model and \"{have.Trim()}\" in the {kind}"));
        }
        return compared;
    }

    /// <summary>"Classification Parameters|Uniclass_2015_Pr_Code" -> "Uniclass_2015_Pr_Code".</summary>
    public static string Field(string key)
    {
        int p = key.IndexOf('|');
        return p < 0 ? key : key.Substring(p + 1);
    }

    /// <summary>The same text; or the same number or yes / no written another way ("1.50" and "1.5", "True" and "Yes").</summary>
    private static bool Same(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
            return Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Abs(x));
        static bool? Bool(string s) => s.ToLowerInvariant() switch { "true" or "yes" or "1" or ".t." => true, "false" or "no" or "0" or ".f." => false, _ => null };
        return Bool(a) is { } p && Bool(b) is { } q && p == q;
    }
}
