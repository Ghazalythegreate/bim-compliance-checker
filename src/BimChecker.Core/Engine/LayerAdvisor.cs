using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;
using BimChecker.Core.Standards;

namespace BimChecker.Core.Engine;

/// <summary>
/// Explains a layer that is not in the project's approved layer list and says what to do with it.
/// The name is read part by part with the layer guide's code lists (discipline, major group, minor groups, status);
/// the replacement is chosen from approved layers of the same discipline and major group whose description
/// (Layer Database) matches what is on the layer (the object types the add-in counted), not from spelling alone.
/// When no layer clearly fits, no layer is named.
/// </summary>
public sealed class LayerAdvisor
{
    private readonly List<string> _approved;
    private readonly Dictionary<string, string> _descriptions;
    private readonly IReadOnlyDictionary<string, string>[] _codes;
    private static readonly string[] PartNames = ["discipline", "major group", "minor group 1", "minor group 2", "status"];

    public LayerAdvisor(ProjectProfile profile, ICodeLists codes, IEnumerable<string> approved)
    {
        _approved = approved.Where(a => a.Contains('-')).ToList();
        _descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (profile.Get("$profile.naming.layerDescriptions") is JsonObject d)
            foreach (var kv in d) if (kv.Value is not null) _descriptions[kv.Key] = kv.Value.ToString();
        if (profile.Get("$profile.naming.layerFixes") is JsonObject own)
        {
            foreach (var a in own["accepted"] as JsonArray ?? []) _accepted.Add(new Regex(a!.ToString(), RegexOptions.IgnoreCase));
            foreach (var o in (own["fixes"] as JsonArray ?? []).OfType<JsonObject>())
                _fixes.Add((new Regex(o["match"]!.ToString(), RegexOptions.IgnoreCase), o["to"]!.ToString(), o["why"]?.ToString() ?? "", o["onlyWith"] is { } w ? new Regex(w.ToString(), RegexOptions.IgnoreCase) : null));
        }
        _codes = new[] { "disciplineDesignator", "majorGroup", "minorGroup1", "minorGroup2", "status" }
            .Select(k => { try { return codes.Codes(k); } catch { return (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(); } })
            .ToArray();
    }

    private readonly List<Regex> _accepted = [];
    private readonly List<(Regex Match, string To, string Why, Regex? OnlyWith)> _fixes = [];

    public sealed class Advice
    {
        public string? Confirm { get; set; }
        public string Suggested { get; init; } = "";
        /// <summary>The one layer name the fix leads to (a new name, or the layer its objects move to); null when there is none.</summary>
        public string? To { get; set; }
        /// <summary>Nothing to rename: the layer is empty and only has to be purged.</summary>
        public bool PurgeOnly { get; set; }
        public List<string> Explanation { get; } = [];
    }

    /// <summary>How a layer that is not in the approved lists breaks (or keeps) the HSR layer naming rules.</summary>
    public enum Verdict
    {
        /// <summary>Discipline-Major[-Minor1][-Minor2][-Status], discipline and status from the guide: right, whatever the major and minor codes (the guide's list of those is not complete).</summary>
        FollowsStructure,
        /// <summary>The name is not built as Discipline-Major-Minor-Minor-Status (spaces, "_", wrong lengths...).</summary>
        BrokenStructure,
        /// <summary>The discipline designator is not one of the guide's (fixed list).</summary>
        WrongDiscipline,
        /// <summary>The one-letter status is not one of the guide's (fixed list).</summary>
        WrongStatus,
    }

    // Discipline (1-2) - Major (3-4) [- Minor 1] [- Minor 2] [- Status]; "~" pads short codes, "&" appears in R-M&EL.
    private static readonly Regex Structure = new(@"^[A-Z0-9]{1,2}-[A-Z0-9~&]{3,4}(-[A-Z0-9~&]{1,8}){0,3}$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Judges a layer that is not in the approved lists by the guide's own rules (Layer Naming Tool Guide v2):
    /// the discipline designator and the status come from fixed lists; major and minor group codes may be added
    /// by the team (DATA sheet: "New entries are allowed only on MAJOR GROUP, MINOR GROUP 1 and MINOR GROUP 2"),
    /// as long as the new layer is logged in the New Layers Log.
    /// </summary>
    public (Verdict Verdict, string Detail, List<string> NewCodes) Judge(string layer)
    {
        var parts = layer.Split('-');
        if (!Structure.IsMatch(layer))
            return (Verdict.BrokenStructure, "it is not built as Discipline-Major group-Minor group 1-Minor group 2-Status with '-' between the parts" +
                (Regex.IsMatch(layer, @"[ _.,()]") ? " (it has spaces, '_' or other characters the guide does not use)" : ""), []);
        if (!Has(_codes[0], parts[0]))
            return (Verdict.WrongDiscipline, $"'{parts[0]}' is not a discipline designator in the guide (the discipline list is fixed)", []);
        int last = parts.Length - 1;
        if (last >= 2 && parts[last].Length == 1 && !Has(_codes[4], parts[last]))
            return (Verdict.WrongStatus, $"'{parts[last]}' is not a status in the guide (the status list is fixed: {string.Join(", ", _codes[4].Keys.Where(k => k.Length == 1 && char.IsLetter(k[0])))})", []);
        var newCodes = new List<string>();
        if (!Has(_codes[1], parts[1])) newCodes.Add($"{parts[1]} (major group)");
        for (int i = 2; i < parts.Length; i++)
        {
            if (i == last && parts[i].Length == 1) continue;
            if (!Has(_codes[2], parts[i]) && !Has(_codes[3], parts[i])) newCodes.Add($"{parts[i]} (minor group)");
        }
        return (Verdict.FollowsStructure, "", newCodes);
    }

    private static bool Has(IReadOnlyDictionary<string, string> codes, string code) =>
        codes.Keys.Any(k => k.TrimEnd('~').Equals(code.TrimEnd('~'), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The finding for a layer not in the approved lists; null for a layer with a valid discipline, status and structure:
    /// it is right, and is not listed (Ghazaly, 2026-12-22: the minor groups are not all in the Excel sheet).
    /// </summary>
    /// <param name="others">The other layers of the model, for fixes that depend on them.</param>
    public Advice? AdviseByRules(SnapshotElement e, string layer, string listName, out Verdict verdict, IEnumerable<string>? others = null)
    {
        var (v, detail, _) = Judge(layer);
        verdict = v;
        if (v == Verdict.FollowsStructure || _accepted.Any(a => a.IsMatch(layer))) return null;
        int? count = int.TryParse(e.Get("ObjectCount"), out var n) ? n : null;
        var canPurge = e.Get("CanPurge") is { } cp ? cp.Equals("true", StringComparison.OrdinalIgnoreCase) : (bool?)null;
        bool empty = canPurge == true || (count == 0 && canPurge is null);
        var parts = layer.Split('-');

        if (count == 0 && !empty)
        {
            // Empty but the normal purge keeps it: say what holds it (Ghazaly, 2026-12-22).
            var held = e.Get("HeldBy");
            var h = new Advice();
            h.Explanation.Add($"Layer {layer}");
            h.Explanation.Add($"Why it is flagged: {detail}.");
            h.Explanation.Add("What is on it: no objects" + (string.IsNullOrEmpty(held) ? ", but the drawing still uses it, so the normal purge keeps it." : $", but the normal purge keeps it because of {held}."));
            var to = Fixed(layer, others);
            var how = string.IsNullOrEmpty(held)
                ? "Nothing is drawn on it, but purge keeps it. Use the LAYDEL command on this layer; it also cleans the blocks that use it."
                : $"Nothing is drawn on it, but it is used by {held}. Change that to {(to is null ? "layer 0" : to.Value.To)}, then purge this layer.";
            h.Explanation.Add("Suggested fix: " + how);
            return With(h, how, purge: true);
        }
        if (!empty && Fixed(layer, others) is { } known)
        {
            var k = new Advice();
            k.Explanation.Add($"Layer {layer}");
            k.Explanation.Add($"Why it is flagged: {detail}.");
            k.Explanation.Add(WhatIsOn(count, canPurge, e));
            var approved = _approved.Contains(known.To, StringComparer.OrdinalIgnoreCase);
            var fix = $"Rename the layer to {known.To}" + (approved ? "." : " and log it in the New Layers Log.");
            k.Explanation.Add("Suggested fix: " + fix);
            k.Explanation.Add($"Why {known.To}: {known.Why}.");
            var done = With(k, fix, known.To);
            done.Confirm = "The new layer name is not in the approved list: it is built from the codes of the layer guide, so it goes in the New Layers Log.";
            return done;
        }
        if (!empty && count > 0 && Regex.IsMatch(layer, @"NOT.?USED|DUMMY|(^|[^A-Z])TEMP", RegexOptions.IgnoreCase))
        {
            var u = new Advice();
            u.Explanation.Add($"Layer {layer}");
            u.Explanation.Add($"Why it is flagged: {detail}.");
            u.Explanation.Add(WhatIsOn(count, canPurge, e));
            var fix = $"The name says it is working content: delete {Objects(count.Value, "its ")} if not needed, or move {(count == 1 ? "it" : "them")} to the layer of the object, then purge this layer.";
            u.Explanation.Add("Suggested fix: " + fix);
            return With(u, fix);
        }

        if (v == Verdict.WrongDiscipline)
        {
            // Only the same name with a valid discipline: everything else (type, status) stays as it is.
            var all = _approved.Where(l => { var p = l.Split('-'); return p.Length == parts.Length && Has(_codes[0], p[0]) && p.Skip(1).SequenceEqual(parts.Skip(1), StringComparer.OrdinalIgnoreCase); }).ToList();
            // Only a likely typo of the discipline (same first letter, e.g. GN -> G); another discipline is another owner.
            var same = all.Where(l => char.ToUpperInvariant(l[0]) == char.ToUpperInvariant(parts[0][0])).ToList();
            var a = new Advice();
            var x = a.Explanation;
            x.Add($"Layer {layer}");
            x.Add($"Why it is flagged: {detail}.");
            x.Add(WhatIsOn(count, canPurge, e));
            string fix = empty ? "Purge this layer (nothing uses it)."
                : same.Count == 1 ? $"Move {Objects(count ?? 0, "its ")} to {same[0]}, then purge this layer."
                : $"Rename it with a discipline designator from the guide (e.g. {Example(parts)}).";
            x.Add("Suggested fix: " + fix);
            if (same.Count == 1 && !empty) x.Add($"Why {same[0]}: the same name with a valid discipline; the major group, minor groups and status stay the same.");
            if (same.Count != 1 && all.Count > 0) x.Add("Approved layers with the same name for other disciplines: " + string.Join(", ", all) + ". Not suggested: they belong to another discipline.");
            return With(a, fix, same.Count == 1 ? same[0] : null, empty);
        }

        if (v == Verdict.WrongStatus)
        {
            var a = new Advice();
            var x = a.Explanation;
            x.Add($"Layer {layer}");
            x.Add($"Why it is flagged: {detail}.");
            x.Add(WhatIsOn(count, canPurge, e));
            var renamed = layer.Substring(0, layer.Length - 1) + (Regex.IsMatch(layer, "EXIST", RegexOptions.IgnoreCase) ? "E" : "N");
            var fix = empty ? "Purge this layer (nothing uses it)." : $"Rename it to {renamed}: the design is new work (N); use E if these objects are existing.";
            x.Add("Suggested fix: " + fix);
            var s = With(a, fix, renamed, empty);
            if (!empty) s.Confirm = "New or existing: confirm the status.";
            return s;
        }

        // Broken structure: what is on it decides, as before.
        var b = Advise(e, layer, listName);
        b.Explanation[1] = $"Why it is flagged: {detail}.";
        return b;
    }

    /// <summary>The replacement the profile gives for a known wrong name; null when it has none or the new name breaks the guide too.</summary>
    private (string To, string Why)? Fixed(string layer, IEnumerable<string>? others)
    {
        foreach (var (match, to, why, onlyWith) in _fixes)
        {
            if (match.Match(layer) is not { Success: true } m || onlyWith is not null && others?.Any(o => onlyWith.IsMatch(o)) != true) continue;
            var name = m.Result(to).ToUpperInvariant();
            if (_approved.Contains(name, StringComparer.OrdinalIgnoreCase) || Judge(name).Verdict == Verdict.FollowsStructure) return (name, why);
        }
        return null;
    }

    private string Example(string[] parts)
    {
        var d = _codes[0].Keys.FirstOrDefault(k => k.Length >= 1 && parts[0].StartsWith(k.Substring(0, 1), StringComparison.OrdinalIgnoreCase)) ?? "C";
        return d + "-" + string.Join("-", parts.Skip(1));
    }

    private static string WhatIsOn(int? count, bool? canPurge, SnapshotElement e)
    {
        var types = ParseTypes(e.Get("ObjectTypes"));
        if (count is null) return "What is on it: not read by this version of the add-in.";
        if (count == 0) return canPurge == true ? "What is on it: nothing, and nothing uses it." : "What is on it: no objects, but a style, block or setting still points at it.";
        return $"What is on it: {Objects(count.Value)}" + (types.Count > 0 ? ": " + string.Join(", ", types.Select(t => $"{t.Type} {t.Count}")) : "") + ".";
    }

    public Advice Advise(SnapshotElement e, string layer, string listName)
    {
        var a = new Advice();
        var x = a.Explanation;
        x.Add($"Layer {layer}");
        x.Add($"Why it is flagged: it is not in {listName}.");
        var (decoded, meanings) = Decode(layer);
        if (decoded.Length > 0) x.Add("Name read with the layer guide's codes: " + decoded + ".");

        int? count = int.TryParse(e.Get("ObjectCount"), out var n) ? n : null;
        var canPurge = e.Get("CanPurge") is { } cp ? cp.Equals("true", StringComparison.OrdinalIgnoreCase) : (bool?)null;
        var types = ParseTypes(e.Get("ObjectTypes"));
        if (count is null) x.Add("What is on it: not read by this version of the add-in.");
        else if (count == 0) x.Add(canPurge == true ? "What is on it: nothing, and nothing uses it." : "What is on it: no objects, but a style, block or setting still points at it.");
        else x.Add($"What is on it: {Objects(count.Value)}" + (types.Count > 0 ? ": " + string.Join(", ", types.Select(t => $"{t.Type} {t.Count}")) : "") + ".");

        if (canPurge == true || (count == 0 && canPurge is null))
        {
            a = With(a, "Purge this layer (nothing uses it).", purge: true);
            x.Add("Suggested fix: purge it. It holds nothing, so nothing has to move.");
            return a;
        }

        var ranked = Rank(layer, meanings, types);
        var best = ranked.Count > 0 && ranked[0].Score > 0 && (ranked.Count == 1 || ranked[0].Score > ranked[1].Score || ranked[0].Spelling < ranked[1].Spelling)
            ? ranked[0] : null;
        var objects = count is null ? "its objects" : Objects(count.Value, "its ");
        var parts = layer.Split('-');
        string fix;
        if (best is not null)
        {
            fix = count == 0
                ? $"No objects, but a style or block uses it: change that to {best.Layer}, then purge this layer."
                : $"Move {objects} to {best.Layer}, then purge this layer.";
            x.Add("Suggested fix: " + fix);
            x.Add($"Why {best.Layer}: the Layer Database describes it as '{Desc(best.Layer)}'. It has the same discipline and major group ({parts[0]}-{parts[1]})" +
                  (best.Matched.Count > 0 ? $", and its description matches what is on the layer ({string.Join(", ", best.Matched)})." : "."));
        }
        else
        {
            var family = parts.Length >= 2 && _approved.Any(l => SameGroup(l, parts)) ? $" (e.g. one of the {parts[0]}-{parts[1]} layers)" : "";
            fix = count == 0
                ? "No objects, but a style or block uses it: change that to an approved layer, then purge this layer."
                : $"Move {objects} to an approved layer{family} and purge this layer, or log it in the New Layers Log if it is really needed.";
            x.Add("Suggested fix: " + fix);
            x.Add(ranked.Count == 0
                ? $"Why no layer is named: the approved list has no layer with the same discipline and major group ({(parts.Length >= 2 ? parts[0] + "-" + parts[1] : layer)})."
                : "Why no layer is named: none of the approved layers in this group clearly matches what is on this layer, so the choice is left to you.");
        }
        var others = ranked.Where(r => r != best && r.Score > 0).Take(3).ToList();
        if (others.Count == 0 && best is null) others = ranked.Take(3).ToList();
        if (others.Count > 0) x.Add("Other options: " + string.Join(", ", others.Select(o => $"{o.Layer} ({Desc(o.Layer)})")) + ".");
        x.Add("If none fits: build a new name with the layer naming tool and log it in the New Layers Log.");
        return With(a, fix, best?.Layer, count == 0);
    }

    private static Advice With(Advice a, string suggested, string? to = null, bool purge = false)
    {
        var b = new Advice { Suggested = suggested, To = purge ? null : to, PurgeOnly = purge };
        b.Explanation.AddRange(a.Explanation);
        return b;
    }

    private static string Objects(int n, string prefix = "") => n == 1 ? prefix + "1 object" : $"{prefix}{n} objects";

    private string Desc(string layer) => _descriptions.TryGetValue(layer, out var d) ? d : "no description";

    private static bool SameGroup(string candidate, string[] parts)
    {
        var p = candidate.Split('-');
        return p.Length >= 2 && parts.Length >= 2 && p[0].Equals(parts[0], StringComparison.OrdinalIgnoreCase) &&
               p[1].TrimEnd('~').Equals(parts[1].TrimEnd('~'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"C = Civil (OK), ROAD = Roadways (OK), ASPT = not a code in the guide"; also the meanings found.</summary>
    private (string Text, List<string> Meanings) Decode(string layer)
    {
        var parts = layer.Split('-');
        var bits = new List<string>();
        var meanings = new List<string>();
        for (int i = 0; i < parts.Length; i++)
        {
            // A one-letter last part after the major group is the status (N, E, D...).
            var slot = i == parts.Length - 1 && i >= 2 && parts[i].Length == 1 ? 4 : Math.Min(i, 3);
            var lists = slot == 3 ? new[] { _codes[3], _codes[2] } : slot == 2 ? new[] { _codes[2], _codes[3] } : new[] { _codes[slot] };
            string? meaning = null;
            foreach (var l in lists)
            {
                meaning = l.FirstOrDefault(kv => kv.Key.TrimEnd('~').Equals(parts[i].TrimEnd('~'), StringComparison.OrdinalIgnoreCase)).Value;
                if (meaning is not null) break;
            }
            if (meaning is null) bits.Add($"{parts[i]} = not a {PartNames[slot]} code in the guide");
            else { bits.Add($"{parts[i]} = {meaning} (OK)"); if (i >= 2) meanings.Add(meaning); }
        }
        return (string.Join(", ", bits), meanings);
    }

    private sealed class Candidate
    {
        public required string Layer { get; init; }
        public int Score { get; init; }
        public int Spelling { get; init; }
        public List<string> Matched { get; init; } = [];
    }

    private List<Candidate> Rank(string layer, List<string> meanings, List<(string Type, int Count)> types)
    {
        var parts = layer.Split('-');
        if (parts.Length < 2) return [];
        // What we know about the layer: the object types on it and the meaning of its known minor codes.
        var wanted = new Dictionary<string, string>(); // stem -> what it came from
        foreach (var (type, _) in types)
            foreach (var w in TypeWords(type)) wanted[Stem(w)] = Words(type);
        foreach (var m in meanings)
            foreach (var w in Regex.Split(m, @"[^A-Za-z]+").Where(w => w.Length >= 4)) { var k = Stem(w); if (!wanted.ContainsKey(k)) wanted[k] = m.ToLowerInvariant(); }

        return _approved.Where(a => SameGroup(a, parts) && !a.Equals(layer, StringComparison.OrdinalIgnoreCase))
            .Select(a =>
            {
                var text = Desc(a) + " " + string.Join(" ", Decode(a).Meanings);
                var stems = Regex.Split(text, @"[^A-Za-z]+").Where(w => w.Length >= 4).Select(Stem).ToHashSet();
                var matched = wanted.Where(kv => stems.Contains(kv.Key)).Select(kv => kv.Value).Distinct().ToList();
                return new Candidate { Layer = a, Score = matched.Count, Matched = matched, Spelling = Distance(layer.ToUpperInvariant(), a.ToUpperInvariant()) };
            })
            .OrderByDescending(c => c.Score).ThenBy(c => c.Spelling).ThenBy(c => c.Layer, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Words that describe an object type, for matching layer descriptions.</summary>
    internal static IEnumerable<string> TypeWords(string type)
    {
        var t = type.ToLowerInvariant();
        var words = Regex.Split(Words(type), " ").Where(w => w.Length >= 4).ToList();
        if (t.Contains("subassembly") || t.Contains("assembly")) words.AddRange(["assembly", "subassemblies"]);
        if (t.Contains("surface") || t.Contains("tin")) words.AddRange(["surface", "contour"]);
        if (t.Contains("profileview")) words.AddRange(["profile", "view", "grid"]);
        if (t.Contains("text") || t.Contains("label")) words.AddRange(["text", "annotation", "label"]);
        if (t.Contains("dimension")) words.AddRange(["dimension"]);
        if (t.Contains("hatch")) words.AddRange(["hatch", "pattern"]);
        if (t.Contains("viewframe")) words.AddRange(["view", "frame"]);
        if (t.Contains("matchline")) words.AddRange(["match"]);
        if (t.Contains("featureline")) words.AddRange(["feature"]);
        if (t.Contains("pipe")) words.AddRange(["pipe", "piping"]);
        if (t.Contains("structure")) words.AddRange(["structure", "manhole", "chamber"]);
        if (t.Contains("table")) words.AddRange(["table"]);
        if (t.Contains("sample")) words.AddRange(["sample"]);
        if (t.Contains("section")) words.AddRange(["section"]);
        // Plain linework and block inserts say nothing about what a layer is for.
        return words.Where(w => w is not "line" and not "lines" and not "polyline" and not "block" and not "reference");
    }

    /// <summary>"Subassembly 12, Line 2" from "Subassembly:12;Line:2".</summary>
    private static List<(string Type, int Count)> ParseTypes(string? s) =>
        string.IsNullOrWhiteSpace(s) ? []
        : s!.Split(';').Select(p => p.Split(':')).Where(p => p.Length == 2 && int.TryParse(p[1], out _))
            .Select(p => (p[0].Trim(), int.Parse(p[1]))).OrderByDescending(p => p.Item2).ToList();

    private static string Stem(string w)
    {
        w = w.ToLowerInvariant();
        if (w.StartsWith("sub") && w.Length > 6) w = w.Substring(3);
        return w.Length > 5 ? w.Substring(0, 5) : w;
    }

    private static string Words(string s) => Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ").ToLowerInvariant();

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
