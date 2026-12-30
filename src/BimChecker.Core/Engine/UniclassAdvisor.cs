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
        public string? SsCode, SsTitle, PrCode, PrTitle, Row, Confirm;
    }

    private readonly List<Entry> _entries = [];
    private readonly string _source;
    public string Source => _source;
    /// <summary>Every code the project's LOIN Matrix lists, with its title. Empty: filled values are not judged.</summary>
    private readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);

    // ORG_DISCIPLINE_TYPE_STATUS_FUNCTION_..., e.g. JCB_UTI_N_PR_SW_1A1_001 (JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2).
    private static readonly Regex NameCodes = new(@"^[A-Z]{2,4}_(?:DRA|TRN|UTI)_(?<type>[A-Z]+(?:-[A-Z]+)?)_(?:EX|PR)_(?<func>[A-Z]+(?:-[A-Z]+)?)(?:_|$)", RegexOptions.IgnoreCase);

    private readonly CivilNameAdvisor? _names;
    /// <summary>The full new name the name check suggests for a name that says nothing ("Alignment - (3)"), by the old name.</summary>
    public Dictionary<string, string> NewNames { get; } = new(StringComparer.Ordinal);

    public UniclassAdvisor(ProjectProfile profile, string reference)
    {
        _names = CivilNameAdvisor.From(profile);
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
                Row = Str(o, "row"), Confirm = Str(o, "confirm"),
            });
        }
    }

    private static string? Str(JsonObject o, string k) => o[k] is JsonNode v && v.ToString().Trim() is { Length: > 0 } s ? s : null;
    private static List<string> List(JsonNode? n) =>
        n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList()
        : n is JsonNode v && v.ToString().Length > 0 ? [v.ToString()] : [];

    /// <summary>Type and function codes read from the object's name, or its network's name.</summary>
    public (string? Type, string? Function, string? From) Codes(SnapshotElement e)
    {
        foreach (var (text, from) in new[] { (e.Name, "name"), (e.Get("NetworkName"), "network name") })
        {
            if (string.IsNullOrEmpty(text)) continue;
            var m = NameCodes.Match(text!);
            var said = from == "name" ? "its name" : $"its network name ({text})";
            var func = m.Success ? m.Groups["func"].Value.ToUpperInvariant() : null;
            if (func is not null && (_names is null || _entries.Any(x => x.Functions.Contains(func, StringComparer.OrdinalIgnoreCase)))) return (m.Groups["type"].Value.ToUpperInvariant(), func, said);
            // A wrong name can still say what the service is ("JCB_UTI_N_PR_IR-RW_TRAN_1A1_001"): read as the name check reads it.
            if (_names?.Meaning(text!) is { Function: { } meant } n) return (n.Type ?? "N", meant.ToUpperInvariant(), said);
            if (NewNames.TryGetValue(text!, out var renamed) && _names?.Meaning(renamed) is { Function: { } next } r) return (r.Type ?? "N", next.ToUpperInvariant(), $"the new name suggested for it ({renamed})");
            if (func is not null) return (m.Groups["type"].Value.ToUpperInvariant(), func, said);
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
        /// <summary>The suggested value of each missing parameter. Empty when nothing is suggested.</summary>
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>What the team has to confirm about the suggested codes; null when nothing.</summary>
        public string? Confirm { get; set; }
    }

    private Entry? Row(SnapshotElement e, (string? Type, string? Function, string? From) codes) => codes.Function is null ? null : _entries.FirstOrDefault(x =>
        (x.Kinds.Count == 0 || x.Kinds.Any(k => k.Equals(e.Kind, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(k, StringComparer.OrdinalIgnoreCase) ?? false)))
        && (x.Types.Count == 0 || x.Types.Contains(codes.Type!, StringComparer.OrdinalIgnoreCase))
        && (x.Functions.Count == 0 || x.Functions.Contains(codes.Function, StringComparer.OrdinalIgnoreCase)));

    /// <summary>The IFC entity and type for an object that still has a placeholder, from the profile's table by kind and service.</summary>
    public (string Suggested, string Confirm, Dictionary<string, string> Values, string? Ask)? Ifc(SnapshotElement e, IList<string> missing, ProjectProfile profile)
    {
        if (profile.Get("$profile.loin.ifcByKind") is not JsonObject table || table["rows"] is not JsonArray rows) return null;
        var func = Codes(e).Function;
        // What the part is called in the parts list says what it is: "Circular Storm MH", "HDPE-El45", "Simple Box". A structure the team named MH-01 is a manhole too.
        var part = string.Join(" ", new[] { e.Get("PartFamily"), e.Get("PartSize"), e.Get("Description"), e.Kind == "Structure" ? e.Name : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var row = rows.OfType<JsonObject>().FirstOrDefault(o => List(o["kinds"]).Contains(e.Kind, StringComparer.OrdinalIgnoreCase)
            && (o["functions"] is null || func is not null && List(o["functions"]).Contains(func, StringComparer.OrdinalIgnoreCase))
            && (o["family"] is null || Regex.IsMatch(part, o["family"]!.ToString(), RegexOptions.IgnoreCase)));
        if (row is null) return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ask = Str(row, "ask");
        var parts = new List<string>();
        foreach (var p in missing)
            if (p.Equals("Ifc_Entity", StringComparison.OrdinalIgnoreCase) || p.Equals("Ifc_Enumeration", StringComparison.OrdinalIgnoreCase))
            {
                if (Str(row, p.EndsWith("Entity", StringComparison.OrdinalIgnoreCase) ? "entity" : "enumeration") is { } v) { values[p] = v; parts.Add($"{p} = {v}"); }
                else parts.Add($"{p} = the team picks, see the question");
            }
            else parts.Add($"{p} = the code of this service in the project clash matrix");
        return (string.Join("; ", parts), (ask is null ? "" : ask + " ") + "The IFC entity and type are the ones IFC 4.3 has for this kind of object. The clash matrix is not in the checker, so the clash test code is not filled in here.", values, ask);
    }

    /// <summary>One filled value that is not accepted: only the wrong field, what it is now and what it should be.</summary>
    public sealed class Difference
    {
        /// <summary>What is wrong, and what is right about it.</summary>
        public required string Problem { get; init; }
        /// <summary>"Uniclass_2015_Pr_Title is now "...": only the wrong fields.</summary>
        public required string Found { get; init; }
        /// <summary>"Change Uniclass_2015_Pr_Title from "..." to "..."."; null when the LOIN does not say it.</summary>
        public string? Fix { get; init; }
        /// <summary>The code is right and its title is the same words with a small spelling difference.</summary>
        public bool Spelling { get; init; }
        /// <summary>For the summary: the wrong field in words, now and should be.</summary>
        public string? Said { get; init; }
        public string? Confirm { get; init; }
        /// <summary>The same, field by field: what it is now and what it should be (null: the LOIN does not say it).</summary>
        public List<(string Field, string Now, string? To)> Changes { get; init; } = [];
    }

    public bool JudgesValues => _known.Count > 0;

    /// <summary>
    /// Filled values that are not accepted: a code that is not in the project LOIN Matrix, or a title that differs from the LOIN
    /// title of its code. Any code the LOIN lists is accepted: the team may pick another one than the checker would suggest.
    /// </summary>
    public List<Difference> Differences(SnapshotElement e, IList<string> parameters)
    {
        var list = new List<Difference>();
        if (_known.Count == 0) return list;
        foreach (var table in new[] { "Ss", "Pr" })
        {
            var codeParam = parameters.FirstOrDefault(p => Slot(p) == table + "Code");
            var titleParam = parameters.FirstOrDefault(p => Slot(p) == table + "Title");
            var code = codeParam is null ? "" : (e.Get(codeParam) ?? "").Trim();
            if (code.Length == 0) continue;
            var now = titleParam is null ? "" : (e.Get(titleParam) ?? "").Trim();
            string Change(string p, string from, string to) => $"Change {p} from \"{from}\" to \"{to}\".";
            var byTitle = now.Length == 0 ? [] : _known.Where(kv => kv.Key.StartsWith(table, StringComparison.OrdinalIgnoreCase) && Norm(kv.Value) == Norm(now)).Select(kv => kv.Key).ToList();

            if (_known.TryGetValue(code, out var title))
            {
                title = title.Trim();
                if (titleParam is null || title.Length == 0 || Norm(now) == Norm(title)) continue;
                bool spelling = byTitle.Count == 0 && Alike(Norm(now), Norm(title));
                list.Add(new Difference
                {
                    Spelling = spelling,
                    Problem = spelling ? $"Only the {table} title is spelled differently. The {table} code {code} is right."
                        : byTitle.Count == 1 ? $"The {table} code and title do not belong together: {code} is \"{title}\", but the title written is the one of {byTitle[0]}."
                        : $"The {table} title is not the title of its code. The {table} code {code} is in the LOIN Matrix as \"{title}\".",
                    Found = $"{titleParam} = {now}",
                    Fix = Change(titleParam, now, title),
                    Changes = [(titleParam, now, title)],
                    Said = $"the {table} title is “{now}” and should be “{title}”",
                    Confirm = byTitle.Count == 1 ? $"If the title is what was meant, change {codeParam} to {byTitle[0]} instead." : null,
                });
                continue;
            }
            // A code with the title of a listed one: the title says which code was meant.
            var row = Row(e, Codes(e));
            var (c, t) = table == "Ss" ? (row?.SsCode, row?.SsTitle) : (row?.PrCode, row?.PrTitle);
            bool meant = byTitle.Count == 1;
            if (meant) (c, t) = (byTitle[0], now);
            list.Add(new Difference
            {
                Problem = $"The {table} code {code} is not in {_source}." + (meant ? $" The {table} title is right and belongs to {c}." : ""),
                Found = $"{codeParam} = {code}" + (meant || titleParam is null ? "" : $"; {titleParam} = {now}"),
                Fix = c is null ? null : Change(codeParam!, code, c) + (meant || titleParam is null || t is null || Norm(t) == Norm(now) ? "" : " " + Change(titleParam, now, t.Trim())),
                Changes = c is null || meant || titleParam is null || t is null || Norm(t) == Norm(now) ? [(codeParam!, code, c)] : [(codeParam!, code, c), (titleParam, now, t.Trim())],
                Said = c is null ? null : $"the {table} code is {code} and should be {c}",
                Confirm = c is null || meant ? null : row?.Confirm,
            });
        }
        return list;
    }

    /// <summary>The same words with a typing difference ("manholes base" and "manhole base"), not another title.</summary>
    private static bool Alike(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        // A changed number is another product, never a typing difference.
        if (string.Concat(a.Where(char.IsDigit)) != string.Concat(b.Where(char.IsDigit))) return false;
        var x = Regex.Split(a, @"[^a-z0-9]+").Where(w => w.Length > 0).ToArray();
        var y = Regex.Split(b, @"[^a-z0-9]+").Where(w => w.Length > 0).ToArray();
        if (string.Concat(x) == string.Concat(y)) return true;
        return x.Length == y.Length && x.Zip(y, (p, q) => p == q || p.Length > 3 && q.Length > 3 && Distance(p, q) <= 2 && p[0] == q[0]).All(ok => ok);
    }

    private static int Distance(string a, string b)
    {
        var d = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = d[0];
            d[0] = i;
            for (int j = 1; j <= b.Length; j++) (diagonal, d[j]) = (d[j], Math.Min(Math.Min(d[j], d[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return d[b.Length];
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

        var entry = Row(e, (type, func, from));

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
                a.Confirm = entry.Confirm ?? (from!.StartsWith("the new name", StringComparison.Ordinal) ? $"The codes follow {from}: confirm the name first." : null);
                a.Explanation.Add("Suggested fix: " + string.Join("; ", values.Select(kv => $"{kv.Key} = {kv.Value}")));
                a.Explanation.Add($"Why: {_source}, row{(entry.Row?.IndexOf(';') >= 0 ? "s" : "")} {entry.Row}, for {Plural(kind, 2)} with function {func}.");
                var gaps = missing.Where(p => !values.ContainsKey(p)).ToList();
                if (gaps.Count > 0) a.Explanation.Add("Not in that row: " + string.Join(", ", gaps) + ".");
                if (peerGroups.Count > 0 && peerGroups[0].Key != Key(WithValues(e, allParameters, values)))
                {
                    var g = peerGroups[0];
                    a.Explanation.Add($"Note: {g.Count()} other {Plural(kind, g.Count())} with function {func} in this model use {Describe(g.First(), allParameters)}. Both are in the LOIN Matrix list; use one for all of them.");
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
                : $"No code in the LOIN Matrix for function {func}: correct the function in the name if it is wrong, or ask for the row to be added to the LOIN Matrix.";
            a.Explanation.Add("How to fix: attach the project property set and fill in the Uniclass Ss and Pr codes and titles from the LOIN Matrix.");
        }
        foreach (var kv in values) a.Values[kv.Key] = kv.Value.Trim();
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
