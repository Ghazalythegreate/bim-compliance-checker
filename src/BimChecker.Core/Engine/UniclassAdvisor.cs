using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Engine;

/// <summary>
/// Suggests Uniclass codes and titles (Ss and Pr) for an object that is missing them.
/// First from the project's mapping table (e.g. the LOIN Matrix rows), matched on the object kind and on the
/// type and function codes read from its name (or its network's name, for pipes and structures);
/// otherwise from other objects of the same kind and function in the model whose values the team already filled in
/// and that all agree. When neither gives an answer, nothing is suggested.
/// </summary>
public sealed class UniclassAdvisor
{
    private sealed class Entry
    {
        public List<string> Kinds = [];
        public List<string> Types = [];
        public List<string> Functions = [];
        public string? SsCode, SsTitle, PrCode, PrTitle, Row;
    }

    private readonly List<Entry> _entries = [];
    private readonly string _source;
    /// <summary>Every code the project's LOIN Matrix lists, with its title. Empty: filled values are not judged.</summary>
    private readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);

    // ORG_DISCIPLINE_TYPE_STATUS_FUNCTION_..., e.g. JCB_UTI_N_PR_SW_1A1_001 (C3D Object Naming Convention R2).
    private static readonly Regex NameCodes = new(@"^[A-Z]{2,4}_(?:DRA|TRN|UTI)_(?<type>[A-Z]+(?:-[A-Z]+)?)_(?:EX|PR)_(?<func>[A-Z]+(?:-[A-Z]+)?)(?:_|$)", RegexOptions.IgnoreCase);

    public UniclassAdvisor(ProjectProfile profile, string reference)
    {
        var node = profile.Get(reference);
        JsonArray? rows = node as JsonArray ?? (node as JsonObject)?["rows"] as JsonArray;
        _source = (node as JsonObject)?["source"]?.ToString()
                  ?? (profile.Sources[ProjectProfile.Strip(reference)] as JsonObject)?["document"]?.ToString()
                  ?? "the project's Uniclass table";
        if ((node as JsonObject)?["knownCodes"]?.ToString() is { Length: > 0 } knownRef && profile.Get(knownRef) is JsonObject known)
            foreach (var kv in known) _known[kv.Key.Trim()] = kv.Value?.ToString() ?? "";
        foreach (var n in rows ?? [])
        {
            if (n is not JsonObject o) continue;
            _entries.Add(new Entry
            {
                Kinds = List(o["kinds"]), Types = List(o["types"]), Functions = List(o["functions"]),
                SsCode = Str(o, "ssCode"), SsTitle = Str(o, "ssTitle"), PrCode = Str(o, "prCode"), PrTitle = Str(o, "prTitle"),
                Row = Str(o, "row"),
            });
        }
    }

    private static string? Str(JsonObject o, string k) => o[k] is JsonNode v && v.ToString().Trim() is { Length: > 0 } s ? s : null;
    private static List<string> List(JsonNode? n) =>
        n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList()
        : n is JsonNode v && v.ToString().Length > 0 ? [v.ToString()] : [];

    /// <summary>Type and function codes read from the object's name, or its network's name.</summary>
    public static (string? Type, string? Function, string? From) Codes(SnapshotElement e)
    {
        foreach (var (text, from) in new[] { (e.Name, "name"), (e.Get("NetworkName"), "network name") })
        {
            if (string.IsNullOrEmpty(text)) continue;
            var m = NameCodes.Match(text!);
            if (m.Success) return (m.Groups["type"].Value.ToUpperInvariant(), m.Groups["func"].Value.ToUpperInvariant(), from == "name" ? "its name" : $"its network name ({text})");
        }
        return (null, null, null);
    }

    /// <summary>Which Uniclass value a parameter holds: "SsCode", "SsTitle", "PrCode", "PrTitle", or null.</summary>
    public static string? Slot(string parameter)
    {
        var p = parameter.ToLowerInvariant();
        string? table = Regex.IsMatch(p, @"(^|[^a-z])ss([^a-z]|$)") ? "Ss" : Regex.IsMatch(p, @"(^|[^a-z])pr([^a-z]|$)") ? "Pr" : null;
        if (table is null) return null;
        if (p.IndexOf("title", StringComparison.Ordinal) >= 0 || p.IndexOf("desc", StringComparison.Ordinal) >= 0) return table + "Title";
        if (p.IndexOf("code", StringComparison.Ordinal) >= 0 || p.IndexOf("number", StringComparison.Ordinal) >= 0) return table + "Code";
        return null;
    }

    public sealed class Advice
    {
        /// <summary>"Ss_… Title; Pr_… Title", for the Suggested fix column. Empty when nothing is suggested.</summary>
        public string Suggested { get; set; } = "";
        public List<string> Explanation { get; } = [];
    }

    public bool JudgesValues => _known.Count > 0;

    /// <summary>
    /// Filled values that are not accepted: a code that is not in the project LOIN Matrix, or a title that differs
    /// from the LOIN title of its code. Accepted values (any code the LOIN lists) give no problem: the team may pick
    /// another valid code than the one the checker would suggest.
    /// </summary>
    public List<string> Judge(SnapshotElement e, IList<string> parameters)
    {
        var problems = new List<string>();
        if (_known.Count == 0) return problems;
        foreach (var table in new[] { "Ss", "Pr" })
        {
            var codeParam = parameters.FirstOrDefault(p => Slot(p) == table + "Code");
            if (codeParam is null || e.Get(codeParam) is not { } raw || raw.Trim().Length == 0) continue;
            var code = raw.Trim();
            if (!_known.TryGetValue(code, out var title))
            {
                problems.Add($"{codeParam} = {code} is not in {_source}.");
                continue;
            }
            var titleParam = parameters.FirstOrDefault(p => Slot(p) == table + "Title");
            if (titleParam is not null && e.Get(titleParam) is { } t && title.Length > 0 && Norm(t) != Norm(title))
                problems.Add($"{titleParam} = \"{t.Trim()}\" differs from the LOIN title of {code}: \"{title}\".");
        }
        return problems;
    }

    private static string Norm(string s) => Regex.Replace(s.Trim().TrimEnd('.').ToLowerInvariant(), @"\s+", " ");

    /// <param name="missing">The parameters that are missing or empty on <paramref name="e"/>.</param>
    /// <param name="filled">Other checked objects whose Uniclass parameters are all filled in.</param>
    public Advice Advise(SnapshotElement e, IList<string> missing, IList<string> allParameters, IEnumerable<SnapshotElement> filled)
    {
        var a = new Advice();
        var kind = Words(e.Kind);
        a.Explanation.Add($"Object: {e.Label} ({kind})");
        a.Explanation.Add("Why it is flagged: no Uniclass value in " + string.Join(", ", missing) + ".");
        var (type, func, from) = Codes(e);
        a.Explanation.Add(func is null
            ? "Name read with the object naming convention: the type and function codes could not be read, so the name does not say what the object is."
            : from == "its name" ? $"Name read with the object naming convention: type {type}, function {func}."
            : $"Read from {from} with the object naming convention: type {type}, function {func}.");

        // Peers: same kind and same function code, already filled in by the team.
        List<SnapshotElement> peers = func is null ? [] : filled
            .Where(p => p.Kind.Equals(e.Kind, StringComparison.OrdinalIgnoreCase) && Codes(p).Function == func).ToList();
        string Key(SnapshotElement p) => string.Join("|", allParameters.Select(k => (p.Get(k) ?? "").Trim()));
        var peerGroups = peers.GroupBy(Key).OrderByDescending(g => g.Count()).ToList();

        var entry = func is null ? null : _entries.FirstOrDefault(x =>
            (x.Kinds.Count == 0 || x.Kinds.Any(k => k.Equals(e.Kind, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(k, StringComparer.OrdinalIgnoreCase) ?? false)))
            && (x.Types.Count == 0 || x.Types.Contains(type!, StringComparer.OrdinalIgnoreCase))
            && (x.Functions.Count == 0 || x.Functions.Contains(func!, StringComparer.OrdinalIgnoreCase)));

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (entry is not null)
        {
            foreach (var p in missing)
            {
                var v = Slot(p) switch { "SsCode" => entry.SsCode, "SsTitle" => entry.SsTitle, "PrCode" => entry.PrCode, "PrTitle" => entry.PrTitle, _ => null };
                if (v is not null) values[p] = v;
            }
            if (values.Count > 0)
            {
                a.Suggested = Compact(entry.SsCode, entry.SsTitle, entry.PrCode, entry.PrTitle, missing);
                a.Explanation.Add("Suggested fix: " + string.Join("; ", values.Select(kv => $"{kv.Key} = {kv.Value}")));
                a.Explanation.Add($"Why: {_source}, row{(entry.Row?.IndexOf(';') >= 0 ? "s" : "")} {entry.Row}, for {Plural(kind, 2)} with function {func}.");
                var gaps = missing.Where(p => !values.ContainsKey(p)).ToList();
                if (gaps.Count > 0) a.Explanation.Add("Not in that row: " + string.Join(", ", gaps) + ". Pick it with the team.");
                if (peerGroups.Count > 0 && peerGroups[0].Key != Key(WithValues(e, allParameters, values)))
                {
                    var g = peerGroups[0];
                    a.Explanation.Add($"Note: {g.Count()} other {Plural(kind, g.Count())} with function {func} in this model use {Describe(g.First(), allParameters)}. Agree with the team which is right.");
                }
            }
        }
        if (values.Count == 0 && peerGroups.Count == 1)
        {
            var g = peerGroups[0];
            var p0 = g.First();
            foreach (var p in missing) if (p0.Get(p) is { Length: > 0 } v) values[p] = v.Trim();
            if (values.Count > 0)
            {
                a.Suggested = Compact(p0.Get(First(allParameters, "SsCode")), p0.Get(First(allParameters, "SsTitle")),
                                      p0.Get(First(allParameters, "PrCode")), p0.Get(First(allParameters, "PrTitle")), missing);
                if (a.Suggested.Length == 0) a.Suggested = string.Join("; ", values.Values);
                a.Explanation.Add("Suggested fix: " + string.Join("; ", values.Select(kv => $"{kv.Key} = {kv.Value}")));
                a.Explanation.Add($"Why: the same values as the {g.Count()} other {Plural(kind, g.Count())} with function {func} in this model, which the team already filled in. {_source} has no row for this object.");
            }
        }
        if (values.Count == 0)
        {
            a.Explanation.Add(peerGroups.Count > 1
                ? $"No suggestion: other {Plural(kind, 2)} with function {func} in this model use different values, and {_source} has no row for this object."
                : $"No suggestion: {_source} has no row that fits this object" + (func is null ? " and its name does not say what it is." : "."));
            a.Suggested = func is null ? "Name the object with the naming convention first: its name tells which codes it needs."
                : $"Pick the codes with the team: the LOIN Matrix has no row for function {func}.";
            a.Explanation.Add("How to fix: attach the project property set and fill in the Uniclass Ss and Pr codes and titles from the LOIN Matrix.");
        }
        return a;
    }

    private static SnapshotElement WithValues(SnapshotElement e, IList<string> all, Dictionary<string, string> values)
    {
        var copy = new SnapshotElement { Id = e.Id, Kind = e.Kind, Name = e.Name };
        foreach (var p in all) copy.Props[p] = values.TryGetValue(p, out var v) ? v : e.Get(p) ?? "";
        return copy;
    }

    private static string First(IList<string> all, string slot) => all.FirstOrDefault(p => Slot(p) == slot) ?? "";

    private static string Compact(string? ssCode, string? ssTitle, string? prCode, string? prTitle, IList<string> missing)
    {
        bool Need(string table) => missing.Any(p => Slot(p)?.StartsWith(table, StringComparison.Ordinal) == true);
        var parts = new List<string>();
        if (Need("Ss") && ssCode is not null) parts.Add((ssCode + " " + (ssTitle ?? "")).Trim());
        if (Need("Pr") && prCode is not null) parts.Add((prCode + " " + (prTitle ?? "")).Trim());
        return string.Join("; ", parts);
    }

    private static string Describe(SnapshotElement p, IList<string> all) =>
        string.Join(", ", all.Where(k => Slot(k)?.EndsWith("Code", StringComparison.Ordinal) == true).Select(k => p.Get(k) ?? "").Where(v => v.Length > 0));

    private static string Words(string kind) => Regex.Replace(kind, "(?<=[a-z])(?=[A-Z])", " ");
    private static string Plural(string words, int n)
    {
        var w = words.ToLowerInvariant();
        return n == 1 ? w : w.EndsWith("y") ? w.Substring(0, w.Length - 1) + "ies" : w.EndsWith("s") ? w + "es" : w + "s";
    }
}
