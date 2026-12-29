using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Engine;

/// <summary>
/// Civil 3D object names against the project's object naming convention ("naming.civil3d" in the project profile), and for each
/// wrong name a COMPLETE new name. The type comes from the object itself. The discipline is decided first, by the first clear clue:
/// its own name, its alignment, the model's discipline (MIDP or file name), the networks of the model. The function is then only
/// taken from the codes of that discipline. When nothing says it there is no guess: the team gets the complete names to pick from.
/// No name is suggested twice in a model. What is our reading and not in the convention is said in <see cref="NameAdvice.Confirm"/>.
/// </summary>
public sealed class CivilNameAdvisor
{
    public sealed class NameAdvice
    {
        /// <summary>What is wrong, one line each. Empty: the name is right (or only listed for the team).</summary>
        public List<string> Problems { get; } = [];
        /// <summary>Not wrong by the letter, but the convention has no such combination: the team decides.</summary>
        public string? Review { get; set; }
        /// <summary>The complete new name; null when nothing says the discipline or the function (see <see cref="Options"/>).</summary>
        public string? Suggested { get; set; }
        /// <summary>Complete names for the team to pick from, when no single one can be suggested.</summary>
        public List<string> Options { get; } = [];
        /// <summary>Where each part of the suggested name comes from.</summary>
        public string? From { get; set; }
        /// <summary>
        /// A direct question to the team, only where a part of the name cannot be known ("Is this alignment proposed or
        /// existing?") or the clues do not agree; null when nothing is open.
        /// </summary>
        public string? Confirm { get; set; }
        /// <summary>Why the name is to be changed, one short line per wrong part: what to use, instead of what, and why.</summary>
        public List<string> Reasons { get; } = [];
        public bool Ok => Problems.Count == 0 && Review is null;
    }

    /// <param name="Say">Why this code is the one for the matched text, when that is agreed ("the code agreed for electrical distribution").</param>
    /// <param name="Confirm">The same, when it is a reading of ours that the convention does not state.</param>
    private sealed record Reading(Regex Match, string? Code, string? Status, string? Confirm, bool FreeNumber, string? Say = null);

    /// <summary>A name read part by part. Parts that are not there are null.</summary>
    private sealed class Parts
    {
        public string? Org, Disc, Type, Status, Func, Loc, Number, End;
        /// <summary>The name is built the way of the convention, right or wrong; false: a free or default name.</summary>
        public bool Built;
        public bool Exact;
    }

    private sealed class Item
    {
        public required SnapshotElement E { get; init; }
        public required string Name { get; init; }
        public required Parts P { get; init; }
        public required NameAdvice A { get; init; }
        /// <summary>The name after the fix: the suggestion, or the name itself when it stays.</summary>
        public string? Final;
        public Parts? FinalParts;
        /// <summary>
        /// A profile cut from a surface that still has the name Civil 3D gives it: the surface's name and "Surface (n)".
        /// The codes in it are the surface's, not the profile's, so nothing is taken from them.
        /// </summary>
        public bool Borrowed;
    }

    private static bool BorrowedName(SnapshotElement e) => e.Kind == "Profile"
        && Regex.IsMatch(e.Name ?? "", @"\S.*\bSurface \(\d+\)\s*$", RegexOptions.IgnoreCase)
        && (string.Equals(e.Get("ProfileType"), "EG", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(e.Name ?? "", @"[_ -]SU[_ -]", RegexOptions.IgnoreCase));

    private static readonly Regex Shape = new(
        @"^(?<org>[A-Z]{2,4})[_-](?<disc>[A-Z]{3})[_-](?<type>S-C|[A-Z]{1,3})[_-](?<status>EX|PR)(?:[_-](?<func>.+?))?[_-](?<loc>\d[A-Z]\d?)(?:(?![A-Za-z0-9])[_ -]?(?<rest>.*))?$", RegexOptions.IgnoreCase);
    private static readonly Regex Right = new(
        @"^(?<org>[A-Z]+)_(?<disc>[A-Z]+)_(?<type>[A-Z]+(?:-[A-Z]+)?)_(?<status>EX|PR)_(?<func>[A-Za-z0-9]+(?:-[A-Za-z0-9]+)?)_(?<loc>[0-9][A-Z][0-9]?)_(?<num>[0-9]{3})$");

    private readonly string _source, _org, _proposedNote, _acceptedNote;
    private readonly List<string> _locations;
    private readonly Dictionary<string, List<string>> _typesByKind = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _typeNames = new(StringComparer.Ordinal);
    /// <summary>"DRA|M" -> function codes, in the convention, accepted by the project, or proposed by us.</summary>
    private readonly Dictionary<string, List<string>> _listed = new(StringComparer.Ordinal), _accepted = new(StringComparer.Ordinal), _proposed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _functions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Reading> _readings, _surfaceWords, _words, _endings;
    private readonly Dictionary<string, string> _byLayer = new(StringComparer.OrdinalIgnoreCase), _discOf = new(StringComparer.Ordinal);
    private readonly List<(Regex Match, string Disc)> _disciplineWords;
    /// <summary>"UTI" -> "utilities", and per kind of object the words people write for its type ("ALMT" for an alignment).</summary>
    private readonly Dictionary<string, string> _disciplineNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Regex> _typeWords = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The full name of the convention, for the reports.</summary>
    public string Source => _source;

    public static CivilNameAdvisor? From(ProjectProfile profile) =>
        profile.Get("$profile.naming.civil3d") is JsonObject o ? new CivilNameAdvisor(o) : null;

    private CivilNameAdvisor(JsonObject o)
    {
        _source = o["source"]?.ToString() ?? "the object naming convention";
        _org = o["originator"]?.ToString() ?? "";
        _locations = Strings(o["locations"]);
        foreach (var kv in Obj(o["typesByKind"])) _typesByKind[kv.Key] = Strings(kv.Value);
        foreach (var kv in Obj(o["typeNames"])) _typeNames[kv.Key] = kv.Value?.ToString() ?? "";
        Combinations(o["combinations"], _listed);
        Combinations(o["accepted"], _accepted);
        Combinations(o["proposed"], _proposed);
        _proposedNote = (o["proposed"] as JsonObject)?["note"]?.ToString() ?? "The convention has no row for this combination.";
        foreach (var kv in Obj(o["disciplineNames"])) _disciplineNames[kv.Key] = kv.Value?.ToString() ?? "";
        foreach (var kv in Obj(o["typeWords"])) _typeWords[kv.Key] = new Regex("^(?:" + (kv.Value?.ToString() ?? "$^") + ")$", RegexOptions.IgnoreCase);
        _acceptedNote = (o["accepted"] as JsonObject)?["note"]?.ToString() ?? "This name is used in approved models.";
        foreach (var d in new[] { _listed, _accepted, _proposed }) foreach (var v in d.Values) _functions.UnionWith(v);
        _readings = Readings(o["readings"]);
        _surfaceWords = Readings((o["words"] as JsonObject)?["Surface"]);
        _words = Readings((o["words"] as JsonObject)?["*"]);
        _endings = Readings(o["endings"]);
        foreach (var kv in Obj(o["functionByLayer"])) _byLayer[kv.Key] = kv.Value?.ToString() ?? "";
        foreach (var kv in Obj(o["disciplineOfFunction"])) _discOf[kv.Key] = kv.Value?.ToString() ?? "";
        _disciplineWords = (o["disciplineWords"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(x => (new Regex(x["match"]?.ToString() ?? "$^", RegexOptions.IgnoreCase), x["discipline"]?.ToString() ?? "")).ToList();
    }

    private static JsonObject Obj(JsonNode? n) => n as JsonObject ?? new JsonObject();
    private static List<string> Strings(JsonNode? n) => n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList() : [];
    private static void Combinations(JsonNode? n, Dictionary<string, List<string>> into)
    {
        foreach (var disc in Obj(n)) if (disc.Value is JsonObject types) foreach (var t in types) into[disc.Key + "|" + t.Key] = Strings(t.Value);
    }
    private static List<Reading> Readings(JsonNode? n) => n is JsonArray a
        ? a.OfType<JsonObject>().Select(x => new Reading(new Regex(x["match"]?.ToString() ?? "$^", RegexOptions.IgnoreCase), x["code"]?.ToString(), x["status"]?.ToString(),
            x["confirm"]?.ToString(), x["freeNumber"]?.ToString() == "true", x["say"]?.ToString())).ToList() : [];

    /// <summary>The kinds the convention has a name for. Feature lines, sites, parcels and sample line groups have none, so they are not checked.</summary>
    public bool Covers(SnapshotElement e) => _typesByKind.ContainsKey(e.Kind);

    // ---------------- reading ----------------

    private Parts Read(string name)
    {
        var p = new Parts();
        if (Right.Match(name) is { Success: true } r )
        {
            p.Built = p.Exact = true;
            (p.Org, p.Disc, p.Type, p.Status, p.Func, p.Loc, p.Number) =
                (r.Groups["org"].Value, r.Groups["disc"].Value, r.Groups["type"].Value, r.Groups["status"].Value, r.Groups["func"].Value, r.Groups["loc"].Value, r.Groups["num"].Value);
            return p;
        }
        if (Shape.Match(name) is { Success: true } m)
        {
            string? G(string g) => m.Groups[g].Success && m.Groups[g].Value.Length > 0 ? m.Groups[g].Value : null;
            p.Built = true;
            (p.Org, p.Disc, p.Type, p.Status, p.Func, p.Loc) = (G("org")!.ToUpperInvariant(), G("disc")!.ToUpperInvariant(), G("type")!.ToUpperInvariant(), G("status")!.ToUpperInvariant(), G("func"), G("loc")!.ToUpperInvariant());
            var rest = G("rest") ?? "";
            if (Regex.Match(rest, @"^(\d{3})(?!\d)(.*)$") is { Success: true } n) { p.Number = n.Groups[1].Value; p.End = n.Groups[2].Value.Trim(' ', '_', '-') is { Length: > 0 } x ? x : null; }
            else p.End = rest.Trim(' ', '_', '-') is { Length: > 0 } x2 ? x2 : null;
            return p;
        }
        // A free name: only a number and clear words are taken from it.
        var clean = Regex.Replace(name, @"\d[A-Z]\d?(?![A-Za-z0-9])|\d+ ?KV", " ", RegexOptions.IgnoreCase);
        if (Regex.Match(clean, @"(?<!\d)(\d{3})(?!\d)") is { Success: true } three) p.Number = three.Groups[1].Value;
        return p;

    }

    private static string? Known(IEnumerable<string> codes, string? text) =>
        text is null ? null : codes.FirstOrDefault(c => c.Equals(text, StringComparison.OrdinalIgnoreCase));

    private string? In(Dictionary<string, List<string>> table, string disc, string type, string? func) =>
        table.TryGetValue(disc + "|" + type, out var l) ? Known(l, func) : null;

    /// <summary>The function as the convention writes it, when it may be used with this discipline and type (our proposals included).</summary>
    private string? Legal(string? disc, string type, string? func) => disc is null || func is null ? null
        : In(_listed, disc, type, func) ?? In(_accepted, disc, type, func) ?? In(_proposed, disc, type, func);

    private Reading? Of(List<Reading> list, string? text) => string.IsNullOrEmpty(text) ? null : list.FirstOrDefault(r => r.Match.IsMatch(text!));

    /// <summary>The service or function a text means: an exact code first, then the readings of the profile.</summary>
    private (string? Code, string? Confirm) Service(Parts p, string name)
    {
        var s = ServiceRead(p, name);
        return (s.Code, s.Confirm);
    }

    /// <summary>As <see cref="Service"/>, with the text in the name that says it ("MV") and why that code is the one for it.</summary>
    private static readonly Regex StatusQuestion = new(@"^Is this [a-z ]+ proposed or existing\? The name above takes it as proposed \(PR\)\.\s*", RegexOptions.Compiled);

    private (string? Code, string? Confirm, string? Text, string? Say) ServiceRead(Parts p, string name)
    {
        if (p.Built)
        {
            // "R-JCB_TRN_M_PR_R": the profile's own code with its alignment's name added; the function is the last part.
            var text = p.Func is null ? null : Regex.Match(p.Func, @"_(?:EX|PR)_([A-Za-z-]+)$") is { Success: true } added ? added.Groups[1].Value : p.Func;
            if (Known(_functions, text) is { } exact) return (exact, null, text, null);
            if (Of(_readings, p.Func) is { } r) return (r.Code, r.Confirm, r.Match.Match(p.Func!).Value, r.Say);
            return (null, null, null, null);
        }
        return Of(_readings, name) is { } w ? (w.Code, w.Confirm, w.Match.Match(name).Value, w.Say) : (null, null, null, null);
    }

    /// <summary>The type and function a name means, also when it breaks the convention ("IR-RW_TRAN", "TL_ETI", "EL-22KV").</summary>
    public (string? Type, string? Function) Meaning(string name)
    {
        var p = Read(name);
        return (p.Type, Service(p, name).Code);
    }

    private static bool IsNetwork(SnapshotElement e) => e.Kind is "PipeNetwork" or "PressureNetwork";

    private static string Said(string kind) => kind switch
    {
        "ProfileView" => "profile view", "PipeNetwork" => "pipe network", "PressureNetwork" => "pressure network", _ => kind.ToLowerInvariant(),
    };

    /// <summary>The section in the file name (P2426-1A1-...), when the convention knows it.</summary>
    private string? LocationOf(ModelSnapshot m) => Regex.Split(m.FileName ?? "", "[-_ ]").FirstOrDefault(_locations.Contains);

    // ---------------- judging ----------------

    private void Judge(Item it, string? fileLocation)
    {
        var (p, a, e) = (it.P, it.A, it.E);
        var types = _typesByKind[e.Kind];
        if (!p.Built)
        {
            a.Problems.Add(it.Name.Length == 0 ? "The name is empty." : $"'{it.Name}' is a default or free name, not built with the codes of {_source}.");
            return;
        }
        if (_org.Length > 0 && p.Org != _org) a.Problems.Add($"The company code is '{p.Org}' and should be {_org}.");
        bool discKnown = _listed.Keys.Any(k => k.StartsWith(p.Disc + "|", StringComparison.Ordinal));
        if (!discKnown) a.Problems.Add($"'{p.Disc}' is not a discipline code ({string.Join(", ", _listed.Keys.Select(k => k.Split('|')[0]).Distinct())}).");
        bool typeRight = types.Contains(p.Type!);
        if (!typeRight)
            a.Problems.Add(_typeNames.TryGetValue(p.Type!, out var other)
                ? $"The type code '{p.Type}' is for a {other}, but this object is {An(Said(e.Kind))} ({types[0]})."
                : $"'{p.Type}' is not a type code. This object is {An(Said(e.Kind))}, so the code is {types[0]}.");
        // A volume surface may carry its own function text ("Xxx=Volume Surface" in the convention).
        bool ownText = typeRight && p.Type == "SU" && (e.Category ?? "").IndexOf("Volume", StringComparison.OrdinalIgnoreCase) >= 0;
        if (p.Func is null) a.Problems.Add("The function code is missing.");
        else if (Known(_functions, p.Func) is null && !ownText && !(typeRight && p.Type == "SU" && Regex.IsMatch(p.Func, "^[A-Za-z0-9-]{1,12}$")))
            a.Problems.Add($"'{p.Func}' is not a function code.");
        else if (discKnown && typeRight && !ownText && Legal(p.Disc, p.Type!, p.Func) is null)
            a.Review = Known(_functions, p.Func) is null
                ? $"'{p.Func}' is not a function code. {_source} allows own text only for volume and reference surfaces."
                : $"{_source} does not list {p.Disc} with type {p.Type} and function {p.Func}.";
        if (typeRight && p.Type == "S-C" && p.Status == "EX") a.Review ??= $"{_source} lists corridor surfaces as proposed (PR) only.";
        if (!_locations.Contains(p.Loc!)) a.Problems.Add($"'{p.Loc}' is not a location code ({string.Join(", ", _locations)}).");
        else if (fileLocation is not null && p.Loc != fileLocation) a.Problems.Add($"The location is {p.Loc}, but the file is for {fileLocation}.");
        if (p.Number is null) a.Problems.Add("The three-digit number is missing.");
        if (p.End is not null) a.Problems.Add($"There is text after the number: '{p.End}'.");
        if (!p.Exact && a.Problems.Count == 0) a.Problems.Add("The parts are not joined with '_' in capital letters.");
        if (a.Problems.Count > 0) a.Review = null;
    }

    private static string An(string what) => (what[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + what;

    // ---------------- building ----------------

    /// <summary>Judges every object name of the model and builds the full new names. Keyed by element id and name.</summary>
    /// <param name="about">What the MIDP and the file name say about the model; null: not known.</param>
    public Dictionary<SnapshotElement, NameAdvice> Check(ModelSnapshot model, ModelDiscipline? about = null)
    {
        about ??= new ModelDiscipline();
        var loc = LocationOf(model);
        var items = model.Elements.Where(Covers).Select(e => new Item { E = e, Name = e.Name ?? "", P = BorrowedName(e) ? new Parts() : Read(e.Name ?? ""), A = new NameAdvice(), Borrowed = BorrowedName(e) }).ToList();
        foreach (var it in items) Judge(it, loc);

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The same right name on two objects: the first keeps it (a pipe network or encasement before a pressure network).
        foreach (var it in items.Where(i => i.A.Problems.Count == 0))
        {
            if (used.Add(it.Name)) { it.Final = it.Name; it.FinalParts = it.P; continue; }
            var first = items.First(i => i.Final is not null && i.Final.Equals(it.Name, StringComparison.OrdinalIgnoreCase));
            it.A.Problems.Add($"The same name is already used by another {Said(first.E.Kind)} in this model.");
            it.A.Review = null;
        }

        var nets = items.Where(i => IsNetwork(i.E)).ToList();
        var main = MainNetwork(nets, model);
        var locFrom = "the file name";
        if (loc is null) (loc, locFrom) = (items.Where(i => i.P.Loc is not null && _locations.Contains(i.P.Loc)).GroupBy(i => i.P.Loc!).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key, "the other names in this model");

        // Alignments first (profiles take their number), the numbers written in names next, free names last.
        int Order(Item i) => i.E.Kind == "Alignment" ? 0 : Of(_endings, Ending(i))?.FreeNumber == true ? 3 : i.E.Kind == "Surface" && !i.P.Built ? 2 : 1;
        foreach (var it in items.Where(i => i.A.Problems.Count > 0).OrderBy(Order).ToList())
            Build(it, items, main, loc, locFrom, used, model, about);

        // "Proposed or existing?" is the same question for every name of the model that does not say it: asked once, on the first.
        var ask = items.Where(i => i.A.Confirm is { } c && StatusQuestion.IsMatch(c)).ToList();
        for (int k = 0; ask.Count > 1 && k < ask.Count; k++)
        {
            string rest = StatusQuestion.Replace(ask[k].A.Confirm!, "").Trim();
            ask[k].A.Confirm = k == 0
                ? $"Are the objects of this model proposed or existing? The new names take them as proposed (PR). This is asked once, for the {ask.Count} names of this model that do not say it." + (rest.Length > 0 ? " " + rest : "")
                : rest.Length > 0 ? rest : null;
        }
        return items.ToDictionary(i => i.E, i => i.A);
    }

    private static string Ending(Item i) => i.P.Built ? i.P.End ?? "" : i.E.Kind is "Profile" or "ProfileView" ? i.Name.Trim() : "";

    /// <summary>The service most networks of the model carry, its discipline, and a network to name as the source.</summary>
    private (string Disc, string Func, string Network, string? Confirm)? MainNetwork(List<Item> nets, ModelSnapshot model)
    {
        var read = nets.Select(n =>
        {
            var (code, confirm) = Service(n.P, n.Name);
            var disc = n.P.Built && code is not null && Legal(n.P.Disc, "N", code) is not null ? n.P.Disc! : DiscOf(code);
            return (Item: n, Code: code, Disc: disc, Confirm: confirm);
        }).Where(x => x.Code is not null && Legal(x.Disc, "N", x.Code) is not null).ToList();
        if (read.Count == 0)
        {
            foreach (var n in nets) if (ByLayer(n, model) is { } c) return (DiscOf(c), c, n.Name, $"the service {c} is read from the layers of the parts.");
            return null;
        }
        var top = read.GroupBy(x => x.Code!).OrderByDescending(g => g.Count()).First().ToList();
        var best = top.FirstOrDefault(x => x.Item.A.Problems.Count == 0) is { Item: not null } right ? right : top[0];
        return (best.Disc, best.Code!, best.Item.Name, best.Confirm);
    }

    private string DiscOf(string? func) => func is not null && _discOf.TryGetValue(func, out var d) ? d : "UTI";

    private string? ByLayer(Item net, ModelSnapshot model)
    {
        var groups = model.Elements.Where(e => e.Get("NetworkName") == net.Name).Select(e => e.Get("Layer")?.Split('-')).Where(l => l is { Length: > 1 })
            .Select(l => _byLayer.TryGetValue(l![1], out var c) ? c : null).Where(c => c is not null).GroupBy(c => c!).OrderByDescending(g => g.Count()).FirstOrDefault();
        return groups?.Key;
    }

    private void Build(Item it, List<Item> items, (string Disc, string Func, string Network, string? Confirm)? main, string? loc, string locFrom, HashSet<string> used, ModelSnapshot model, ModelDiscipline about)
    {
        var (e, p, a) = (it.E, it.P, it.A);
        var types = _typesByKind[e.Kind];
        var from = new List<string>();
        var confirm = new List<string>();

        // Type: the object itself. A written type is kept when it fits the object.
        var type = p.Type is not null && types.Contains(p.Type) ? p.Type : IsNetwork(e) && Regex.IsMatch(it.Name, "ENCASE|SLEEVE", RegexOptions.IgnoreCase) ? "EN" : types[0];
        // The second of two networks with one name: the pressure one is the service pipe, the other its encasement.
        if (a.Problems.Any(x => x.StartsWith("The same name", StringComparison.Ordinal)) && e.Kind == "PressureNetwork" && type == "EN") type = "N";
        from.Add(type == types[0] ? $"type {type}: the object is {An(Said(e.Kind))}" : $"type {type} ({(_typeNames.TryGetValue(type, out var tn) ? tn : type)}): written in the name");

        var parentName = e.Get("AlignmentName");
        var parent = string.IsNullOrEmpty(parentName) ? null : items.FirstOrDefault(i => i.E.Kind == "Alignment" && i.E.Id == (e.Get("AlignmentId") ?? i.E.Id) && i.Name == parentName);
        var ending = e.Kind is "Profile" or "ProfileView" ? Of(_endings, Ending(it)) : null;
        var words = Of(e.Kind == "Surface" ? _surfaceWords : _words, p.Built ? null : it.Name);
        bool saysExisting = Regex.IsMatch(it.Name, @"EXISTING|(?<![A-Z])EX(?![A-Z])", RegexOptions.IgnoreCase);
        bool saysProposed = Regex.IsMatch(it.Name, @"PROPOSED|(?<![A-Z])PR(?![A-Z])", RegexOptions.IgnoreCase);
        var status = p.Status ?? ending?.Status ?? words?.Status ?? (saysExisting ? "EX" : "PR");
        if (ending?.Status is { } es) status = es;
        // Where the status comes from; null: nothing says it, and proposed is only assumed.
        string? statusFrom = ending?.Status is not null ? $"the ending '{Tail(it)}'" : p.Status is not null || (!p.Built && (saysExisting || saysProposed)) ? "the name" : words?.Status is not null ? "the words in the name" : null;
        var read = ServiceRead(p, it.Name);
        string? funcWhy = null, funcNote = null;
        var notes = new List<string>();

        var (own, ownNote) = Service(p, it.Name);
        if (IsNetwork(e) && own is null && ByLayer(it, model) is { } bl) (own, ownNote) = (bl, $"the service {bl} is read from the layers of its parts.");
        var ownFrom = own is not null && Service(p, it.Name).Code is null ? "the layers of its parts" : "written in the name";
        var pd = parent?.FinalParts?.Disc;
        var pf = parent?.FinalParts?.Func;
        bool fromSurface = it.Borrowed || (e.Kind == "Profile" && string.Equals(e.Get("ProfileType"), "EG", StringComparison.OrdinalIgnoreCase));

        // 1. The discipline: the first clear clue wins (agreed 2026-12-24).
        var clues = new List<(string Disc, string Why, bool Sure)>();
        var written = Known(DisciplineCodes, p.Disc) ?? (p.Built || it.Borrowed ? null : DisciplineCodes.FirstOrDefault(d => Regex.IsMatch(it.Name, $"(?<![A-Z]){d}(?![A-Z])")));
        if (written is not null) clues.Add((written, "written in the name", true));
        if (e.Kind is "Profile" or "ProfileView" && pd is not null) clues.Add((pd, $"its alignment {parent!.Name}", true));
        foreach (var (d, why) in about.Clues) clues.Add((d, why, false));
        if (clues.Count == 0 && main is { } net) clues.Add((net.Disc, $"the network {net.Network} in this model", false));
        // A network follows the service it carries, and the convention has no networks under TRN.
        if (IsNetwork(e))
        {
            if (own is not null && (clues.Count == 0 || Legal(clues[0].Disc, type, own) is null)) clues.Insert(0, (DiscOf(own), $"the service {own} ({ownFrom})", true));
            clues.RemoveAll(c => !HasCodes(c.Disc, type));
        }
        // Words that go with one discipline only ("ramp") say it when nothing else does.
        var hint = p.Built ? null : _disciplineWords.Where(w => w.Match.IsMatch(it.Name)).Select(w => w.Disc).FirstOrDefault();
        // The same code can mean another thing in another discipline (RW is railways under TRN only).
        if (hint is not null && words?.Code is not null && Legal(hint, type, words.Code) is null) words = null;
        var spoken = own ?? words?.Code;
        var spokenDiscs = spoken is null ? [] : DisciplineCodes.Where(d => Legal(d, type, spoken) is not null).ToList();
        if (hint is not null && spokenDiscs.Contains(hint)) spokenDiscs = [hint];
        if (clues.Count == 0 && spokenDiscs.Count == 1) clues.Add((spokenDiscs[0], $"{spoken} in the name goes with {spokenDiscs[0]} only", true));

        var place = loc ?? (p.Loc is not null && _locations.Contains(p.Loc) ? p.Loc : _locations[0]);
        if (loc is null && place != p.Loc) confirm.Add($"the file name does not say the location; {place} is a guess.");

        var disc = clues.Count > 0 ? clues[0].Disc : null;
        if (disc is null)
        {
            Ask(IsNetwork(e) ? $"nothing says which service this {Said(e.Kind)} carries."
                    : hint is not null ? $"only the words in the name point to {hint}; the MIDP, the file name and the networks do not say the discipline." : "nothing in the name, the MIDP, the file name or the networks says the discipline.",
                spokenDiscs.Count > 0 ? spokenDiscs.Select(d => (d, spoken!)) : IsNetwork(e) ? AllCodes(type, "UTI", "DRA")
                    : hint is not null && General(hint) is { } gc ? [(hint, gc)] : []);
            return;
        }
        from.Add($"{disc}: {clues[0].Why}");
        foreach (var c in clues.Skip(1).Where(c => c.Disc != disc).Take(1)) confirm.Add($"the clues do not agree: {Says(clues[0].Why)} {disc}, but {Says(c.Why)} {c.Disc}.");
        if (!HasCodes(disc, type))
        {
            Ask($"{_source} has no {disc} code for {An(Said(e.Kind))}.", spokenDiscs.Select(d => (d, spoken!)));
            return;
        }
        if (!clues[0].Sure && !IsNetwork(e))
        {
            // The words of a free name go with another discipline than the model: both are shown, the team decides.
            if (spoken is not null && Legal(disc, type, spoken) is null && spokenDiscs.Count > 0)
            {
                Ask($"the clues do not agree: {Says(clues[0].Why)} {disc}, but the name says {spoken}, which goes with {string.Join(" or ", spokenDiscs)}.",
                    spokenDiscs.Select(d => (d, spoken!)).Concat(General(disc) is { } g ? [(disc, g)] : AllCodes(type, disc)));
                return;
            }
            if (hint is not null && hint != disc)
                confirm.Add($"the clues do not agree: {Says(clues[0].Why)} {disc}, the words in the name point to {hint}.");
        }
        if (disc == "DRA" && !clues[0].Sure && main is { Func: not "SW" } carried) confirm.Add($"the clues do not agree: {Says(clues[0].Why)} {disc}, but the network {carried.Network} carries {carried.Func}.");

        // 2. The function: only from the codes of that discipline.
        string? func = null;
        void Take(string? f, string why, string? toConfirm = null)
        {
            if (func is not null || Legal(disc, type, f) is not { } code) return;
            func = code;
            funcWhy = why;
            from.Add($"{code}: {why}");
            // What a reading of ours says about the code is part of the reason, not a question to the team.
            if (toConfirm is not null) { funcNote = toConfirm; notes.Add(toConfirm); }
        }
        Take(ending?.Code, $"the ending '{Tail(it)}'", ending?.Confirm);
        if (func is null && ending is null && fromSurface && !p.Built)
        {
            Take("EGL", "it is cut from a surface, so it is existing ground");
            if (func is not null) { status = "EX"; statusFrom = "the profile is cut from a surface"; }
        }
        Take(own, ownFrom, ownNote);
        if (own is not null && Legal(disc, type, own) is null) confirm.Add($"the name says {own}, which does not go with {disc}.");
        Take(words?.Code, "the words in the name", $"the function {words?.Code} is read from the words in the name.");
        if (pd == disc) Take(pf, $"its alignment {parent!.Name}");
        if (main is { } mn)
        {
            var several = items.Where(i => IsNetwork(i.E)).Select(i => Service(i.P, i.Name).Code).Where(c => c is not null).Distinct().ToList();
            Take(mn.Func, $"the network {mn.Network} in this model", several.Count > 1 ? $"the model has networks for {string.Join(", ", several)}; {mn.Func} is the most common." : mn.Confirm);
        }
        if (disc == "UTI") Take(about.Service, about.ServiceWhy);
        if (func is null && e.Kind != "Surface")
        {
            var s = items.Where(i => i != it && i.E.Kind == e.Kind && i.P.Built && i.P.Status == status && i.P.Disc == disc && Legal(disc, type, i.P.Func) is not null)
                .GroupBy(i => Legal(disc, type, i.P.Func)!).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            Take(s, $"the other {Said(e.Kind)}s in this model", $"the name does not say what this {Said(e.Kind)} is; {s} is a guess from the others in this model.");
        }
        Take(OnlyCode(disc), "storm water is the only drainage service");
        if (disc == "TRN" && e.Kind != "Surface") Take("R", "roads", $"nothing says which kind of road this {Said(e.Kind)} belongs to; R (roads) is the general code.");
        if (func is null)
        {
            Ask($"nothing says which function this {Said(e.Kind)} has.", AllCodes(type, disc));
            return;
        }
        if (func is not null && ending is { Code: null, Confirm: { } note } && !notes.Contains(note)) notes.Add(note);
        bool listed = In(_listed, disc, type, func) is not null, accepted = In(_accepted, disc, type, func) is not null;
        if (!listed && accepted) from.Add($"{disc} with {func}: {_acceptedNote}");

        from.Add(loc is not null ? $"{place}: {locFrom}" : place == p.Loc ? $"{place}: written in the name" : $"{place}: a guess");
        var (name, number, numberFrom) = Numbered(disc, func!);
        from.Add($"{number}: {numberFrom}");
        it.Final = a.Suggested = name;
        it.FinalParts = Read(name);
        a.From = string.Join("; ", from);
        if (statusFrom is null) confirm.Insert(0, $"is this {Said(e.Kind)} proposed or existing? The name above takes it as proposed (PR).");
        if (confirm.Count > 0) a.Confirm = string.Join(" ", confirm.Distinct().Select(Sentence));
        a.Reasons.AddRange(Reasons(disc, func!, number, numberFrom));

        // One short line per part of the name that changes: what to use, instead of what, and why.
        List<string> Reasons(string d, string f, string no, string noFrom)
        {
            var r = new List<string>();
            var tokens = Regex.Split(it.Name.Trim(), @"[_\-\s]+").Where(t => t.Length > 0).ToList();
            bool Has(string code) => code.Length > 0 && tokens.Any(t => t.Equals(code, StringComparison.OrdinalIgnoreCase));
            string dName = _disciplineNames.TryGetValue(d, out var dn) ? dn : "";
            string tName = _typeNames.TryGetValue(type, out var tyn) ? tyn : Said(e.Kind);
            string sName = status == "EX" ? "existing" : "proposed";
            // Where the discipline comes from, said only when the name itself does not say it.
            string dFrom = clues[0].Why == "written in the name" ? "" : $" ({Short(clues[0].Why)})";
            string fWhy = funcWhy is null or "written in the name" ? "" : funcWhy == "roads" ? ", the general code for roads" : $" ({Short(funcWhy)})";
            bool fromEnding = funcWhy?.StartsWith("the ending", StringComparison.Ordinal) == true;
            // Only small letters instead of capitals: one line says it.
            bool onlyCase = p.Built && !p.Exact && it.Name != it.Name.ToUpperInvariant() && Read(it.Name.ToUpperInvariant()).Exact;
            if (onlyCase) r.Add("Write the name in capital letters.");
            if (a.Problems.Any(x => x.StartsWith("The same name", StringComparison.Ordinal))) r.Add($"Another {Said(e.Kind)} in this model already has this name.");

            // A name that is not made of codes at all: say how it is built, part by part.
            bool coded = !it.Borrowed && (p.Built || tokens.Count >= 3 && (Has(_org) || tokens.Any(t => _locations.Contains(t.ToUpperInvariant()))));
            if (!coded)
            {
                r.Add(it.Name.Length == 0 ? "The name is empty."
                    : it.Borrowed ? "It still has the name Civil 3D gives a profile cut from a surface: the name of the surface and 'Surface (n)'."
                    : "It is a default or free name, not built from the codes of the convention.");
                r.Add($"Use {d}{(dName.Length > 0 ? " for " + dName : "")}{dFrom}.");
                r.Add($"Use {type} for {An(tName)}.");
                r.Add(statusFrom is null ? "Add the status: PR for proposed, EX for existing." : $"Use {status} for {sName} ({statusFrom}).");
                r.Add(FunctionLine(null));
                r.Add($"Use the location {place} ({(loc is not null ? locFrom : "a guess")}) and the number {no} ({noFrom}).");
                AddNotes();
                return r;
            }

            // The separators: the function code may hold a hyphen of its own (EL-DIST, S-C).
            string bare = Regex.Replace(it.Name, "S-C|" + string.Join("|", _functions.Where(c => c.Contains('-')).OrderByDescending(c => c.Length).Select(Regex.Escape)), "x", RegexOptions.IgnoreCase);
            if (!p.Exact && bare.Contains('-')) r.Add("Separate the parts with underscores, not hyphens.");
            else if (!p.Exact && Regex.IsMatch(bare.Trim(), @"\s")) r.Add("Separate the parts with underscores, not spaces.");

            if (_org.Length > 0 && !(p.Built ? p.Org == _org : Has(_org))) r.Add(p.Built ? $"Use {_org} as the company code, not {p.Org}." : $"Start with the company code {_org}.");

            // Discipline: in a name that is not built the right way, the three letters after the company code.
            string? wrongDisc = p.Built ? (p.Disc != d ? p.Disc : null)
                : Has(d) ? null : tokens.Skip(Has(_org) ? tokens.FindIndex(t => t.Equals(_org, StringComparison.OrdinalIgnoreCase)) + 1 : 0).Take(1).FirstOrDefault(t => Regex.IsMatch(t, "^[A-Za-z]{3}$"));
            if (wrongDisc is not null) r.Add($"Use {d}{(dName.Length > 0 ? " for " + dName : "")}, not {wrongDisc.ToUpperInvariant()}{dFrom}.");
            else if (!p.Built && !Has(d)) r.Add($"Add the discipline {d}{(dName.Length > 0 ? " for " + dName : "")}{dFrom}.");

            // Type.
            if (p.Built)
            {
                if (p.Type != type) r.Add(_typeNames.TryGetValue(p.Type!, out var other) && !types.Contains(p.Type!) ? $"Use {type} for {An(tName)}, not {p.Type} ({p.Type} is for {An(other)})." : $"Use {type} for {An(tName)}, not {p.Type}.");
            }
            else if (!Has(type))
            {
                var word = _typeWords.TryGetValue(e.Kind, out var tw) ? tokens.FirstOrDefault(t => tw.IsMatch(t)) : null;
                r.Add(word is not null ? $"Use {type} for {An(tName)}, not {word.ToUpperInvariant()}." : $"Add the type {type} for {An(tName)}.");
            }

            // Status.
            if (p.Status is null && !Has("EX") && !Has("PR"))
                r.Add(statusFrom is null ? "Add the status: PR for proposed, EX for existing." : $"Add the status {status} for {sName} ({statusFrom}).");
            else if (p.Status is not null && p.Status != status) r.Add($"Use {status} for {sName}, not {p.Status} ({statusFrom ?? "the ending"}).");

            // Function.
            if (!(onlyCase && f.Equals(p.Func, StringComparison.OrdinalIgnoreCase)) && FunctionLine(p.Built ? p.Func : null) is { Length: > 0 } fl) r.Add(fl);

            // Location.
            if (p.Built)
            {
                if (p.Loc != place) r.Add(!_locations.Contains(p.Loc!) ? $"Use the location {place}, not {p.Loc}: {p.Loc} is not a location code ({locFrom})." : $"Use the location {place}, not {p.Loc} ({locFrom}).");
            }
            else
            {
                int at = tokens.FindIndex(t => t.Equals(place, StringComparison.OrdinalIgnoreCase));
                if (at < 0) r.Add($"Add the location {place} ({(loc is not null ? locFrom : "a guess")}).");
                else if (at != tokens.Count - 2 || !Regex.IsMatch(tokens[tokens.Count - 1], @"^\d{3}$")) r.Add($"Put the location {place} just before the number.");
            }

            // Number, and what stands after it.
            if (p.Number is null) r.Add($"Add a three-digit number at the end: {no} ({noFrom}).");
            else if (p.Number != no) r.Add($"Use the number {no}, not {p.Number} ({noFrom}).");
            if (p.End is not null && !fromEnding) r.Add($"Leave out the text after the number: '{p.End}'.");
            AddNotes();
            if (r.Count == 0) r.AddRange(a.Problems);
            return r;

            // The function: "Use EL-DIST for MV, the code agreed for electrical distribution."
            string FunctionLine(string? written)
            {
                bool fromName = funcWhy is "written in the name" or "the layers of its parts" && read.Code == f;
                if (funcWhy == "written in the name" && read.Code == f && read.Text is { Length: > 0 } text)
                {
                    if (text.Equals(f, StringComparison.Ordinal)) return "";
                    if (read.Say is { Length: > 0 } say) return $"Use {f} for {text.ToUpperInvariant()}, {say.TrimEnd('.')}.";
                    if (funcNote is not null) { notes.Remove(funcNote); return $"Use {f} for {text.ToUpperInvariant()}. {Sentence(funcNote)}"; }
                    return $"Write {text} as {f}, the way the convention spells it.";
                }
                _ = fromName;
                if (fromEnding)
                {
                    string said = funcNote is not null ? " " + Sentence(funcNote) : "";
                    if (funcNote is not null) notes.Remove(funcNote);
                    return $"Use the function {f} in place of '{Tail(it)}' after the number.{said}";
                }
                if (written is not null && Known(_functions, written) is null) return $"Use {f} as the function, not {written}{fWhy}.";
                if (written is not null && !written.Equals(f, StringComparison.OrdinalIgnoreCase)) return $"Use {f} as the function, not {written}: {written} does not go with {d}{fWhy}.";
                if (written is not null) return written == f ? "" : $"Write {written} as {f}, the way the convention spells it.";
                return $"Add the function {f}{fWhy}.";
            }

            // What the convention does not state is said as a fact, never as if the convention said it.
            void AddNotes()
            {
                foreach (var n in notes.Distinct().Where(n => !n.EndsWith("is read from the words in the name.", StringComparison.Ordinal) && !(funcWhy == "roads" && n == funcNote))) r.Add(Sentence(n));
                if (!listed && !accepted) r.Add(_proposedNote);
            }
        }

        // "the file name (EUT is 'Utilities' in the MIDP)" inside brackets of its own: no brackets in brackets.
        static string Short(string why)
        {
            why = why.Replace(" (", ", ").TrimEnd(')');
            return why.StartsWith("the ", StringComparison.Ordinal) || why.StartsWith("its ", StringComparison.Ordinal) ? "from " + why : why;
        }

        // Number: its own, else its alignment's, else a short number in the name, else the next free one.
        (string Name, string Number, string From) Numbered(string d, string f)
        {
            var prefix = $"{_org}_{d}_{type}_{status}_{f}_{place}_";
            string? want = null, why = null;
            if (ending?.FreeNumber == true) why = "the next free number";
            else if (e.Kind is "Profile" or "ProfileView" && parent?.FinalParts?.Number is { } pn) (want, why) = (pn, $"the number of its alignment {parent.Name}");
            else if (p.Number is not null && !(e.Kind == "Surface" && !p.Built)) (want, why) = (p.Number, "written in the name");
            else if (e.Kind != "Surface" && Regex.Match(it.Name, @"(?<!\d)(\d{1,2})\)?\s*$") is { Success: true } s && int.Parse(s.Groups[1].Value) > 0) (want, why) = (int.Parse(s.Groups[1].Value).ToString("000"), "written in the name");
            if (want is null || used.Contains(prefix + want))
            {
                var last = used.Where(u => u.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(u => int.TryParse(u.Substring(prefix.Length), out var n) ? n : 0).DefaultIfEmpty(0).Max();
                int next = last + 1;
                if (next > 999) { next = 1; while (used.Contains(prefix + next.ToString("000"))) next++; }
                why = want is null ? "the next free number" : $"the next free number, because {want} is already used";
                want = next.ToString("000");
            }
            used.Add(prefix + want);
            return (prefix + want, want, why!);
        }

        // The code used when only the discipline is known: storm water for drainage, roads for TRN.
        string? General(string d) => e.Kind == "Surface" ? null : Legal(d, type, d == "TRN" ? "R" : OnlyCode(d));

        static string Says(string why) => why == "written in the name" ? "the name says" : why + " says";

        // No guess: the reason, and complete names to pick from.
        void Ask(string why, IEnumerable<(string Disc, string Func)> choices)
        {
            var list = choices.Distinct().ToList();
            confirm.Add(why);
            if (list.Count is > 0 and <= 8)
            {
                a.Options.AddRange(list.Select(c => Numbered(c.Disc, c.Func).Name));
                confirm.Add(a.Options.Count == 1 ? $"the name that fits the words is {a.Options[0]}." : $"which of these names is it: {string.Join(", ", a.Options)}?");
            }
            else if (list.Count > 8)
            {
                a.Options.Add(Numbered(list[0].Disc, list[0].Func).Name);
                confirm.Add($"which function code is it: {string.Join(", ", list.Select(c => c.Func).Distinct())}? With {list[0].Func} the name is {a.Options[0]}.");
            }
            else confirm.Add("which discipline is it? Then the name can be built.");
            a.Reasons.Add(it.Name.Length == 0 ? "The name is empty." : p.Built ? "The name is not built the way of the convention." : "It is a default or free name, not built from the codes of the convention.");
            a.Reasons.Add("No single name is given, because one part of it cannot be known: " + why);
            a.From = string.Join("; ", from);
            a.Confirm = string.Join(" ", confirm.Distinct().Select(Sentence));
        }
    }

    private List<string> DisciplineCodes => _listed.Keys.Select(k => k.Split('|')[0]).Distinct().ToList();
    private bool HasCodes(string disc, string type) => new[] { _listed, _accepted, _proposed }.Any(t => t.TryGetValue(disc + "|" + type, out var l) && l.Count > 0);
    private IEnumerable<(string, string)> AllCodes(string type, params string[] discs) =>
        discs.SelectMany(d => new[] { _listed, _accepted, _proposed }.SelectMany(t => t.TryGetValue(d + "|" + type, out var l) ? l : []).Distinct().Select(f => (d, f)));
    /// <summary>The service of a discipline that has only one (drainage: storm water).</summary>
    private string? OnlyCode(string disc) => _discOf.Where(kv => kv.Value == disc).Select(kv => kv.Key).ToList() is { Count: 1 } one ? one[0] : null;

    private static string Tail(Item it) => Regex.Match(it.P.Built ? it.P.End ?? "" : it.Name, @"[A-Za-z]+\s*\d*$").Value;
    private static string Sentence(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);
}
