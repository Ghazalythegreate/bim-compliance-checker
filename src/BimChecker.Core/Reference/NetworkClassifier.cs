using System.Text.RegularExpressions;

namespace BimChecker.Core.Reference;

/// <summary>The network types a reference model is sorted into. Each network of a model gets its own type.</summary>
public static class NetworkTypes
{
    public sealed record NetworkType(string Id, string Name, bool Dry);

    public static readonly IReadOnlyList<NetworkType> All =
    [
        new("street-lighting", "Street lighting (SL)", true),
        new("power", "Power (LV, MV or HV)", true),
        new("ict", "ICT / telecom (TL)", true),
        new("storm", "Storm water (SW)", false),
        new("foul", "Foul / waste water (WW)", false),
        new("potable", "Potable water (PW)", false),
        new("irrigation", "Irrigation (IR)", false),
        new("fire", "Fire water", false),
        new("gas", "Gas (GS)", false),
        new("other", "Other", false),
    ];

    public static string NameOf(string? id) => All.FirstOrDefault(t => t.Id == id)?.Name ?? (id ?? "");
    public static NetworkType? Find(string? id) => All.FirstOrDefault(t => t.Id == id);
}

/// <summary>
/// Suggests the type of each network (storm, foul, potable water, street lighting, LV/MV/HV power, ICT...) from clues in
/// the model, and says why. It never decides alone: when the clues are missing or point different ways it suggests
/// nothing and the person picks. Clues, strongest first:
///   - the function code of the JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2 in the network or part names (SW, WW, PW-TRAN, SL, EL-DIST...)
///   - the Uniclass system (Ss) code on the parts (as in the project LOIN Matrix)
///   - the layer the parts are on (Layer Naming Tool Guide: C-STRM, C-SSWR, C-WATR, C-LITE, C-POWR, T-...)
///   - words in the network name or the file name (STORM, LIGHTING, POTABLE...)
/// Gravity or pressure network only breaks a tie.
/// </summary>
public static class NetworkClassifier
{
    private const string Power = "power"; // LV, MV and HV are one type (Ghazaly, 2026-12-22); the voltage is kept as a note

    /// <summary>Function codes of JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2 to types. LOIN Matrix: EL-TRAN high voltage, EL-DIST medium voltage.</summary>
    private static readonly Dictionary<string, string> FunctionCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SW"] = "storm", ["CH"] = "storm", ["WW"] = "foul",
        ["PW"] = "potable", ["PW-TRAN"] = "potable", ["PW-DIST"] = "potable",
        ["IR"] = "irrigation", ["IR-TRAN"] = "irrigation",
        ["GS"] = "gas", ["GS-DOL"] = "gas", ["GS-ADN"] = "gas",
        ["EL"] = Power, ["EL-TRAN"] = Power, ["EL-DIST"] = Power,
        ["TL"] = "ict", ["TL-ETI"] = "ict", ["TL-DU"] = "ict", ["TL-DMT"] = "ict",
        ["SL"] = "street-lighting",
    };

    /// <summary>Uniclass Ss codes (project LOIN Matrix) to types; the longest matching prefix wins.</summary>
    private static readonly (string Prefix, string Type)[] SsCodes =
    [
        ("Ss_50_35_08_85", "storm"), ("Ss_50_70_80", "storm"), ("Ss_50_35_08_30", "foul"),
        ("Ss_55_70_95", "potable"), ("Ss_55_70_42", "irrigation"), ("Ss_55_20_34", "gas"),
        ("Ss_70_30_35", Power), ("Ss_70_30_50", Power), ("Ss_70_30_45", Power),
        ("Ss_75_10_21", "ict"), ("Ss_70_80_25_70", "street-lighting"),
    ];

    /// <summary>Layer Naming Tool Guide discipline and major group codes to types.</summary>
    private static readonly Dictionary<string, string> LayerMajors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C-STRM"] = "storm", ["C-SSWR"] = "foul", ["C-WATR"] = "potable", ["C-IRRG"] = "irrigation",
        ["C-FIRE"] = "fire", ["C-GAS"] = "gas", ["C-NGAS"] = "gas", ["C-LITE"] = "street-lighting", ["C-POWR"] = Power,
    };

    private static readonly (Regex Words, string Type)[] Keywords =
    [
        (W(@"STREET ?LIGHT\w*|LIGHTING|LITE"), "street-lighting"),
        (W(@"STORM\w*|DRAIN\w*"), "storm"),
        (W(@"FOUL|SEWER\w*|SEWAGE|SANITARY|WASTE ?WATER"), "foul"),
        (W(@"POTABLE|WATER ?SUPPLY|WATER"), "potable"),
        (W(@"IRRIGATION|TSE"), "irrigation"),
        (W(@"FIRE\w*"), "fire"),
        (W(@"GAS"), "gas"),
        (W(@"ICT|TELECOM\w*|TELEPHONE|FIBRE|FIBER|COMMS?|ETISALAT"), "ict"),
        (W(@"LV|MV|HV|EHV|(LOW|MEDIUM|HIGH) ?VOLTAGE|POWER|ELECTRIC\w*"), Power),
    ];

    private static Regex W(string words) => new(@"(?<![A-Z0-9])(" + words + @")(?![A-Z0-9])", RegexOptions.IgnoreCase);

    private sealed class Clue
    {
        public double Score;
        public readonly List<string> Why = [];
    }

    /// <summary>Fills SuggestedType and SuggestedReason on every network (and Type, when it is still empty).</summary>
    public static void Classify(ReferenceModel model)
    {
        foreach (var n in model.Networks)
        {
            var (type, reason) = Suggest(n, model.PartsOf(n).ToList(), model.FileName);
            n.SuggestedType = type;
            n.SuggestedReason = reason;
            if (string.IsNullOrEmpty(n.Type)) n.Type = type;
            n.Voltage = type == Power ? VoltageOf(n, model.PartsOf(n)) : null;
        }
    }

    public static (string? Type, string Reason) Suggest(RefNetwork network, IList<RefPart> parts, string? fileName)
    {
        var clues = new Dictionary<string, Clue>();
        void Add(string type, double score, string why)
        {
            if (!clues.TryGetValue(type, out var c)) clues[type] = c = new Clue();
            if (c.Why.Contains(why)) return;
            c.Score += score;
            c.Why.Add(why);
        }

        // 1. Function codes in the network name, then in the part names (most parts must agree).
        foreach (var code in FunctionCodesIn(network.Name))
            Add(FunctionCodes[code], 3, $"function code {code} in the network name");
        var partCodes = parts.SelectMany(p => FunctionCodesIn(p.Name).Distinct()).GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() * 2 >= Math.Max(parts.Count, 1)).Select(g => g.Key);
        foreach (var code in partCodes) Add(FunctionCodes[code], 3, $"function code {code} in the part names");

        // 2. Uniclass system code on the parts.
        var ss = parts.SelectMany(p => p.Props?.Values ?? Enumerable.Empty<string?>())
            .Where(v => v is not null && v.StartsWith("Ss_", StringComparison.OrdinalIgnoreCase))
            .Select(v => v!.Trim()).GroupBy(v => v, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count());
        foreach (var g in ss)
        {
            var hit = SsCodes.Where(s => g.Key.StartsWith(s.Prefix, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.Prefix.Length).FirstOrDefault();
            if (hit.Type is not null && g.Count() * 2 >= Math.Max(parts.Count, 1)) Add(hit.Type, 3, $"Uniclass {hit.Prefix} on the parts");
        }

        // 3. Layers of the parts (most parts must agree).
        var layerTypes = parts.Select(p => (Part: p, Type: LayerType(p.Layer))).Where(x => x.Type is not null).ToList();
        foreach (var g in layerTypes.GroupBy(x => x.Type!))
            if (g.Count() * 2 >= Math.Max(parts.Count, 1))
                Add(g.Key, 2, $"layer {Major(g.First().Part.Layer!)}");

        // 4. Words in the network name and the file name.
        foreach (var (rx, type) in Keywords)
        {
            var m = rx.Match(network.Name ?? "");
            if (m.Success) Add(type, 1, $"\"{m.Value}\" in the network name");
            else if (fileName is not null && (m = rx.Match(fileName)).Success) Add(type, 0.5, $"\"{m.Value}\" in the file name");
        }

        var kindNote = network.Kind == "pressure" ? "pressure network" : "pipe network";
        if (clues.Count == 0)
            return (null, $"No clue found (no function code, Uniclass code, utility layer or name word); {kindNote}. Please pick the type.");

        var ranked = clues.OrderByDescending(kv => kv.Value.Score)
            .ThenByDescending(kv => network.Kind == "pressure" ? (kv.Key is "potable" or "irrigation" or "fire" or "gas" ? 1 : 0) : 0)
            .ToList();
        var top = ranked[0];
        string Because(KeyValuePair<string, Clue> kv) => string.Join(", ", kv.Value.Why);

        var rival = ranked.Skip(1).FirstOrDefault(kv => kv.Value.Score >= 2 && kv.Value.Score * 2 >= top.Value.Score);
        if (rival.Key is not null)
            return (null, $"Clues disagree: {NetworkTypes.NameOf(top.Key)} ({Because(top)}) and {NetworkTypes.NameOf(rival.Key)} ({Because(rival)}). Please pick.");

        var strength = top.Value.Score >= 3 ? "" : " Weak clue only: please check.";
        return (top.Key, $"From {Because(top)}; {kindNote}.{strength}");
    }

    /// <summary>The type said by the function code in a network's name; null when there is none or they disagree.</summary>
    internal static string? CodeType(string? network)
    {
        var types = FunctionCodesIn(network).Select(c => FunctionCodes[c]).Distinct().ToList();
        return types.Count == 1 ? types[0] : null;
    }

    /// <summary>Function codes among the name's "_" separated parts.</summary>
    internal static IEnumerable<string> FunctionCodesIn(string? name)
    {
        if (string.IsNullOrEmpty(name)) yield break;
        foreach (var token in name!.Split('_', ' '))
            if (FunctionCodes.ContainsKey(token.Trim())) yield return token.Trim().ToUpperInvariant();
    }

    /// <summary>Network type of a part from its own Uniclass system (Ss) code, or null.</summary>
    internal static string? SystemType(RefPart part)
    {
        foreach (var v in part.Props?.Values ?? Enumerable.Empty<string?>())
        {
            if (v is null || !v.StartsWith("Ss_", StringComparison.OrdinalIgnoreCase)) continue;
            var hit = SsCodes.Where(s => v.Trim().StartsWith(s.Prefix, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.Prefix.Length).FirstOrDefault();
            if (hit.Type is not null) return hit.Type;
        }
        return null;
    }

    private static string Major(string layer)
    {
        var parts = layer.Split('-');
        return parts.Length >= 2 ? parts[0] + "-" + parts[1] : layer;
    }

    internal static string? LayerType(string? layer)
    {
        if (string.IsNullOrEmpty(layer)) return null;
        var major = Major(layer!).ToUpperInvariant();
        if (major.StartsWith("T-", StringComparison.Ordinal)) return "ict";
        return LayerMajors.TryGetValue(major, out var type) ? type : null;
    }

    /// <summary>
    /// LV, MV or HV from the clues of a power network, kept only as a note (cover depth may differ later):
    /// EL-DIST is medium and EL-TRAN high voltage in the LOIN Matrix; layers carry kV (C-POWR-CABL-22UG: 22 kV, MV).
    /// </summary>
    public static string? VoltageOf(RefNetwork network, IEnumerable<RefPart> parts)
    {
        var names = new[] { network.Name }.Concat(parts.Select(p => p.Name)).Where(n => !string.IsNullOrEmpty(n)).ToList();
        if (names.Any(n => FunctionCodesIn(n).Contains("EL-TRAN"))) return "HV";
        if (names.Any(n => FunctionCodesIn(n).Contains("EL-DIST"))) return "MV";
        foreach (var layer in parts.Select(p => p.Layer).Where(l => !string.IsNullOrEmpty(l)).Distinct())
            if (Voltage(layer!) is { } v) return v.ToUpperInvariant();
        var w = Regex.Match(network.Name ?? "", @"(?<![A-Z])(LV|MV|HV)(?![A-Z])", RegexOptions.IgnoreCase);
        return w.Success ? w.Value.ToUpperInvariant() : null;
    }

    private static string? Voltage(string layer)
    {
        var u = layer.ToUpperInvariant();
        if (Regex.IsMatch(u, @"(^|-)LV(-|$)")) return "lv";
        if (Regex.IsMatch(u, @"(^|-)MV(-|$)")) return "mv";
        if (Regex.IsMatch(u, @"(^|-)E?HV(-|$)")) return "hv";
        var kv = Regex.Match(u, @"(?:^|-)(\d{2,3})(?:KV|UG|OH)");
        if (kv.Success && int.TryParse(kv.Groups[1].Value, out var v)) return v >= 66 ? "hv" : v >= 1 ? "mv" : "lv";
        return null;
    }

}
