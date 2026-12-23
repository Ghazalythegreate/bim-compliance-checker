using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Engine;

/// <summary>
/// Civil 3D object names against the project's object naming convention ("naming.civil3d" in the project profile), and for each
/// wrong name a COMPLETE new name. The whole model is read together: the type comes from the object itself, the service from its
/// own name or the networks of the same model, the location from the file name and the number from its own name or its alignment.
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
        public string? Suggested { get; set; }
        /// <summary>Where each part of the suggested name comes from.</summary>
        public string? From { get; set; }
        /// <summary>What the team has to confirm about the suggested name; null when nothing.</summary>
        public string? Confirm { get; set; }
        public bool Ok => Problems.Count == 0 && Review is null;
    }

    private sealed record Reading(Regex Match, string? Code, string? Status, string? Confirm, bool FreeNumber);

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
    }

    private static readonly Regex Shape = new(
        @"^(?<org>[A-Z]{2,4})[_-](?<disc>[A-Z]{3})[_-](?<type>S-C|[A-Z]{1,3})[_-](?<status>EX|PR)(?:[_-](?<func>.+?))?[_-](?<loc>\d[A-Z]\d?)(?:(?![A-Za-z0-9])[_ -]?(?<rest>.*))?$", RegexOptions.IgnoreCase);
    private static readonly Regex Right = new(
        @"^(?<org>[A-Z]+)_(?<disc>[A-Z]+)_(?<type>[A-Z]+(?:-[A-Z]+)?)_(?<status>EX|PR)_(?<func>[A-Za-z0-9]+(?:-[A-Za-z0-9]+)?)_(?<loc>[0-9][A-Z][0-9]?)_(?<num>[0-9]{3})$");

    private readonly string _source, _org, _proposedNote;
    private readonly List<string> _locations;
    private readonly Dictionary<string, List<string>> _typesByKind = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _typeNames = new(StringComparer.Ordinal);
    /// <summary>"DRA|M" -> function codes, in the convention, accepted by the project, or proposed by us.</summary>
    private readonly Dictionary<string, List<string>> _listed = new(StringComparer.Ordinal), _accepted = new(StringComparer.Ordinal), _proposed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _functions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Reading> _readings, _surfaceWords, _words, _endings;
    private readonly Dictionary<string, string> _byLayer = new(StringComparer.OrdinalIgnoreCase), _discOf = new(StringComparer.Ordinal), _defaults = new(StringComparer.OrdinalIgnoreCase);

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
        _proposedNote = (o["proposed"] as JsonObject)?["note"]?.ToString() ?? "This name is our proposal.";
        foreach (var d in new[] { _listed, _accepted, _proposed }) foreach (var v in d.Values) _functions.UnionWith(v);
        _readings = Readings(o["readings"]);
        _surfaceWords = Readings((o["words"] as JsonObject)?["Surface"]);
        _words = Readings((o["words"] as JsonObject)?["*"]);
        _endings = Readings(o["endings"]);
        foreach (var kv in Obj(o["functionByLayer"])) _byLayer[kv.Key] = kv.Value?.ToString() ?? "";
        foreach (var kv in Obj(o["disciplineOfFunction"])) _discOf[kv.Key] = kv.Value?.ToString() ?? "";
        foreach (var kv in Obj(o["defaults"])) _defaults[kv.Key] = kv.Value?.ToString() ?? "";
    }

    private static JsonObject Obj(JsonNode? n) => n as JsonObject ?? new JsonObject();
    private static List<string> Strings(JsonNode? n) => n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList() : [];
    private static void Combinations(JsonNode? n, Dictionary<string, List<string>> into)
    {
        foreach (var disc in Obj(n)) if (disc.Value is JsonObject types) foreach (var t in types) into[disc.Key + "|" + t.Key] = Strings(t.Value);
    }
    private static List<Reading> Readings(JsonNode? n) => n is JsonArray a
        ? a.OfType<JsonObject>().Select(x => new Reading(new Regex(x["match"]?.ToString() ?? "$^", RegexOptions.IgnoreCase), x["code"]?.ToString(), x["status"]?.ToString(),
            x["confirm"]?.ToString(), x["freeNumber"]?.ToString() == "true")).ToList() : [];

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
        if (p.Built)
        {
            // "R-JCB_TRN_M_PR_R": the profile's own code with its alignment's name added; the function is the last part.
            var text = p.Func is null ? null : Regex.Match(p.Func, @"_(?:EX|PR)_([A-Za-z-]+)$") is { Success: true } added ? added.Groups[1].Value : p.Func;
            if (Known(_functions, text) is { } exact) return (exact, null);
            if (Of(_readings, p.Func) is { } r) return (r.Code, r.Confirm);
            return (null, null);
        }
        return Of(_readings, name) is { } w ? (w.Code, w.Confirm) : (null, null);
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
    public Dictionary<SnapshotElement, NameAdvice> Check(ModelSnapshot model)
    {
        var loc = LocationOf(model);
        var items = model.Elements.Where(Covers).Select(e => new Item { E = e, Name = e.Name ?? "", P = Read(e.Name ?? ""), A = new NameAdvice() }).ToList();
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
            Build(it, items, main, loc, locFrom, used, model);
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

    private void Build(Item it, List<Item> items, (string Disc, string Func, string Network, string? Confirm)? main, string? loc, string locFrom, HashSet<string> used, ModelSnapshot model)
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
        var status = p.Status ?? ending?.Status ?? words?.Status ?? (Regex.IsMatch(it.Name, @"EXISTING|(?<![A-Z])EX(?![A-Z])", RegexOptions.IgnoreCase) ? "EX" : "PR");
        if (ending?.Status is { } es) status = es;

        string? disc = null, func = null;
        bool Take(string? d, string? f, string why, string? toConfirm = null)
        {
            if (func is not null || Legal(d, type, f) is not { } code) return false;
            (disc, func) = (d, code);
            from.Add($"{d} and {code}: {why}");
            if (toConfirm is not null) confirm.Add(toConfirm);
            return true;
        }
        var (own, ownNote) = Service(p, it.Name);
        var pd = parent?.FinalParts?.Disc;
        var pf = parent?.FinalParts?.Func;
        bool fromSurface = e.Kind == "Profile" && string.Equals(e.Get("ProfileType"), "EG", StringComparison.OrdinalIgnoreCase);

        if (ending?.Code is { } ec)
            foreach (var d in new[] { pd, p.Disc, main?.Disc }) if (Take(d, ec, $"the ending '{Tail(it)}'", ending.Confirm)) break;
        if (func is null && ending is null && fromSurface && !p.Built)
        {
            foreach (var d in new[] { pd, main?.Disc })
                if (Take(d, "EGL", "the profile is taken from a surface", "the profile is cut from a surface, so it is read as existing ground (EGL).")) { status = "EX"; break; }
        }
        if (own is not null)
        {
            Take(p.Disc, own, "written in the name", ownNote);
            foreach (var d in new[] { pd, main?.Disc, DiscOf(own), "TRN", "UTI", "DRA" }) if (Take(d, own, "written in the name", ownNote)) break;
        }
        if (words?.Code is { } wc)
            foreach (var d in new[] { p.Disc, pd, main?.Disc, "TRN", "DRA" }) if (Take(d, wc, "the words in the name", $"the function {wc} is read from the words in the name.")) break;
        if (parent is not null)
        {
            Take(pd, pf, $"its alignment {parent.Name}");
            if (func is not null && ending?.Confirm is { } note && !confirm.Contains(note)) confirm.Add(note);
        }
        // An object that says it is a road object keeps that discipline; it never gets a pipe service.
        if (p.Disc == "TRN" && p.Built) { TakeSibling(); Default(); }
        if (e.Kind == "Surface") TakeSibling();
        if (IsNetwork(e) && func is null && ByLayer(it, model) is { } bl) Take(DiscOf(bl), bl, "the layers of its parts", $"the service {bl} is read from the layers of its parts.");
        if (main is { } mn)
        {
            Take(mn.Disc, mn.Func, $"the network {mn.Network} in this model", mn.Confirm);
            if (func is not null && ending?.Confirm is { } note && !confirm.Contains(note)) confirm.Add(note);
        }
        TakeSibling();
        Default();

        void TakeSibling()
        {
            if (func is not null) return;
            var s = items.Where(i => i != it && i.E.Kind == e.Kind && i.P.Built && i.P.Status == status && Legal(i.P.Disc, type, i.P.Func) is not null && (p.Disc is null || !p.Built || i.P.Disc == p.Disc))
                .GroupBy(i => i.P.Disc + "|" + Legal(i.P.Disc, type, i.P.Func)).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (s is null) return;
            var k = s.Key.Split('|');
            Take(k[0], k[1], $"the other {Said(e.Kind)}s in this model", $"the name does not say what this {Said(e.Kind)} is; {k[1]} is a guess from the others in this model.");
        }
        void Default()
        {
            if (func is not null) return;
            var d = (_defaults.TryGetValue(e.Kind, out var v) ? v : "TRN R").Split(' ');
            var why = $"nothing in the name or the model says what this {Said(e.Kind)} is; {d[1]} is a guess.";
            if (!Take(d[0], d[1], "a guess", why))
            {
                var any = _listed.Concat(_proposed).First(kv => kv.Key.EndsWith("|" + type, StringComparison.Ordinal));
                Take(any.Key.Split('|')[0], any.Value[0], "a guess", why);
            }
        }

        if (In(_listed, disc!, type, func) is null && In(_accepted, disc!, type, func) is null) confirm.Insert(0, _proposedNote);

        var place = loc ?? (p.Loc is not null && _locations.Contains(p.Loc) ? p.Loc : _locations[0]);
        from.Add(loc is not null ? $"{place}: {locFrom}" : place == p.Loc ? $"{place}: written in the name" : $"{place}: a guess");
        if (loc is null && place != p.Loc) confirm.Add($"the file name does not say the location; {place} is a guess.");

        // Number: its own, else its alignment's, else a short number in the name, else the next free one.
        var prefix = $"{_org}_{disc}_{type}_{status}_{func}_{place}_";
        string? want = null, numberFrom = null;
        if (ending?.FreeNumber == true) numberFrom = "the next free number";
        else if (e.Kind is "Profile" or "ProfileView" && parent?.FinalParts?.Number is { } pn) (want, numberFrom) = (pn, $"the number of its alignment {parent.Name}");
        else if (p.Number is not null && !(e.Kind == "Surface" && !p.Built)) (want, numberFrom) = (p.Number, "written in the name");
        else if (e.Kind != "Surface" && Regex.Match(it.Name, @"(?<!\d)(\d{1,2})\)?\s*$") is { Success: true } s && int.Parse(s.Groups[1].Value) > 0) (want, numberFrom) = (int.Parse(s.Groups[1].Value).ToString("000"), "written in the name");
        if (want is null || used.Contains(prefix + want))
        {
            var last = used.Where(u => u.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(u => int.TryParse(u.Substring(prefix.Length), out var n) ? n : 0).DefaultIfEmpty(0).Max();
            int next = last + 1;
            if (next > 999) { next = 1; while (used.Contains(prefix + next.ToString("000"))) next++; }
            numberFrom = want is null ? "the next free number" : $"the next free number, because {want} is already used";
            want = next.ToString("000");
        }
        from.Add($"{want}: {numberFrom}");
        used.Add(prefix + want);
        it.Final = a.Suggested = prefix + want;
        it.FinalParts = Read(it.Final);
        a.From = string.Join("; ", from);
        if (confirm.Count > 0) a.Confirm = string.Join(" ", confirm.Distinct().Select(Sentence));
    }

    private static string Tail(Item it) => Regex.Match(it.P.Built ? it.P.End ?? "" : it.Name, @"[A-Za-z]+\s*\d*$").Value;
    private static string Sentence(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);
}
