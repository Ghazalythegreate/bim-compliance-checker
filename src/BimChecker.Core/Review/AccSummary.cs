using System.Text;
using System.Text.RegularExpressions;
using BimChecker.Core.Engine;
using BimChecker.Core.Fixes;
using BimChecker.Core.Reference;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Review;

/// <summary>
/// The model's review summary for an ACC review: always four parts (splash screen, model, graphical, non-graphical), one
/// sentence per kind of finding with its count and one example, and an Excel with every finding for the team.
/// No title block: that belongs to the drawings (Ghazaly, 2026-12-23). Little on layers: one sentence, the rest in the Excel.
/// </summary>
public sealed class AccSummary
{
    public sealed class Line
    {
        /// <summary>Row name on the Summary sheet.</summary>
        public required string Check { get; init; }
        public string Text { get; init; } = "";
        public string Checked { get; init; } = "";
        public string Found { get; init; } = "";
        public string Example { get; init; } = "";
        public string Sheet { get; init; } = "";
        /// <summary>The rule behind the line, when it is one rule.</summary>
        public string? Rule { get; init; }
    }

    public sealed class Part
    {
        public required string Name { get; init; }
        public required string Tool { get; init; }
        public bool Ran { get; init; }
        public List<Line> Lines { get; } = [];
        /// <summary>What is said when there are no lines: "no issues found." or "not checked (why)."</summary>
        public string Otherwise { get; set; } = "";
        /// <summary>Checks that could not run, for the Excel.</summary>
        public List<(string Check, string Why)> NotChecked { get; } = [];
    }

    public static readonly IReadOnlyList<(string Tool, string Name)> Parts4 =
        [("splash", "Splash screen"), ("model", "Model"), ("graphical", "Graphical"), ("nongraphical", "Non-graphical")];

    public string Model { get; private set; } = "";
    public string? Stage { get; private set; }
    /// <summary>"Splash screen says DCP3, MIDP says DCP1. ..." when the two differ; first in the text, the Excel and the lines.</summary>
    public string? StageWarning { get; private set; }
    /// <summary>Said when the register lists the model more than once with different stages.</summary>
    public string? StageNote { get; private set; }
    public DateTime CheckedAt { get; private set; }
    public List<Part> Parts { get; } = [];
    /// <summary>Rows for the Summary sheet from a check that is not one of the four parts (the NWC and IFC exports).</summary>
    public List<(string Check, string Checked, string Found, string Example, string Sheet)> MoreSummary { get; } = [];
    private readonly Dictionary<string, CheckReport> _reports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The kinds of comment line (see <see cref="LineKeys"/>) whose check could not run on this model, with the reason. A
    /// comment of an earlier review that is not found again is "could not check", not "fixed", when its kind is here.
    /// "Part: *" stands for a whole part.
    /// </summary>
    public Dictionary<string, string> NotCheckedKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The kinds of line a rule can give, and the rule itself ("Part: rule ID").</summary>
    private static IEnumerable<string> KeysOf(string part, string tool, Rule rule)
    {
        yield return RuleKey(part, rule.Id);
        switch (tool)
        {
            case "splash":
                if (rule.Check is { Type: CheckTypes.FieldMatch, Property: null, Properties: null }) yield return LineKeys.Splash + ": not in the register";
                else { yield return LineKeys.Splash + ": wrong values"; yield return LineKeys.Splash + ": empty values"; }
                break;
            case "model":
                if (rule.Id.EndsWith("1.7.5-NAME", StringComparison.OrdinalIgnoreCase)) yield return LineKeys.Model + ": object names";
                else if (rule.Id.IndexOf("1.7.2", StringComparison.Ordinal) >= 0) yield return LineKeys.Model + ": unused items";
                else if (rule.Check?.Target?.Kind?.Equals("Layer", StringComparison.OrdinalIgnoreCase) == true) yield return LineKeys.Model + ": layer names";
                break;
            case "graphical":
                yield return LineKeys.Graphical + ": " + rule.Id.ToLowerInvariant();
                yield return LineKeys.Graphical + ": " + rule.Title.ToLowerInvariant();
                break;
        }
    }

    /// <summary>The key that stands for one rule of a part in <see cref="NotCheckedKeys"/>.</summary>
    public static string RuleKey(string part, string ruleId) => part + ": rule " + ruleId;

    public static AccSummary From(IReadOnlyDictionary<string, CheckReport?> reports, string modelName, string? stage = null)
    {
        // The stage is the same for every check of a model: the first report that has it says it.
        var staged = reports.Values.FirstOrDefault(r => r?.Stage is not null);
        var s = new AccSummary { Model = Regex.Replace(modelName, @"\.(dwg|rvt)$", "", RegexOptions.IgnoreCase), Stage = staged?.Stage ?? stage,
            StageWarning = reports.Values.Select(r => r?.StageWarning).FirstOrDefault(w => w is not null), StageNote = reports.Values.Select(r => r?.StageNote).FirstOrDefault(w => w is not null) };
        foreach (var (tool, name) in Parts4)
        {
            var report = reports.TryGetValue(tool, out var r) ? r : null;
            var part = new Part { Name = name, Tool = tool, Ran = report is not null };
            s.Parts.Add(part);
            if (report is null) { part.Otherwise = "not checked."; s.NotCheckedKeys[name + ": *"] = "this part of the check did not run"; continue; }
            s._reports[tool] = report;
            if (report.RunAt > s.CheckedAt) s.CheckedAt = report.RunAt;
            foreach (var x in report.Results.Where(x => x.Status == ResultStatus.NotChecked)) part.NotChecked.Add((x.Rule.Title, x.Message));
            foreach (var x in report.Results.Where(x => x.Status == ResultStatus.NotChecked))
                foreach (var key in KeysOf(name, tool, x.Rule)) if (!s.NotCheckedKeys.ContainsKey(key)) s.NotCheckedKeys[key] = $"{x.Rule.Title}: {x.Message}";
            switch (tool)
            {
                case "splash": Splash(part, report); break;
                case "model": ModelPart(part, report); break;
                case "graphical": Graphical(part, report); break;
                default: NonGraphical(part, report); break;
            }
            if (part.Lines.Count > 0) continue;
            var ran = report.Results.Count(x => x.Status is ResultStatus.Pass or ResultStatus.Fail or ResultStatus.Review);
            if (ran == 0) part.Otherwise = report.Results.Any(x => x.Status == ResultStatus.NotChecked) || report.Results.Count == 0 ? "not checked." : "nothing to check in this model.";
            else if (part.Otherwise.Length == 0) part.Otherwise = "no issues found.";
        }
        return s;
    }

    // ---------------- the four parts ----------------

    private static bool Wrong(RuleResult r) => r.Status is ResultStatus.Fail or ResultStatus.Review;
    private static bool IsCheck(RuleResult r, string id) => r.Rule.Id.Equals(id, StringComparison.OrdinalIgnoreCase);

    private static void Splash(Part part, CheckReport report)
    {
        const string sheet = "Splash screen";
        var listed = report.Results.FirstOrDefault(r => r.Rule.Check is { Type: CheckTypes.FieldMatch, Property: null, Properties: null } && r.Status == ResultStatus.Fail);
        if (listed is not null)
            part.Lines.Add(new Line { Rule = listed.Rule.Id, Check = "Splash screen: MIDP", Found = "1", Example = listed.Message, Sheet = sheet, Text = Sentence(listed.Message) + " The splash screen values that come from it were not checked." });
        foreach (var r in report.Results.Where(r => r.Status == ResultStatus.Fail && r != listed && r.Findings.All(f => f.On is null)))
            part.Lines.Add(new Line { Rule = r.Rule.Id, Check = "Splash screen: " + r.Rule.Title, Found = r.FailCount.ToString(), Example = r.Message, Sheet = sheet, Text = Lower(Sentence(r.Message)) });

        var fields = report.Results.Where(r => r.Status == ResultStatus.Fail).SelectMany(r => r.Findings.Where(f => f.On is not null && !f.ForReview)).ToList();
        // The same empty field can be asked for by two rules (the latest revision row): counted once.
        var once = fields.GroupBy(f => f.ElementId + "|" + f.FixProperty + "|" + f.Found).Select(g => g.First()).ToList();
        var empty = once.Where(f => string.IsNullOrEmpty(f.Found)).ToList();
        var wrong = once.Except(empty).ToList();
        if (wrong.Count > 0)
        {
            var e = wrong.FirstOrDefault(f => !string.IsNullOrEmpty(f.Suggested) && f.Suggested!.Length <= 60) ?? wrong[0];
            var example = $"the {Field(e)} is {Quote(e.Found!)}" + (string.IsNullOrEmpty(e.Suggested) ? "" : $" and should be {Quote(e.Suggested!)}");
            part.Lines.Add(new Line { Check = "Splash screen: wrong values", Found = wrong.Count.ToString(), Example = Upper(example), Sheet = sheet,
                Text = $"{Count(wrong.Count, "value does", "values do")} not match the MIDP or the BEP, e.g. {example}." });
        }
        if (empty.Count > 0)
            part.Lines.Add(new Line { Check = "Splash screen: empty values", Found = empty.Count.ToString(), Example = Upper($"the {Field(empty[0])} is empty"), Sheet = sheet,
                Text = $"{Count(empty.Count, "value is", "values are")} not filled in, e.g. the {Field(empty[0])}." });
    }

    private static string Field(Finding f)
    {
        var raw = f.FixProperty ?? "";
        if (raw == RevisionTable.LatestRev) return "latest revision in the revision table";
        var name = Regex.Replace(raw.Replace(RevisionTable.LatestRowPrefix, ""), @"[_\s]+", " ").Trim();
        if (Regex.Match(name, @"^(REV|REVISION|DATE|DAY|DESCRIPTION|DESC|DRAW|DRAWN|DWR|CHKD|CHK|CHECKED|APPD|APP|APPROVED)\s*(\d+)$", RegexOptions.IgnoreCase) is { Success: true } m)
        {
            var c = m.Groups[1].Value.ToUpperInvariant();
            name = c.StartsWith("REV") ? "revision" : c is "DATE" or "DAY" ? "date" : c.StartsWith("DESC") ? "description" : c.StartsWith("D") ? "drawn by" : c.StartsWith("CH") ? "checked by" : "approved by";
            return name + " in the latest row of the revision table";
        }
        return name.ToLowerInvariant();
    }

    private static void ModelPart(Part part, CheckReport report)
    {
        var last = new List<Line>();
        foreach (var r in report.Results.Where(Wrong))
        {
            var id = r.Rule.Id;
            if (id.EndsWith("1.7.5-NAME", StringComparison.OrdinalIgnoreCase))
            {
                var bad = r.Findings.Where(f => !f.ForReview).ToList();
                int n = Math.Max(r.FailCount, bad.Count);
                if (n == 0) continue;
                // The example: an alignment or a network rather than a profile, which takes its name from the alignment.
                var e = bad.Where(f => !string.IsNullOrEmpty(f.Suggested) && !string.IsNullOrEmpty(f.ElementName))
                    .OrderBy(f => f.Category switch { "Alignment" => 0, "PipeNetwork" or "PressureNetwork" => 1, "Profile" or "ProfileView" => 3, _ => 2 }).FirstOrDefault() ?? bad.FirstOrDefault();
                var example = e is null ? "" : Named(e.Category, e.ElementName) + (string.IsNullOrEmpty(e.Suggested) ? "" : $" should be {e.Suggested}");
                part.Lines.Insert(0, new Line { Rule = r.Rule.Id, Check = "Model: object names", Checked = r.CheckedCount.ToString(), Found = n.ToString(), Example = Upper(example), Sheet = "Object names",
                    Text = $"{n} of {Count(r.CheckedCount, "object", "objects")} {(n == 1 ? "does" : "do")} not follow {r.Document ?? "the naming convention"}" + (example.Length > 0 ? $", e.g. {example}." : ".") });
            }
            else if (id.IndexOf("1.7.2", StringComparison.Ordinal) >= 0)
            {
                int n = Math.Max(r.FailCount, r.Findings.Count);
                if (n == 0) continue;
                last.Insert(0, new Line { Rule = r.Rule.Id, Check = "Model: unused items (purge)", Found = n.ToString(), Example = r.Findings.FirstOrDefault()?.ElementName ?? "", Sheet = "Unused items",
                    Text = $"{Count(n, "unused item needs", "unused items need")} to be purged." });
            }
            else if (IsLayers(r))
            {
                int n = Math.Max(r.FailCount, r.Findings.Count);
                if (n == 0) continue;
                // A layer with objects on it says more than an empty one.
                var e = r.Findings.FirstOrDefault(f => f.Suggested?.StartsWith("Rename", StringComparison.Ordinal) == true) ?? r.Findings.FirstOrDefault(f => f.Suggested?.StartsWith("Purge", StringComparison.Ordinal) != true) ?? r.Findings.FirstOrDefault();
                var name = e?.Found ?? e?.ElementName ?? "";
                last.Add(new Line { Rule = r.Rule.Id, Check = "Model: layer names", Checked = r.CheckedCount.ToString(), Found = n.ToString(), Example = name, Sheet = "Layers",
                    Text = n == 1 ? $"One layer name does not follow the layer guide: {name}." : $"Some layer names do not follow the layer guide, e.g. {name}." });
            }
            else if (r.Status == ResultStatus.Fail)
            {
                var f = r.Findings.FirstOrDefault();
                var text = f is null ? r.Message : f.Problem;
                if (r.FailCount > 1) text = r.Message.TrimEnd('.') + (string.IsNullOrEmpty(f?.ElementName) ? "" : $", e.g. {f!.ElementName}");
                part.Lines.Add(new Line { Rule = r.Rule.Id, Check = "Model: " + r.Rule.Title, Checked = r.CheckedCount > 1 ? r.CheckedCount.ToString() : "", Found = Math.Max(1, r.FailCount).ToString(), Example = text, Sheet = "Model set-up", Text = Sentence(text) });
            }
        }
        part.Lines.AddRange(last);
    }

    private static bool IsLayers(RuleResult r) => r.Rule.Check?.Target?.Kind?.Equals("Layer", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>{n} is the count, {a} the part, {b} the other part. One text for one finding, one for more.</summary>
    private static readonly Dictionary<string, (string One, string More, string Ask)> Phrases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GEO-FG-01"] = ("One pipe misses its chamber: {b} at {a}.", "{n} pipes pass under or over their chamber, not through it, e.g. {b} at {a}.", ""),
        ["GEO-FG-02"] = ("The lighting ducts go out to a point with no pole: {a}.", "The lighting ducts go out to a point with no pole at {n} places, e.g. {a}.", "Please add the pole, or say what the ducts connect to."),
        ["GEO-FG-03"] = ("One duct or cable ends in nothing: {a}.", "{n} ducts or cables end in nothing, e.g. {a}.", "Please connect them, or say what they connect to."),
        ["GEO-FG-05"] = ("Two parts go through each other: {a} and {b}.", "{n} parts go through each other, e.g. {a} and {b}.", ""),
        ["GEO-FG-05-TANK"] = ("One manhole stands inside a tank: {a} in {b}.", "{n} manholes stand inside a tank, e.g. {a} in {b}.", "Please confirm they are the tank inlet or outlet."),
        ["GEO-FG-06"] = ("Some parts look like another system: {p}", "Some parts look like another system, e.g. {p}", ""),
        ["GEO-FG-07"] = ("One cable leaves its duct bank: {a} at {b}.", "{n} cables leave their duct bank, e.g. {a} at {b}.", ""),
        ["GEO-FG-08"] = ("One pressure part is connected to nothing: {a}.", "{n} pressure parts are connected to nothing, e.g. {a}.", ""),
        ["GEO-FG-10"] = ("One object is far away from the model: {a}.", "{n} objects are far away from the model, e.g. {a}.", ""),
        ["GEO-FG-11"] = ("One part is twice in the same place: {a} and {b}.", "{n} parts are twice in the same place, e.g. {a} and {b}.", ""),
        ["GEO-C3D-1"] = ("One pipe has no structure at one end: {a}.", "{n} pipes have no structure at one end, e.g. {a}.", ""),
        ["GEO-C3D-2"] = ("One pipe touches a structure but is not connected to it: {a}.", "{n} pipes touch a structure but are not connected to it, e.g. {a}.", ""),
        ["GEO-C3D-5"] = ("One pressure pipe or fitting is not joined: {a}.", "{n} pressure pipes and fittings are not joined, e.g. {a}.", ""),
        ["GEO-C3D-7"] = ("One line is drawn twice.", "{n} lines are drawn twice.", ""),
    };

    /// <summary>The fixed sentences of the graphical part by rule, for telling later what a comment line was about.</summary>
    internal static IEnumerable<(string Id, string One, string More)> GraphicalPhrases => Phrases.Select(p => (p.Key, p.Value.One, p.Value.More));

    private static bool IsTank(Finding f) => f.Problem.IndexOf("outlet of a tank", StringComparison.OrdinalIgnoreCase) >= 0;

    private static void Graphical(Part part, CheckReport report)
    {
        // Two rules can look at the same list (duplicate linework): told once.
        var lists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in report.Results.Where(Wrong).OrderBy(r => r.Findings.Any(f => f.Level == FindingLevels.Issue) ? 0 : 1))
        {
            if (r.Rule.Check?.Collection is { Length: > 0 } list && !lists.Add(list)) continue;
            // What can be ignored, or already has its justification, is only in the Excel.
            var open = r.Findings.Where(f => !f.Accepted).ToList();
            if (open.Count == 0) continue;
            foreach (var g in open.GroupBy(IsTank).OrderBy(g => g.Key))
            {
                var all = g.ToList();
                int n = g.Key || r.Findings.Any(f => f.Accepted || IsTank(f)) ? all.Count : Math.Max(all.Count, r.FailCount);
                var e = all.FirstOrDefault(f => f.Level == FindingLevels.Issue) ?? all[0];
                var a = e.ElementName ?? "";
                var b = e.OtherIds is { Count: > 0 } o ? Name(report.Model, o[0]) : "";
                var key = r.Rule.Id.Equals("HSR-CHECKLIST-1.3.2-C3D", StringComparison.OrdinalIgnoreCase) ? "GEO-C3D-7" : g.Key ? r.Rule.Id + "-TANK" : r.Rule.Id;
                string text;
                if (Phrases.TryGetValue(key, out var p))
                {
                    var phrase = n == 1 ? p.One : p.More;
                    if (b.Length == 0) phrase = Regex.Replace(phrase.Replace("{b} at {a}", "{a}"), @" (and|in|at) \{b\}", "");
                    text = phrase.Replace("{n}", n.ToString()).Replace("{a}", a).Replace("{b}", b).Replace("{p}", Sentence(e.Problem));
                    if (p.Ask.Length > 0) text += " " + (n == 1 ? p.Ask.Replace("they are", "it is").Replace("connect them", "connect it").Replace("what they connect", "what it connects") : p.Ask);
                }
                else text = $"{r.Rule.Title}: {n}, e.g. {Sentence(e.Problem)}";
                part.Lines.Add(new Line { Rule = r.Rule.Id, Check = "Graphical: " + (g.Key ? "Manhole inside a tank" : r.Rule.Title), Found = n.ToString(), Example = e.Problem, Sheet = "Graphical", Text = text });
            }
        }
    }

    private static string Name(ModelSnapshot m, string id) => m.Elements.FirstOrDefault(e => e.Id == id)?.Name ?? "";

    private static void NonGraphical(Part part, CheckReport report)
    {
        const string sheet = "Non-graphical";
        int parts = 0;
        string what = "objects";
        foreach (var r in report.Results.Where(r => Wrong(r) || r.Status == ResultStatus.Pass))
        {
            if (r.CheckedCount > parts) { parts = r.CheckedCount; what = Kinds(report.Model, r); }
            if (!Wrong(r)) continue;
            var missing = r.Findings.Where(f => !f.ForReview).ToList();
            var differs = r.Findings.Where(f => f.ForReview).ToList();
            int n = r.Status == ResultStatus.Fail ? Math.Max(r.FailCount, missing.Count) : 0;
            var kinds = Kinds(report.Model, r);
            if (n > 0)
            {
                var e = missing.FirstOrDefault();
                var fields = r.Rule.Id.IndexOf("-IFC", StringComparison.Ordinal) >= 0 ? "IFC entity, IFC enumeration and clash test code are"
                    : r.Rule.Id.IndexOf("-COBIE", StringComparison.Ordinal) >= 0 ? "COBie values are" : "Uniclass codes and titles are";
                var held = Regex.Match(e?.Problem ?? "", "still \"([^\"]*)\"") is { Success: true } m ? $" (value “{m.Groups[1].Value}”)" : "";
                var example = e is null ? "" : Item(e, report.Model);
                part.Lines.Add(new Line { Rule = r.Rule.Id, Check = "Non-graphical: " + r.Rule.Title, Checked = r.CheckedCount.ToString(), Found = n.ToString(), Example = Upper(example), Sheet = sheet,
                    Text = $"{fields} not filled in on {(n == r.CheckedCount ? n == 1 ? "the only object" : n == 2 ? $"both {kinds}" : $"all {n} {kinds}" : $"{n} of the {r.CheckedCount} {kinds}")}{held}" + (example.Length > 0 ? $", e.g. {example}." : ".") });
            }
            foreach (var group in differs.GroupBy(f => f.Level == FindingLevels.Minor).OrderBy(g => g.Key))
            {
                var all = group.ToList();
                var e = all[0];
                var item = Item(e, report.Model);
                var said = Sentence(e.InWords ?? e.Problem);
                part.Lines.Add(new Line { Rule = r.Rule.Id, Check = "Non-graphical: " + r.Rule.Title + (group.Key ? ", title spelling" : ", other than the LOIN Matrix"), Checked = r.CheckedCount.ToString(), Found = all.Count.ToString(), Example = Upper(item + ": " + said), Sheet = sheet,
                    Text = group.Key ? $"{(all.Count == 1 ? "One object has" : $"{all.Count} objects have")} the right Uniclass code but a small spelling difference in its title, e.g. on {item} {said}"
                        : $"{(all.Count == 1 ? "One object has" : $"{all.Count} objects have")} a Uniclass code or title that is not the one in the LOIN Matrix, e.g. on {item} {said}" });
            }
        }
        if (part.Lines.Count == 0 && parts > 0) part.Otherwise = $"no issues found on the {(parts == 1 ? "only object" : $"{parts} {what}")}.";
    }

    private static string Item(Finding f, ModelSnapshot m)
    {
        var network = m.Elements.FirstOrDefault(e => e.Id == f.ElementId)?.Get("NetworkName");
        return Named(f.Category, f.ElementName) + (string.IsNullOrEmpty(network) ? "" : $" in {network}");
    }

    /// <summary>"alignment X", but "Pipe - (4)" and not "pipe Pipe - (4)".</summary>
    private static string Named(string? kind, string? name) =>
        name is not null && name.StartsWith(Said(kind), StringComparison.OrdinalIgnoreCase) ? name : $"{Said(kind)} {name}";

    /// <summary>"pipes and structures" when only those were checked, else "objects".</summary>
    private static string Kinds(ModelSnapshot m, RuleResult r)
    {
        var asked = r.Rule.Check?.Target?.Kinds;
        if (asked is null) return "objects";
        bool Any(string k) => m.Elements.Any(e => asked.Contains(k, StringComparer.OrdinalIgnoreCase) && (e.Kind == k || e.AlsoKinds?.Contains(k) == true));
        if (Any("Alignment") || Any("Surface") || Any("Corridor") || Any("PressurePart")) return "objects";
        return Any("Pipe") && Any("Structure") ? "pipes and structures" : Any("Pipe") ? "pipes" : Any("Structure") ? "structures" : "objects";
    }

    // ---------------- words ----------------

    private static string Said(string? kind) => string.IsNullOrEmpty(kind) ? "object" : Regex.Replace(kind, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
    private static string Count(int n, string one, string more) => n == 1 ? "One " + one : $"{n} {more}";
    private static string Quote(string v) => Regex.IsMatch(v, @"^[\w.\-/]{1,30}$") ? v : $"“{v.Replace("\n", " ")}”";
    private static string Sentence(string s) => s.Trim().Length == 0 ? "" : s.Trim().TrimEnd('.') + ".";
    private static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    private static string Lower(string s) => s.Length > 1 && char.IsUpper(s[0]) && char.IsLower(s[1]) ? char.ToLowerInvariant(s[0]) + s.Substring(1) : s;

    // ---------------- the text ----------------

    /// <summary>The text to paste into the ACC review.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append(Model).Append(", BIM review:\r\n");
        if (StageWarning is not null) sb.Append("Design stage: ").Append(StageWarning).Append("\r\n");
        foreach (var p in Parts)
            sb.Append(p.Name).Append(": ").Append(p.Lines.Count == 0 ? p.Otherwise : Upper(string.Join(" ", p.Lines.Select(l => Upper(l.Text))))).Append("\r\n");
        if (Parts.Any(p => p.Lines.Count > 0)) sb.Append("The full list is in the attached Excel.\r\n");
        return sb.ToString();
    }

    // ---------------- the Excel ----------------

    /// <summary>Every finding, a sheet per kind. Sheets with nothing to list are left out.</summary>
    public List<XlsxSheet> Sheets()
    {
        var sheets = new List<XlsxSheet>();
        var idColumn = _reports.Values.Any(r => r?.Model.Platform == "revit") ? "Id in Revit" : "Id in Civil 3D";
        XlsxSheet Sheet(string name, string note, params (string, double)[] columns)
        {
            var x = new XlsxSheet { Name = name, Title = Model + ": " + char.ToLowerInvariant(name[0]) + name.Substring(1), Columns = columns };
            if (note.Length > 0) x.Notes.Add(note);
            return x;
        }
        void Keep(XlsxSheet x) { if (x.Rows.Count > 0) sheets.Add(x); }
        IEnumerable<RuleResult> Of(string tool) => _reports.TryGetValue(tool, out var r) ? r.Results.Where(Wrong) : [];
        const string confirmNote = "Yellow: a point for the team to confirm.";

        var top = Sheet("Summary", "", ("Check", 40), ("Checked", 10), ("Found", 10), ("One example", 80), ("Details", 24));
        if (StageWarning is not null) top.Notes.Add("WARNING, design stage: " + StageWarning);
        top.Notes.Add($"Checked {CheckedAt:yyyy-MM-dd HH:mm} with {ToolVersion.Name}." + (Stage is null ? "" : $" Design stage: {Stage}."));
        if (StageNote is not null) top.Notes.Add(StageNote);
        top.Notes.Add("What is not required at the design stage of the model is not listed.");
        foreach (var p in Parts)
        {
            if (p.Lines.Count == 0) top.Add(p.Name, "", p.Ran ? "0" : "", Upper(p.Otherwise), "");
            foreach (var l in p.Lines) top.Add(l.Check, Number(l.Checked), Number(l.Found), l.Example, $"Sheet '{l.Sheet}'");
        }
        foreach (var p in Parts) foreach (var (check, why) in p.NotChecked) top.Add(p.Name + ": " + check, "", "Not checked", why, "");
        foreach (var m in MoreSummary) top.Add(m.Check, Number(m.Checked), Number(m.Found), m.Example, m.Sheet.Length > 0 ? $"Sheet '{m.Sheet}'" : "");
        sheets.Add(top);
        // Right after the summary: the one sheet the modeler works in. The hidden sheet with its rules goes last.
        var fixes = FixSheet.Of(Model, Parts4.Where(p => _reports.ContainsKey(p.Tool)).Select(p => _reports[p.Tool]));
        if (fixes.Count > 0) { sheets.Add(fixes[0]); top.Notes.Add($"The sheet '{FixWorkbook.SheetName}' lists what the BIM Fix tool can correct in the model once the modeler has ticked it."); }

        var splash = Sheet("Splash screen", "", ("No", 6), ("Check", 34), ("Field", 28), ("Value now", 34), ("Should be", 40), ("What to do", 50), ("Team to confirm", 30), ("Team reply", 24));
        foreach (var r in Of("splash"))
            foreach (var f in Listed(r))
            {
                splash.Add(splash.Rows.Count + 1, r.Rule.Title, ReviewComments.FieldLabel(f.FixProperty) ?? "", f.Found is "" ? "(empty)" : f.Found, f.ShouldBe is { } sb && sb != "filled in" ? sb : f.Suggested ?? f.ShouldBe, f.Action ?? f.Problem, f.Confirm ?? (f.ForReview ? "Check by eye" : ""), "");
                if (f.Confirm is not null || f.ForReview) splash.Mark(6);
            }
        Keep(splash);

        var setup = Sheet("Model set-up", "", ("No", 6), ("Check", 40), ("Object", 34), ("What is wrong", 70), ("What to do", 60), ("Team reply", 24));
        var names = Sheet("Object names", "Yellow: a question to the team, where one part of the name cannot be known from the model.", ("No", 6), ("Object", 15), ("Name now", 38), ("Rename to", 36), ("Why", 90), ("Question", 50), (idColumn, 12), ("Team reply", 24));
        var purge = Sheet("Unused items", "Use the PURGE command. What it cannot remove is listed with the reason on the sheet 'Layers'.", ("No", 6), ("Type", 26), ("Item", 60), ("Team reply", 24));
        var layers = Sheet("Layers", confirmNote, ("No", 6), ("Layer", 38), ("What is wrong", 58), ("What is on it", 44), ("What to do", 58), ("Team to confirm", 34), ("Team reply", 24));
        foreach (var r in Of("model"))
        {
            if (r.Rule.Id.EndsWith("1.7.5-NAME", StringComparison.OrdinalIgnoreCase))
                foreach (var f in Listed(r))
                {
                    // "Why" as it is agreed: the sentence, then one line per wrong part.
                    var whyLines = (f.Explanation ?? []).SkipWhile(l => !l.StartsWith("Why: ", StringComparison.Ordinal)).TakeWhile((l, i) => i == 0 || l.StartsWith("- ", StringComparison.Ordinal)).ToList();
                    string why = whyLines.Count > 1 ? whyLines[0].Substring(5) + "\n" + string.Join("\n", whyLines.Skip(1)) : f.Problem;
                    bool remove = f.Suggested is null && f.Action?.StartsWith("Remove", StringComparison.Ordinal) == true;
                    names.Add(names.Rows.Count + 1, Upper(Said(f.Category)), f.ElementName, remove ? "Remove before submission (no new name)" : f.Suggested ?? "", why, f.Confirm ?? (f.ForReview ? "Accept the name as it is, or change it?" : ""), f.ElementId, "");
                    if (f.Confirm is not null || f.ForReview) names.Mark(5);
                }
            else if (r.Rule.Id.IndexOf("1.7.2", StringComparison.Ordinal) >= 0)
                foreach (var f in r.Findings)
                {
                    var item = f.ElementName ?? f.Problem;
                    var cut = item.IndexOf(": ", StringComparison.Ordinal);
                    purge.Add(purge.Rows.Count + 1, cut > 0 ? item.Substring(0, cut) : f.Category, cut > 0 ? item.Substring(cut + 2) : item, "");
                }
            else if (IsLayers(r))
                foreach (var f in Listed(r))
                {
                    layers.Add(layers.Rows.Count + 1, f.Found ?? f.ElementName, After(f, "Why it is flagged: ") is { Length: > 0 } w ? Upper(w) : f.Problem, Upper(After(f, "What is on it: ")), f.Suggested, f.Confirm ?? "", "");
                    if (f.Confirm is not null) layers.Mark(5);
                }
            else
                foreach (var f in Listed(r)) setup.Add(setup.Rows.Count + 1, r.Rule.Title, f.ElementName ?? "", f.Problem, f.Action ?? f.Suggested ?? r.Rule.Fix?.Instruction, "");
        }
        Keep(setup); Keep(names); Keep(purge); Keep(layers);

        var graphical = Sheet("Graphical", "Issue: to correct. Minor: correct it, or write why it is right. Can be ignored: listed only.", ("No", 6), ("Element", 26), ("With", 26), ("What is wrong", 66), ("Level", 14), ("What to do", 46), (idColumn, 12), ("Team reply", 34));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var model = _reports.TryGetValue("graphical", out var g) ? g.Model : null;
        foreach (var (r, f) in Of("graphical").Where(r => r.Rule.Check?.Collection is not { Length: > 0 } c || seen.Add(c)).SelectMany(r => Listed(r).Select(f => (r, f)))
                     .OrderBy(x => x.f.Level switch { FindingLevels.Minor => 1, FindingLevels.Ignore => 2, _ => 0 }))
            graphical.Add(graphical.Rows.Count + 1, f.ElementName ?? "", string.Join(", ", (f.OtherIds ?? []).Select(id => Name(model!, id)).Where(n => n.Length > 0)), f.Problem, FindingLevels.NameOf(f.Level) is { Length: > 0 } level ? level : "Issue",
                f.Suggested ?? r.Rule.Fix?.Instruction, f.ElementId, f.Justification ?? "");
        Keep(graphical);

        var info = Sheet("Non-graphical", confirmNote, ("No", 6), ("Object", 16), ("Name", 28), ("Network", 32), ("What is wrong", 60), ("Level", 10), ("Value now", 44), ("What to change", 60), ("Team to confirm", 44), (idColumn, 12), ("Team reply", 24));
        var infoModel = _reports.TryGetValue("nongraphical", out var ng) ? ng.Model : null;
        foreach (var r in Of("nongraphical"))
            foreach (var f in Listed(r))
            {
                info.Add(info.Rows.Count + 1, Upper(Said(f.Category)), f.ElementName, infoModel!.Elements.FirstOrDefault(e => e.Id == f.ElementId)?.Get("NetworkName") ?? "", Upper(f.Problem), FindingLevels.NameOf(f.Level) is { Length: > 0 } l ? l : "Issue", f.Found, f.Suggested ?? r.Rule.Fix?.Instruction, f.Confirm ?? "", f.ElementId, "");
                if (f.Confirm is not null) info.Mark(8);
            }
        Keep(info);
        foreach (var (sheet, tool, id) in new[] { (names, "model", "1.7.5-NAME"), (purge, "model", "1.7.2"), (info, "nongraphical", "1.6.2") })
            if (Of(tool).Where(r => r.Rule.Id.IndexOf(id, StringComparison.Ordinal) >= 0).Sum(r => Math.Max(0, r.FailCount - r.Findings.Count(f => !f.ForReview))) is > 0 and var more)
                sheet.Notes.Add($"{more} more were found than are listed here.");
        if (fixes.Count > 1) sheets.Add(fixes[1]);
        return sheets;
    }

    private static IEnumerable<Finding> Listed(RuleResult r) => r.Findings.Count > 0 ? r.Findings : [new Finding { Problem = r.Message, ForReview = r.Status == ResultStatus.Review }];
    private static object Number(string s) => int.TryParse(s, out var n) ? n : s;
    private static string After(Finding f, string start) => f.Explanation?.FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal))?.Substring(start.Length) ?? "";

    public void SaveExcel(string path) => XlsxWriter.Write(path, Sheets());
}
