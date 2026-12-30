using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;

namespace BimChecker.Core.Engine;

public sealed class CheckOptions
{
    /// <summary>Run rules still marked "proposed" (not yet approved in the review sheet). They are labelled in the report.</summary>
    public bool IncludeProposed { get; set; } = true;
    /// <summary>Most findings listed per rule; the rest are counted.</summary>
    public int MaxFindingsPerRule { get; set; } = 500;
    /// <summary>The project's deliverables register (MIDP export), for field_match rules. Null = not loaded.</summary>
    public DocumentRegister? Register { get; set; }
    /// <summary>The register row to compare every title block with (drawing check: the row of the file's own number). Null = found per title block.</summary>
    public Dictionary<string, string>? RegisterRow { get; set; }
}

/// <summary>
/// Runs a rule set against a model snapshot, using the project profile for every "as per BEP" value.
/// Pure: no Autodesk API, so the same engine runs in Revit, Civil 3D and tests.
/// </summary>
public sealed class CheckRunner
{
    private readonly RuleSet _rules;
    private readonly ProjectProfile _profile;
    private readonly CheckOptions _options;
    private readonly ProfileStandards _standards;
    private readonly Dictionary<string, NamingScheme> _schemesByRegex = new(StringComparer.Ordinal);

    /// <summary>Element kinds that are named objects, not model elements: left out of checks that have no target.</summary>
    private static readonly HashSet<string> NamedObjectKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Family", "View", "ViewTemplate", "Sheet", "Workset", "Layer", "LineStyle", "ProjectInformation", "Level",
        "DrawingProperties", "Layout", "Material", "LinkInstance", "Schedule",
    };

    /// <summary>Logical property names used by rule sets, mapped to the profile key that names the real parameter.</summary>
    private static readonly Dictionary<string, string> PropertyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Classification.Uniclass.Ss.Number"] = "classification.parameters",
        ["Classification.Uniclass.Number"] = "classification.parameters",
    };

    public CheckRunner(RuleSet rules, ProjectProfile profile, CheckOptions? options = null)
    {
        _rules = rules;
        _profile = profile;
        _options = options ?? new CheckOptions();
        _standards = new ProfileStandards(profile);
        // A model listed more than once in the register: every check reads the row of the highest stage.
        ModelStage.Prefer(_options.Register, profile);
        foreach (var s in _standards.Schemes().Values)
        {
            try { _schemesByRegex[s.ToRegex(_standards)] = s; } catch { /* a broken scheme only loses its suggestions */ }
        }
    }

    public CheckReport Run(ModelSnapshot model, string? profileName = null)
    {
        var report = new CheckReport { RuleSetName = _rules.Name, ProfileName = profileName, Model = model, IncludesProposedRules = _options.IncludeProposed };
        var platform = model.Platform.Equals("civil3D", StringComparison.OrdinalIgnoreCase) ? Platform.Civil3D : Platform.Revit;
        foreach (var rule in _rules.Rules)
        {
            if (rule.Status == RuleStatus.Rejected) continue;
            if (rule.Status == RuleStatus.Proposed && !_options.IncludeProposed) continue;
            if (rule.Platform != Platform.Any && rule.Platform != platform)
            {
                // Left out of the list, the counts and the score: each platform has its own version of the check.
                report.SkippedOtherPlatform++;
                report.OtherPlatformName = rule.Platform == Platform.Revit ? "Revit" : "Civil 3D";
                continue;
            }
            report.Results.Add(RunRule(rule, model));
        }
        report.FixRules = BimChecker.Core.Review.FixSheet.RulesOf(_profile, model);
        // A model's own stage (not a drawing sheet's row): said at the top when the splash screen and the register differ.
        if (_options.RegisterRow is null)
            try
            {
                var stage = ModelStage.Info(model, _profile, _options);
                (report.Stage, report.StageWarning, report.StageNote) = (stage.Text, stage.Warning, stage.RowsNote);
                // The rows about the stage then say the same as the warning: either side may be wrong, not only the splash screen.
                if (stage.Warning is not null)
                    foreach (var f in report.Results.Where(x => x.Status == ResultStatus.Fail && x.Rule.Title.IndexOf("stage", StringComparison.OrdinalIgnoreCase) >= 0).SelectMany(x => x.Findings))
                    {
                        if (f.Action is not { Length: > 0 } act || !act.StartsWith("Change ", StringComparison.Ordinal)) continue;
                        int cut = act.IndexOf(". If the splash screen is right", StringComparison.Ordinal);
                        string change = (cut > 0 ? act.Substring(0, cut) : act).TrimEnd('.');
                        f.Action = $"The splash screen and the MIDP do not give the same stage, and either one may be wrong. If the MIDP is right: {char.ToLowerInvariant(change[0]) + change.Substring(1)}. If the splash screen is right: correct the Current Design Stage in the MIDP.";
                    }
            }
            catch (Exception) { /* the stage is extra information; the checks stand without it */ }
        return report;
    }

    /// <summary>
    /// A network model is submitted without surfaces (the project's own rule, in the profile). A road model may carry a
    /// drainage network and needs its surfaces: only a model without a corridor is a network model.
    /// </summary>
    private bool SurfacesAreRemoved(ModelSnapshot model) =>
        _profile.Get("$profile.submission.networkModelsWithoutSurfaces")?.ToString().ToLowerInvariant() == "true"
        && model.Elements.Any(x => x.Kind is "PipeNetwork" or "PressureNetwork" or "Pipe" or "Structure" or "PressurePipe" or "PressureFitting" or "PressureAppurtenance")
        && !model.Elements.Any(x => x.Kind == "Corridor");

    public RuleResult RunRule(Rule rule, ModelSnapshot model)
    {
        var r = new RuleResult
        {
            Rule = rule,
            Expected = RuleDescriber.Describe(rule),
            FixInstruction = RuleDescriber.Describe(rule.Fix),
        };

        var applies = Applicability.For(rule, _profile);
        if (!applies.Applies) return Set(r, ResultStatus.NotApplicable, applies.Reason ?? "Not in the project's scope.");
        if (rule.Automation == Automation.Manual || rule.Check is null)
            return Set(r, ResultStatus.Manual, "Check by eye: " + rule.Source.Text);

        try
        {
            var c = rule.Check;
            if (c.DocumentWhere is { Count: > 0 } dw)
            {
                foreach (var kv in dw)
                {
                    if (!model.Document.TryGetValue(kv.Key, out var dv) || dv is null)
                        return Set(r, ResultStatus.NotChecked, $"The add-in could not read {kv.Key} for this file.");
                    var pattern = Resolve(kv.Value, out var missing);
                    if (missing is not null) return NotInProfile(r, missing);
                    if (!Regex.IsMatch(dv, pattern!, RegexOptions.IgnoreCase))
                        return Set(r, ResultStatus.NotApplicable, $"Only for files where {kv.Key} is {Describe(kv.Value)}; this file is {dv}.");
                }
            }

            switch (c.Type)
            {
                case CheckTypes.DocumentValue: DocumentValue(r, c, model); break;
                case CheckTypes.PropertyPattern: PropertyPattern(r, rule, c, model); break;
                case CheckTypes.PropertyRequired: PropertyRequired(r, rule, c, model); break;
                case CheckTypes.PropertyInList: InList(r, rule, c, model, mustBeIn: true); break;
                case CheckTypes.PropertyNotInList: InList(r, rule, c, model, mustBeIn: false); break;
                case CheckTypes.LayerMapping: LayerMapping(r, rule, c, model); break;
                case CheckTypes.Connectivity: Connectivity(r, rule, c, model); break;
                case CheckTypes.NoDuplicates: NoDuplicates(r, rule, c, model); break;
                case CheckTypes.CollectionContains: CollectionContains(r, rule, c, model); break;
                case CheckTypes.CollectionMaxCount: CollectionMax(r, rule, c, model); break;
                case CheckTypes.FieldMatch: FieldMatch(r, rule, c, model); break;
                default: Set(r, ResultStatus.NotChecked, $"Check type '{c.Type}' is not supported yet."); break;
            }
        }
        catch (Exception ex)
        {
            Set(r, ResultStatus.NotChecked, "The check could not run: " + ex.Message);
        }

        if (r.Status == ResultStatus.Fail && rule.Automation == Automation.Assisted) r.Status = ResultStatus.Review;
        foreach (var f in r.Findings) f.Explanation ??= FindingText.Explain(f, r);
        return r;
    }

    // ---------------- check types ----------------

    private void DocumentValue(RuleResult r, CheckSpec c, ModelSnapshot model)
    {
        var prop = c.Property ?? "";
        if (!model.Document.TryGetValue(prop, out var actual))
        {
            Set(r, ResultStatus.NotChecked, $"The add-in could not read {prop} for this file.");
            return;
        }
        actual ??= "";
        r.CheckedCount = 1;

        if (!string.IsNullOrEmpty(c.Pattern))
        {
            var pattern = Resolve(c.Pattern, out var missing);
            if (missing is not null) { NotInProfile(r, missing); return; }
            if (Matches(actual, pattern!)) { Set(r, ResultStatus.Pass, $"{prop} '{actual}' is correct."); return; }
            var f = new Finding { Problem = $"{prop} '{actual}' does not follow the convention.", Found = actual, FixType = r.Rule.Fix?.Type, FixProperty = prop };
            Suggest(f, actual, pattern!, r.Rule.Fix);
            Fail(r, f, 1, $"{prop} '{actual}' does not follow the convention.");
            return;
        }

        var expected = c.Expected ?? "";
        string op = "";
        var m = Regex.Match(expected, @"^\s*(<=|>=|<|>|=)\s*(.*)$");
        if (m.Success) { op = m.Groups[1].Value; expected = m.Groups[2].Value; }

        JsonNode? node = null;
        if (ProjectProfile.IsReference(expected.Trim()))
        {
            var key = expected.Trim();
            if (!_profile.HasValue(key) || _profile.HasConflict(key)) { NotInProfile(r, key); return; }
            node = _profile.Get(key);
        }
        var candidates = node switch
        {
            null => [expected],
            JsonArray a => a.Select(n => n?.ToString() ?? "").ToList(),
            JsonObject o => o.Select(kv => kv.Value is JsonArray arr ? string.Join(",", arr.Select(x => x?.ToString())) : kv.Value?.ToString() ?? "").ToList(),
            _ => [node.ToString()],
        };

        bool ok;
        if (op is "<=" or ">=" or "<" or ">")
        {
            if (!TryNumber(actual, out var a) || !TryNumber(candidates.FirstOrDefault() ?? "", out var e))
            { Set(r, ResultStatus.NotChecked, $"Cannot compare {prop} '{actual}' with '{candidates.FirstOrDefault()}'."); return; }
            ok = op switch { "<=" => a <= e, ">=" => a >= e, "<" => a < e, _ => a > e };
            if (ok) Set(r, ResultStatus.Pass, $"{prop} is {actual} (limit {op} {e}).");
            else Fail(r, new Finding { Problem = $"{prop} is {actual}; it must be {op} {e}.", Found = actual, FixType = r.Rule.Fix?.Type, ShouldBe = $"{(op is "<=" ? "at most" : op is ">=" ? "at least" : op is "<" ? "less than" : "more than")} {e} (project profile)" }, 1, $"{prop} is {actual}; limit {op} {e}.");
            return;
        }

        // Civil 3D writes "." for "No Datum, No Projection": no coordinate system is set, which is a finding, not "not read".
        if (prop == "CoordinateSystem" && actual.Trim() == ".") actual = "";
        if (prop == "CoordinateSystem" && actual.Trim() is "" or "." && candidates.Count == 1 && candidates[0].Trim().Length > 0)
        {
            Fail(r, new Finding
            {
                Problem = "No coordinate system is set in this model: Drawing Settings > Units and Zone shows \"No Datum, No Projection\".",
                Found = "No Datum, No Projection", Suggested = $"Set the zone to {candidates[0].Trim()} in Drawing Settings > Units and Zone.", ShouldBe = candidates[0].Trim(),
                FixType = r.Rule.Fix?.Type, FixProperty = c.Property,
            }, 1, $"No coordinate system is set in this model. It should be {candidates[0].Trim()}.");
            return;
        }
        if (prop == "CoordinateSystem" && actual != "" && candidates.Count == 1 && CoordinateSystemParts.Parse(candidates[0]) is { Datum: not null } or { Zone: not null })
        {
            CompareCoordinateSystem(r, c, model, actual, candidates[0], expected.Trim());
            return;
        }

        ok = candidates.Any(e => SameValue(prop, actual, e));
        var shown = candidates.Count == 1 ? (candidates[0] == "" ? "empty (not set)" : candidates[0]) : string.Join(" or ", candidates);
        if (ok) Set(r, ResultStatus.Pass, $"{prop} is {(actual == "" ? "empty (not set)" : actual)}.");
        else
        {
            var f = new Finding
            {
                Problem = $"{prop} is {(actual == "" ? "empty (not set)" : $"'{actual}'")}; expected {shown}.",
                Found = actual, Suggested = candidates.Count == 1 ? candidates[0] : null, FixType = r.Rule.Fix?.Type, FixProperty = prop,
                ShouldBe = shown + (node is null ? "" : " (project profile)"),
            };
            Fail(r, f, 1, f.Problem);
        }
    }

    private void PropertyPattern(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var pattern = Resolve(c.Pattern, out var missing);
        if (missing is not null) { NotInProfile(r, missing); return; }
        if (string.IsNullOrEmpty(pattern)) { Set(r, ResultStatus.NotChecked, "The rule has no pattern."); return; }
        var prop = RealProperty(c.Property ?? "Name", out var aliasMissing);
        if (aliasMissing is not null) { NotInProfile(r, aliasMissing); return; }

        var targets = Targets(c.Target, model, prop, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        var regex = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(2));
        // Elements that do not carry the property at all are not tested here (property_required rules report them);
        // when none carries it, the data was not read or the parameter does not exist in this model.
        var withProp = targets.Where(e => e.Has(prop)).ToList();
        if (withProp.Count == 0 && targets.Count > 0)
        {
            Set(r, ResultStatus.NotChecked, CustomPropertiesUnread(model)
                ? "The add-in does not read property sets / custom properties of these objects yet."
                : $"No {c.Target?.Kind ?? "element"} in this model has a '{prop}' parameter.");
            return;
        }
        targets = withProp;
        // Civil 3D object names: the whole model is read together, with the convention's own code combinations.
        var names = prop == "Name" && string.Equals(c.Target?.Kind, "Civil3DObject", StringComparison.OrdinalIgnoreCase) ? CivilNameAdvisor.From(_profile) : null;
        r.Document = names?.Source;
        var advice = names?.Check(model, ModelDiscipline.Of(model, _profile, _options));
        if (names is not null) targets = targets.Where(e => names.Covers(e) || e.Kind.Equals("Civil3DObject", StringComparison.OrdinalIgnoreCase)).ToList();
        int fails = 0, reviews = 0, surfaces = 0;
        var reviewRegex = c.ReviewPattern is { Length: > 0 } rp ? new Regex(rp, RegexOptions.None, TimeSpan.FromSeconds(2)) : null;
        // A network model is submitted without surfaces (the project's own rule, in the profile): a surface in it is
        // to be removed, so no name is suggested for it.
        bool noSurfaces = names is not null && SurfacesAreRemoved(model);
        foreach (var e in targets)
        {
            var value = e.Get(prop) ?? "";
            if (noSurfaces && e.Kind == "Surface")
            {
                fails++; surfaces++;
                if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
                var sf = NewFinding(e, rule);
                sf.Found = value;
                sf.FixType = null;
                sf.Problem = "Remove this surface before submission. A network model is submitted without surfaces: they are only referenced while the model is produced.";
                sf.Action = "Remove this surface from the model before submission. It is not renamed.";
                sf.Explanation = [$"{e.Label} ({e.Category ?? e.Kind})", "Why it is wrong: " + sf.Problem, "What to do: surfaces are referenced by data shortcut during production and removed for the submission. Remove this one, then export the NWC and IFC again."];
                r.Findings.Add(sf);
                continue;
            }
            var named = advice is not null && advice.TryGetValue(e, out var na) ? na : null;
            if (named is not null ? named.Ok : regex.IsMatch(value)) continue;
            if (reviewRegex?.Match(value) is { Success: true } rm)
            {
                reviews++;
                if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
                var rf = NewFinding(e, rule);
                rf.Found = value; rf.FixProperty = prop; rf.ForReview = true;
                rf.Problem = "For the team to decide: " + (c.ReviewNote ?? $"'{value}' does not follow the convention.");
                if (c.ReviewSuggest is { } tpl)
                {
                    var sug = Regex.Replace(tpl, @"\{(\w+)\}", g => rm.Groups[g.Groups[1].Value].Value);
                    // Two profiles on one alignment would get the same name: the advisor counts on.
                    if (named?.Suggested is { } full && full != sug) { rf.Suggested = full; rf.Explanation = NameLines(e, named, "Why it is listed: " + (c.ReviewNote ?? "it does not follow the convention.")); }
                    else if (regex.IsMatch(sug))
                    {
                        rf.Suggested = sug;
                        var groups = Regex.Matches(tpl, @"\{(\w+)\}").Cast<Match>().Select(g => $"'{rm.Groups[g.Groups[1].Value].Value}'");
                        rf.Explanation =
                        [
                            value,
                            "Why it is listed: " + (c.ReviewNote ?? "it does not follow the convention."),
                            $"Suggestion (the team decides): {sug}, built from the parts already in the name: {string.Join(" + ", groups)}.",
                            "Your decision: accept the name as it is, or rename it to the suggestion.",
                        ];
                    }
                }
                r.Findings.Add(rf);
                continue;
            }
            if (named is not null)
            {
                bool review = named.Problems.Count == 0;
                if (review) reviews++; else fails++;
                if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
                var nf = NewFinding(e, rule);
                (nf.Found, nf.FixProperty, nf.ForReview, nf.Suggested, nf.Confirm) = (value, prop, review, named.Suggested, named.Confirm);
                string doc = names?.Source is { Length: > 0 } src ? (src.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? src : "the " + src) : "the naming convention";
                string follows = $"The name doesn't follow {doc}.";
                nf.Problem = review ? "For the team to decide: " + named.Review : named.Reasons.Count > 0 ? follows + " " + string.Join(" ", named.Reasons) : string.Join(" ", named.Problems);
                nf.Action = named.Suggested is not null ? $"Rename to: {named.Suggested}" : review ? nf.Action : "Answer the question, then the name can be given.";
                nf.Explanation = NameLines(e, named, review ? "Why it is listed: " + named.Review : "Why: " + follows);
                r.Findings.Add(nf);
                continue;
            }
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Found = value;
            f.FixProperty = prop;
            f.Problem = value == "" ? $"{prop} is empty." : $"{prop} '{value}' does not follow the convention.";
            Suggest(f, value, pattern!, rule.Fix, e, model);
            r.Findings.Add(f);
        }
        Summarise(r, targets.Count, fails, names is not null ? "objects do not follow the object naming convention" : $"{Plural(c.Target?.Kind ?? "element")} where {prop} does not follow the convention");
        if (surfaces > 0) r.Message += $" {surfaces} of them {(surfaces == 1 ? "is a surface" : "are surfaces")} to remove before submission: a network model is submitted without surfaces.";
        if (reviews > 0)
        {
            var note = $"{reviews} name{(reviews == 1 ? "" : "s")} for the team to accept or reject.";
            if (fails == 0) Set(r, ResultStatus.Review, note);
            else r.Message += " Also " + note;
        }
    }

    /// <summary>
    /// The panel text of one object name: the new name, why (the convention by its full name), one short line per wrong
    /// part, and one direct question only where a part cannot be known.
    /// </summary>
    private static List<string> NameLines(SnapshotElement e, CivilNameAdvisor.NameAdvice a, string why)
    {
        var x = new List<string> { $"{e.Label} ({e.Category ?? e.Kind})" };
        if (a.Suggested is not null) x.Add("Rename to: " + a.Suggested);
        x.Add(why);
        foreach (var reason in a.Reasons) x.Add("- " + reason);
        if (a.Suggested is null && a.Problems.Count == 0) x.Add("Your decision: accept the name as it is, or correct it.");
        if (!string.IsNullOrEmpty(a.Confirm)) x.Add("Question: " + a.Confirm);
        return x;
    }

    private void PropertyRequired(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var props = new List<string>();
        foreach (var p in (c.Properties ?? []).Concat(c.Property is null ? [] : new[] { c.Property }))
        {
            if (ProjectProfile.IsReference(p))
            {
                if (!_profile.HasValue(p)) { NotInProfile(r, p); return; }
                props.AddRange(_profile.ResolveList([p]));
            }
            else
            {
                var real = RealProperty(p, out var aliasMissing);
                if (aliasMissing is not null) { NotInProfile(r, aliasMissing); return; }
                props.Add(real);
            }
        }
        props = props.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (props.Count == 0) { Set(r, ResultStatus.NotChecked, "No parameters to check."); return; }

        if (c.Stages is { Count: > 0 } || c.NotAtStages is { Count: > 0 })
        {
            var (stage, stageFrom) = ModelStage.Of(model, _profile, _options);
            if (stage is null && c.Stages is { Count: > 0 })
            { Set(r, ResultStatus.NotChecked, $"The design stage of this model is not known ({stageFrom}). These fields are required at {string.Join(" and ", c.Stages)} only, so they are not checked."); return; }
            if (stage is not null && (c.Stages is { Count: > 0 } at && !at.Contains(stage, StringComparer.OrdinalIgnoreCase) || c.NotAtStages?.Contains(stage, StringComparer.OrdinalIgnoreCase) == true))
            { Set(r, ResultStatus.NotApplicable, $"Not required at {stage}, the stage of this model ({stageFrom})."); return; }
        }
        foreach (var p in (c.Placeholders ?? []).Concat(c.OnlyCodes ?? []))
            if (ProjectProfile.IsReference(p) && !_profile.HasValue(p)) { NotInProfile(r, p); return; }
        var placeholders = c.Placeholders is null ? [] : _profile.ResolveList(c.Placeholders).Select(v => v.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Unfilled(string? v) => string.IsNullOrWhiteSpace(v) || placeholders.Contains(v!.Trim());

        var targets = Targets(c.Target, model, null, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        if (c.OnlyCodes is { Count: > 0 } && targets.Count > 0)
        {
            var codes = _profile.ResolveList(c.OnlyCodes).Select(v => v.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parameters = _profile.HasValue("$profile.classification.parameters") ? _profile.ResolveList(["$profile.classification.parameters"]) : [];
            targets = targets.Where(e => parameters.Any(p => codes.Contains((e.Get(p) ?? "").Trim()))).ToList();
            if (targets.Count == 0) { Set(r, ResultStatus.NotApplicable, "No object in this model has the Uniclass code of a maintainable asset (LOIN Matrix), so these fields are not needed."); return; }
        }
        if (CustomPropertiesUnread(model) && targets.Count > 0 && !targets.Any(e => props.Any(e.Props.ContainsKey)))
        { Set(r, ResultStatus.NotChecked, "The add-in does not read property sets / custom properties of these objects yet."); return; }
        UniclassAdvisor? advisor = null;
        if (rule.Fix?.SuggestFrom is { Length: > 0 } from && ProjectProfile.IsReference(from) && _profile.HasValue(from))
            advisor = new UniclassAdvisor(_profile, from);
        if (advisor is not null && CivilNameAdvisor.From(_profile) is { } namer)
            foreach (var kv in namer.Check(model, ModelDiscipline.Of(model, _profile, _options)))
                if (kv.Value.Suggested is { Length: > 0 } better && !string.IsNullOrEmpty(kv.Key.Name)) advisor.NewNames[kv.Key.Name!] = better;
        var ifc = props.Any(p => p.StartsWith("Ifc_", StringComparison.OrdinalIgnoreCase)) && _profile.HasValue("$profile.loin.ifcByKind") ? new UniclassAdvisor(_profile, "$profile.uniclass.civil3d") : null;
        // A surface in a network model is removed before submission (said by the name check): no values are asked for it.
        if (SurfacesAreRemoved(model)) targets = targets.Where(e => e.Kind != "Surface").ToList();
        var filled = advisor is null ? [] : targets.Where(e => props.All(p => !Unfilled(e.Get(p)))).ToList();
        int fails = 0, reviews = 0, spelled = 0;
        foreach (var e in targets)
        {
            var absent = props.Where(p => !e.Props.ContainsKey(p)).ToList();
            var empty = props.Where(p => e.Props.TryGetValue(p, out var v) && Unfilled(v)).ToList();
            if (absent.Count == 0 && empty.Count == 0)
            {
                // Filled in: accepted when the codes are in the project LOIN Matrix, otherwise listed for the team.
                if (advisor?.Differences(e, props) is { Count: > 0 } wrong)
                {
                    reviews++;
                    if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
                    var rf = NewFinding(e, rule);
                    rf.ForReview = true;
                    // A title that is only spelled differently is a small point; a wrong code is not.
                    if (wrong.All(d => d.Spelling)) { rf.Level = Reference.FindingLevels.Minor; spelled++; }
                    else rf.Level = Reference.FindingLevels.Issue;
                    rf.Problem = string.Join(" ", wrong.Select(d => d.Problem));
                    rf.Found = string.Join("; ", wrong.Select(d => d.Found));
                    rf.InWords = wrong.Select(d => d.Said).FirstOrDefault(x => x is not null);
                    if (wrong.All(d => d.Fix is not null)) rf.Suggested = string.Join(" ", wrong.Select(d => d.Fix));
                    else
                    {
                        var known = wrong.Where(d => d.Fix is not null).Select(d => d.Fix!).ToList();
                        known.Add("Pick the right code from the LOIN Matrix: the name of this object does not say which one it needs.");
                        rf.Suggested = string.Join(" ", known);
                    }
                    if (wrong.Select(d => d.Confirm).Where(x => x is not null).Distinct().ToList() is { Count: > 0 } ask) rf.Confirm = string.Join(" ", ask);
                    rf.Explanation = new List<string> { $"Object: {e.Label}", "What is wrong: " + rf.Problem, "What to do: " + rf.Suggested };
                    rf.Fixes = wrong.SelectMany(d => d.Changes.Select(c2 => new ModelFix { Field = c2.Field, Now = c2.Now, To = c2.To, Ask = d.Confirm ?? (c2.To is null ? "Pick the right code from the LOIN Matrix." : null) })).ToList();
                    if (wrong.Count == 1) rf.Explanation.Add("The other Uniclass values of this object are right.");
                    rf.Explanation.Add("Compared with: " + advisor.Source + ".");
                    r.Findings.Add(rf);
                }
                continue;
            }
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            var parts = new List<string>();
            if (absent.Count > 0) parts.Add("missing parameter" + (absent.Count > 1 ? "s" : "") + ": " + string.Join(", ", absent));
            var held = empty.Where(p => !string.IsNullOrWhiteSpace(e.Get(p))).ToList();
            if (held.Count > 0) parts.Add("not filled in, the value is still " + string.Join(" / ", held.Select(p => $"\"{e.Get(p)!.Trim()}\"").Distinct()) + ": " + string.Join(", ", held));
            if (empty.Count > held.Count) parts.Add("empty: " + string.Join(", ", empty.Except(held)));
            f.Problem = string.Join("; ", parts);
            f.Found = string.Join("; ", empty.Select(p => $"{p} = {(string.IsNullOrWhiteSpace(e.Get(p)) ? "(empty)" : e.Get(p)!.Trim())}"));
            f.FixProperty = string.Join(", ", absent.Concat(empty));
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? asked = null;
            if (ifc?.Ifc(e, absent.Concat(empty).ToList(), _profile) is { } i) (f.Suggested, f.Confirm, values, asked) = i;
            if (advisor is not null)
            {
                var advice = advisor.Advise(e, absent.Concat(empty).ToList(), props, filled);
                if (advice.Suggested.Length > 0) f.Suggested = advice.Suggested;
                f.Confirm = advice.Confirm;
                f.Explanation = advice.Explanation;
                (values, asked) = (advice.Values, advice.Confirm ?? (advice.Values.Count == 0 ? advice.Suggested : null));
            }
            f.Fixes = props.Where(p => absent.Contains(p) || empty.Contains(p)).Select(p => new ModelFix
            {
                Field = p, Now = (e.Get(p) ?? "").Trim(), Absent = absent.Contains(p), To = values.TryGetValue(p, out var v) ? v : null, Ask = asked,
            }).ToList();
            r.Findings.Add(f);
        }
        Summarise(r, targets.Count, fails, $"{(c.Target?.Kinds is { Count: > 0 } ? "objects" : Plural(c.Target?.Kind ?? "element"))} with missing or empty parameters");
        if (reviews > 0)
        {
            if (spelled > 0) foreach (var f in r.Findings) f.Level ??= Reference.FindingLevels.Issue;
            int other = reviews - spelled;
            var note = string.Join(" ", new[] { other > 0 ? $"{other} object{(other == 1 ? "" : "s")} with a Uniclass code or title that is not the one in the LOIN Matrix." : "",
                spelled > 0 ? $"{spelled} object{(spelled == 1 ? "" : "s")} where only the spelling of a Uniclass title differs." : "" }.Where(x => x.Length > 0));
            if (fails == 0) Set(r, ResultStatus.Review, note);
            else r.Message += " Also " + note;
        }
    }

    private void InList(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model, bool mustBeIn)
    {
        foreach (var v in c.Values ?? [])
            if (ProjectProfile.IsReference(v) && !_profile.HasValue(v)) { NotInProfile(r, v); return; }
        var values = _profile.ResolveList(c.Values).Select(v => v.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prop = RealProperty(c.Property ?? "Name", out var aliasMissing);
        if (aliasMissing is not null) { NotInProfile(r, aliasMissing); return; }

        var listRef = (c.Values ?? []).FirstOrDefault(ProjectProfile.IsReference);
        var listName = listRef is null ? "the allowed list" : RuleDescriber.Friendly(listRef).Replace("a layer in ", "");
        var targets = Targets(c.Target, model, prop, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        LayerAdvisor? advisor = null;
        int fails = 0, checkedCount = 0;
        foreach (var e in targets)
        {
            if (!e.Has(prop)) continue;
            checkedCount++;
            var value = (e.Get(prop) ?? "").Trim();
            bool inList = values.Contains(value);
            if (inList == mustBeIn) continue;
            var isLayer = mustBeIn && values.Count > 10 && e.Kind.Equals("Layer", StringComparison.OrdinalIgnoreCase) && rule.Fix?.Value is null;
            LayerAdvisor.Advice? layerAdvice = null;
            var verdict = LayerAdvisor.Verdict.BrokenStructure;
            if (isLayer)
            {
                advisor ??= new LayerAdvisor(_profile, _standards, values);
                layerAdvice = advisor.AdviseByRules(e, value, listName, out verdict, targets.Select(t => t.Name ?? ""));
                // The guide's list is not complete (the team adds major and minor codes): discipline, status and structure right = right.
                if (layerAdvice is null) continue;
            }
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            if (layerAdvice is not null)
            {
                f.Found = value;
                f.FixProperty = prop;
                f.Problem = verdict switch
                {
                    LayerAdvisor.Verdict.WrongDiscipline => $"'{value}': the discipline designator is not in the guide.",
                    LayerAdvisor.Verdict.WrongStatus => $"'{value}': the status letter is not in the guide.",
                    _ => $"'{value}' does not follow the layer naming structure and is not in {listName}.",
                };
                f.Suggested = layerAdvice.Suggested;
                f.Confirm = layerAdvice.Confirm;
                f.Explanation = layerAdvice.Explanation;
                if (!layerAdvice.PurgeOnly) f.Fixes = [new ModelFix { Field = "Layer name", Now = value, To = layerAdvice.To, Ask = layerAdvice.Confirm ?? (layerAdvice.To is null ? layerAdvice.Suggested : null) }];
                r.Findings.Add(f);
                continue;
            }
            f.Found = value;
            f.FixProperty = prop;
            f.Problem = !mustBeIn
                ? $"{prop} is '{value}', which is not allowed."
                : values.Count > 10
                    ? $"{(value == "" ? $"{prop} is empty" : $"'{value}'")} is not in {listName}."
                    : $"{prop} is {(value == "" ? "empty" : $"'{value}'")}; allowed: {Shorten(values)}.";
            if (mustBeIn && values.Count == 1) f.Suggested = values.First();
            else if (rule.Fix?.Value is { } fv) f.Suggested = _profile.ResolveString(fv);
            else if (mustBeIn && e.Kind.Equals("Layer", StringComparison.OrdinalIgnoreCase))
            {
                advisor ??= new LayerAdvisor(_profile, _standards, values);
                var advice = advisor.Advise(e, value, listName);
                f.Suggested = advice.Suggested;
                f.Explanation = advice.Explanation;
            }
            else if (mustBeIn && Closest(value, values) is { } near) f.Suggested = near;
            r.Findings.Add(f);
        }
        if (checkedCount == 0 && targets.Count > 0) { Set(r, ResultStatus.NotChecked, $"No element has a '{prop}' value to check."); return; }
        var things = Plural(c.Target?.Kind ?? "item").ToLowerInvariant();
        if (advisor is not null)
        {
            // Layers: only a wrong discipline, a wrong status or a broken structure fails; other layers are not listed.
            Summarise(r, checkedCount, fails, $"{things} break the layer naming rules (discipline, status or structure)");
            return;
        }
        Summarise(r, checkedCount, fails, !mustBeIn ? $"{things} where {prop} is not allowed"
            : values.Count > 10 ? $"{things} not in {listName}" : $"{things} where {prop} is not an allowed value");
    }

    /// <summary>
    /// Coordinate system by its parts: the model's code and (Civil 3D) its definition are broken into datum,
    /// projection, zone and units and compared with the same parts of the BEP value, part by part.
    /// The vertical datum is not stored in the Civil 3D / Revit setting, so it is left for the reviewer.
    /// </summary>
    private void CompareCoordinateSystem(RuleResult r, CheckSpec c, ModelSnapshot model, string code, string expectedText, string expectedKey)
    {
        string? Doc(string k) => model.Document.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        var description = Doc("CoordinateSystemDescription");
        var actual = CoordinateSystemParts.Parse(Doc("CoordinateSystemDatum"), Doc("CoordinateSystemProjection"), description, Doc("CoordinateSystemUnit"), code);
        var wanted = CoordinateSystemParts.Parse(expectedText);
        var rows = wanted.Compare(actual);

        string bep = "the BEP";
        if (ProjectProfile.IsReference(expectedKey) && _profile.Sources[ProjectProfile.Strip(expectedKey)] is JsonObject src)
        {
            var doc = src["document"]?.ToString();
            var rev = src["revision"]?.ToString();
            var loc = src["location"]?.ToString();
            if (!string.IsNullOrEmpty(doc)) bep = doc + (string.IsNullOrEmpty(rev) ? "" : " rev " + rev) + (string.IsNullOrEmpty(loc) ? "" : ", " + loc);
        }

        var read = description is null ? $"{code} (read from the code only; the add-in could not read its definition)" : $"{code} ({description})";
        var parts = string.Join(", ", rows.Select(x => x.Ok ? $"{x.Part} {x.Actual} matches" : $"{x.Part} is {x.Actual}, BEP says {x.Expected}"));
        var vertical = wanted.VerticalDatum is { } vd
            ? $" Vertical datum {vd}: not stored in the {(model.Platform.Equals("civil3D", StringComparison.OrdinalIgnoreCase) ? "Civil 3D zone setting" : "model's coordinate system")}, so check it by eye."
            : "";
        var message = $"Coordinate system is {read}. Compared with {bep}: {parts}.{vertical}";
        var wrong = rows.Where(x => !x.Ok).ToList();
        if (wrong.Count == 0) { Set(r, ResultStatus.Pass, message); return; }
        // Nothing of the code could be read: that proves no mistake, so it is "not checked", with the code to look at.
        if (rows.Count > 0 && rows.All(x => x.Actual == "(not read)"))
        {
            Set(r, ResultStatus.NotChecked, $"The coordinate system code of this model is '{code}'. The checker could not read its datum, projection and zone, so it was not compared with {bep} ({expectedText}). Check it by eye in Drawing Settings > Units and Zone.");
            return;
        }
        var f = new Finding
        {
            Problem = "Coordinate system " + string.Join("; ", wrong.Select(x => $"{x.Part} is {x.Actual}, BEP says {x.Expected}")) + ".",
            Found = code, Suggested = expectedText, FixType = r.Rule.Fix?.Type, FixProperty = c.Property,
        };
        Fail(r, f, 1, message);
    }

    /// <summary>The allowed value that differs from <paramref name="value"/> by one or two letters (a likely typo), or null.</summary>
    internal static string? Closest(string value, IEnumerable<string> allowed)
    {
        if (value.Length < 3) return null;
        string? best = null; int bestD = 3;
        foreach (var a in allowed)
        {
            if (Math.Abs(a.Length - value.Length) >= bestD) continue;
            var d = Distance(value.ToUpperInvariant(), a.ToUpperInvariant());
            if (d < bestD) { bestD = d; best = a; }
        }
        return best;
    }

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

    private void LayerMapping(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var key = c.Values?.FirstOrDefault(ProjectProfile.IsReference) ?? "$profile.layers";
        if (!_profile.HasValue(key) || _profile.Get(key) is not JsonObject map) { NotInProfile(r, key); return; }
        var prop = c.Property ?? (model.Platform.Equals("civil3D", StringComparison.OrdinalIgnoreCase) ? "Layer" : "Workset");
        var targets = Targets(c.Target, model, prop, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        var mapping = map.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
        int fails = 0, checkedCount = 0;
        foreach (var e in targets)
        {
            if (e.Category is null || !mapping.TryGetValue(e.Category, out var expected)) continue;
            checkedCount++;
            var actual = e.Get(prop) ?? "";
            if (Matches(actual, "^" + Regex.Escape(expected).Replace("\\*", ".*") + "$")) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Found = actual; f.Suggested = expected; f.FixProperty = prop;
            f.Problem = $"{e.Category} on {prop} '{actual}'; should be '{expected}'.";
            r.Findings.Add(f);
        }
        Summarise(r, checkedCount, fails, $"elements on the wrong {prop.ToLowerInvariant()}");
    }

    private void Connectivity(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var targets = Targets(c.Target, model, "OpenEnds", out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        var dry = DryUtilities(targets);
        int fails = 0, checkedCount = 0;
        foreach (var e in targets)
        {
            if (dry.Contains(e.Id)) continue;
            var open = e.Get("OpenEnds");
            if (open is null) continue;
            checkedCount++;
            if (!TryNumber(open, out var n) || n <= 0) continue;
            // An open end that lies at a structure is said once, by the check that names the structure
            // ("the end of CO-68 lies at MH-17 but is not attached to it"), not a second time here.
            int said = model.Collections.TryGetValue("pipesTouchingUnattachedStructures", out var touching)
                ? touching.Count(t => string.Equals(t.Id, e.Id, StringComparison.OrdinalIgnoreCase) && t.Name.EndsWith("but is not attached to it.", StringComparison.Ordinal)) : 0;
            if (said >= n) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            n -= said;
            f.Problem = n == 1 ? "One end is not connected." : $"{n} ends are not connected.";
            if (said == 0 && e.Get("OpenEndDetail") is { Length: > 0 } d) f.Problem += " " + d;
            r.Findings.Add(f);
        }
        if (checkedCount == 0 && targets.Count > dry.Count) { Set(r, ResultStatus.NotChecked, "The add-in could not read connections."); return; }
        Summarise(r, checkedCount, fails, $"{Plural(c.Target?.Kind ?? "part")} with open ends");
        if (dry.Count > 0) r.Message += DryNote(dry.Count);
    }

    /// <summary>
    /// Parts of the network types in the profile's networks.openEndsAllowed (power, street lighting, telecom): drawn with
    /// gravity pipe networks as a workaround, with ends left open on purpose. A network with no clear type is still checked.
    /// </summary>
    private HashSet<string> DryUtilities(IEnumerable<SnapshotElement> parts)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string key = "$profile.networks.openEndsAllowed";
        if (!_profile.HasValue(key)) return ids;
        var types = _profile.ResolveList([key]);
        foreach (var g in parts.GroupBy(e => e.Get("NetworkName") is { Length: > 0 } n ? n : "id:" + e.Id))
        {
            var list = g.ToList();
            var network = new Reference.RefNetwork { Name = g.Key.StartsWith("id:", StringComparison.Ordinal) ? "" : g.Key, Kind = "gravity" };
            var refs = list.Select(e => new Reference.RefPart { Id = e.Id, Name = e.Name ?? "", Layer = e.Get("Layer"), Props = new Dictionary<string, string?>(e.Props) }).ToList();
            if (Reference.NetworkClassifier.Suggest(network, refs, null).Type is { } type && types.Contains(type, StringComparer.OrdinalIgnoreCase))
                foreach (var e in list) ids.Add(e.Id);
        }
        return ids;
    }

    private static string DryNote(int n) => $" {n} {(n == 1 ? "part" : "parts")} of power, lighting and telecom networks left out: open ends are normal there.";

    private void NoDuplicates(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var targets = Targets(c.Target, model, "DuplicateKey", out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        var keyed = targets.Where(e => !string.IsNullOrEmpty(e.Get("DuplicateKey"))).ToList();
        if (keyed.Count == 0 && targets.Count > 0) { Set(r, ResultStatus.NotChecked, "The add-in could not compare element positions."); return; }
        int fails = 0;
        foreach (var g in keyed.GroupBy(e => e.Get("DuplicateKey")).Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            fails += list.Count - 1;
            foreach (var e in list.Skip(1))
            {
                if (r.Findings.Count >= _options.MaxFindingsPerRule) break;
                var f = NewFinding(e, rule);
                f.Problem = $"Same type in the same place as {list[0].Label} (id {list[0].Id}).";
                r.Findings.Add(f);
            }
        }
        Summarise(r, keyed.Count, fails, "duplicated elements");
    }

    private void CollectionContains(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        foreach (var v in c.Values ?? [])
            if (ProjectProfile.IsReference(v) && !_profile.HasValue(v)) { NotInProfile(r, v); return; }
        var required = _profile.ResolveList(c.Values).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        if (!model.Collections.TryGetValue(c.Collection ?? "", out var items))
        { Set(r, ResultStatus.NotChecked, $"The add-in could not read {c.Collection}."); return; }
        var names = items.Select(i => i.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var absent = required.Where(v => !names.Contains(v.Trim())).ToList();
        r.CheckedCount = required.Count;
        foreach (var a in absent.Take(_options.MaxFindingsPerRule))
            r.Findings.Add(new Finding { Problem = $"'{a}' is not in the model's {c.Collection}.", Suggested = a, FixType = rule.Fix?.Type });
        r.FailCount = absent.Count;
        if (absent.Count == 0) Set(r, ResultStatus.Pass, $"All {required.Count} required {c.Collection} are present.");
        else Set(r, ResultStatus.Fail, $"{absent.Count} of {required.Count} required {c.Collection} missing.");
    }

    private void CollectionMax(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        if (!model.Collections.TryGetValue(c.Collection ?? "", out var items))
        { Set(r, ResultStatus.NotChecked, model.CollectionNotes.TryGetValue(c.Collection ?? "", out var why) ? why : $"The add-in could not read {c.Collection}."); return; }
        var left = 0;
        var note = model.CollectionNotes.TryGetValue(c.Collection ?? "", out var n) ? " " + n : "";
        if (c.Collection == "pipesTouchingUnattachedStructures")
        {
            var dry = DryUtilities(model.Elements.Where(e => e.Kind.Equals("Pipe", StringComparison.OrdinalIgnoreCase)));
            var kept = items.Where(i => i.Id is null || !dry.Contains(i.Id)).ToList();
            left = items.Count - kept.Count;
            items = kept;
        }
        var max = c.Max ?? 0;
        r.CheckedCount = items.Count;
        if (items.Count <= max && model.CollectionsIncomplete.Contains(c.Collection ?? ""))
        { Set(r, ResultStatus.Review, (items.Count == 0 ? "None found in what could be read." : $"{items.Count} found.") + note); return; }
        if (items.Count <= max) { Set(r, ResultStatus.Pass, (items.Count == 0 ? "None found." : $"{items.Count} found (limit {max}).") + (left > 0 ? DryNote(left) : "") + note); return; }
        foreach (var i in items.Take(_options.MaxFindingsPerRule))
            r.Findings.Add(new Finding
            {
                ElementId = i.Id, ElementName = i.ElementName ?? i.Name, Category = i.Category, Problem = i.Name,
                Suggested = i.Suggested, FixType = rule.Fix?.Type, Level = i.Level, At = i.At, OtherIds = i.OtherIds, Picture = i.Picture,
                ForReview = i.Level is Reference.FindingLevels.Minor or Reference.FindingLevels.Ignore,
            });
        r.FailCount = items.Count;
        // Minor findings wait for a justification and the lowest level can be ignored: neither is a failure.
        if (items.All(i => i.Level is Reference.FindingLevels.Minor or Reference.FindingLevels.Ignore))
        {
            Set(r, ResultStatus.Review, $"{items.Count} found. " + (items.All(i => i.Level == Reference.FindingLevels.Ignore) ? "These can be ignored." : "Minor: write a justification, or correct the model.") + note);
            return;
        }
        Set(r, ResultStatus.Fail, (max == 0 ? $"{items.Count} found." : $"{items.Count} found; the limit is {max}.") + (left > 0 ? DryNote(left) : "") + note);
    }

    // ---------------- field_match (title block / splash screen against the register) ----------------

    private static readonly Regex Placeholder = new(@"\{(?<src>[^{}|]+)(?:\|(?<map>[^{}]+))?\}", RegexOptions.Compiled);

    private string RegisterLabel => _profile.ResolveString("$profile.register.name") is { Length: > 0 } n && !ProjectProfile.IsTodo(JsonValue.Create(n)) ? n : "register";

    private void FieldMatch(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        var reg = RegisterLabel;
        bool listedOnly = c.Property is null && c.Properties is null;
        bool usesRegister = listedOnly || UsesRegister(c.Expected) || (c.Values ?? []).Any(UsesRegister);
        Dictionary<string, string>? row = null;
        if (usesRegister)
        {
            if (_options.Register is not { } register)
            { Set(r, ResultStatus.NotChecked, $"No {reg} file loaded. Pick the {reg} Excel export in the checker window (or --register for the command line)."); return; }
            row = c.RegisterKey is null || listedOnly ? register.Find(model.FileName) : null;
            if (row is null && !listedOnly && c.RegisterKey is null && _rules.Rules.Any(x => x.Check is { Type: CheckTypes.FieldMatch, Property: null, Properties: null }))
            {
                // One finding for a model that is not in the register: the check "is listed" gives it, the values cannot be compared.
                Set(r, ResultStatus.NotChecked, $"Not checked, model is not in the {reg}: '{model.FileName}' was not found in it, so there is no value to compare with.");
                return;
            }
            if (row is null && (c.RegisterKey is null || listedOnly))
            {
                var f = new Finding
                {
                    ElementName = model.FileName, FixType = rule.Fix?.Type,
                    Problem = $"Model not found in the {reg}: '{model.FileName}' is not in {Path.GetFileName(register.SourcePath)}. The file name must be the {reg} document number.",
                };
                Fail(r, f, 1, f.Problem);
                return;
            }
            if (listedOnly)
            {
                r.CheckedCount = 1;
                Set(r, ResultStatus.Pass, $"Listed in the {reg} as {row[register.KeyColumn]}" + (row.TryGetValue("Description", out var d) && d.Length > 0 ? $": {d}." : "."));
                return;
            }
        }

        var targets = Targets(c.Target, model, null, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        if (targets.Count == 0 && VersionOfTheProgram(r, rule, c, model)) return;
        if (targets.Count == 0)
        { Set(r, ResultStatus.NotChecked, $"No {BlockWord(c)} found{(c.Target?.Where is { Count: > 0 } w ? " where " + string.Join(", ", w.Select(kv => kv.Value.StartsWith("!", StringComparison.Ordinal) ? $"{kv.Key} is not {Describe(kv.Value.Substring(1).Trim())}" : $"{kv.Key} is {Describe(kv.Value)}")) : "")}."); return; }

        // Fields named by a profile reference are lists of alternative names (tag names differ between templates).
        List<string> Names(string p) => ProjectProfile.IsReference(p) ? _profile.ResolveList([p]).Where(x => !string.IsNullOrWhiteSpace(x)).ToList() : [p];
        foreach (var p in (c.Properties ?? []).Append(c.Property).Where(p => p is not null))
            if (ProjectProfile.IsReference(p) && !_profile.HasValue(p!)) { NotInProfile(r, p!); return; }

        // Required mode: every listed field must be filled in.
        if (c.Expected is null && c.Values is null && c.Pattern is null && c.MaxLineLength is null)
        {
            int fails = 0, found = 0;
            var notFound = new List<string>();
            foreach (var e in targets)
            {
                var fields = RevisionTable.WithLatestRow(e.Props, out var sources);
                var empty = new List<(string Field, List<string> Names)>();
                foreach (var p in (c.Properties ?? []).Append(c.Property).Where(p => p is not null))
                {
                    var aliases = Names(p!);
                    var hits = FindFields(fields, aliases);
                    if (hits.Count == 0) { notFound.Add(Short(p!)); continue; }
                    found++;
                    empty.AddRange(hits.Where(h => string.IsNullOrWhiteSpace(h.Value) || RevisionTable.IsPlaceholder(h.Value)).Select(h => (h.Key, aliases)));
                }
                if (empty.Count == 0) continue;
                fails++;
                // One finding per empty field, so each can be marked on the splash screen.
                foreach (var (field, aliases) in empty)
                {
                    if (r.Findings.Count >= _options.MaxFindingsPerRule) break;
                    var f = NewFinding(e, rule);
                    var tag = sources.TryGetValue(field, out var real) ? real : field;
                    f.Problem = field.StartsWith(RevisionTable.LatestRowPrefix, StringComparison.Ordinal)
                        ? $"{tag} (latest revision row) is not filled in." : $"{tag} is not filled in.";
                    f.Found = "";
                    if (fields.TryGetValue(field, out var text) && !string.IsNullOrWhiteSpace(text))
                    {
                        f.Found = text!.Trim();
                        f.Problem = f.Problem.Replace("is not filled in.", $"still has the template's '{f.Found}': not filled in.");
                    }
                    f.FixProperty = tag;
                    f.On = BlockWord(c);
                    f.ShouldBe = "filled in";
                    // The person or date of the revision before is the best full suggestion there is.
                    if (field.StartsWith(RevisionTable.LatestRowPrefix, StringComparison.Ordinal) && EarlierValue(e.Props, field.Substring(RevisionTable.LatestRowPrefix.Length)) is { } before)
                    {
                        f.Suggested = before.Value;
                        f.Confirm = $"'{before.Value}' is taken from revision {before.Rev}; confirm it is the same for this revision.";
                    }
                    f.Action = $"Fill in {tag}{(field.StartsWith(RevisionTable.LatestRowPrefix, StringComparison.Ordinal) ? " in the latest row of the revision table" : "")} on the {BlockWord(c)}.";
                    f.Box = BoxFor(e, field, sources, aliases);
                    r.Findings.Add(f);
                }
            }
            if (found == 0) { Set(r, ResultStatus.NotChecked, FieldsNotFound(notFound.Distinct().ToList(), targets, BlockWord(c))); return; }
            // Several blocks can sit on the splash layout; only blocks that carry at least one of the fields are counted,
            // and a field is "not found" only when no block has it.
            var withFields = targets.Count(e => (c.Properties ?? []).Append(c.Property).Where(p => p is not null)
                .Any(p => FindFields(RevisionTable.WithLatestRow(e.Props, out _), Names(p!)).Count > 0));
            var missingEverywhere = notFound.Distinct().Where(p => targets.All(e =>
                FindFields(RevisionTable.WithLatestRow(e.Props, out _), Names(FullName(p, c))).Count == 0)).ToList();
            Summarise(r, Math.Max(1, withFields), fails, $"{BlockWord(c)}s with empty fields");
            if (missingEverywhere.Count > 0) r.Message += " Not found (not checked): " + string.Join(", ", missingEverywhere.Select(RuleDescriberField)) + ".";
            return;
        }

        // Match mode: the field must equal the expected value (and be one of the allowed values, follow the pattern,
        // keep its lines short, when given). With RegisterKey each target finds its own register row (drawing sheets).
        var names = Names(c.Property!);
        var compare = (c.Compare ?? "equal").Trim().ToLowerInvariant();
        bool perTarget = c.RegisterKey is not null && c.Expected is not null && UsesRegister(c.Expected);
        if (perTarget && ProjectProfile.IsReference(c.RegisterKey) && !_profile.HasValue(c.RegisterKey!)) { NotInProfile(r, c.RegisterKey!); return; }
        string? expected = null;
        if (c.Expected is not null && !perTarget)
        {
            expected = Fill(c.Expected, row, model, out var reason, out var review, out var missingKey);
            if (expected is null)
            {
                if (missingKey is not null) { NotInProfile(r, missingKey); return; }
                if (review) { Set(r, ResultStatus.Review, reason ?? "Check by eye."); r.CheckedCount = targets.Count; return; }
                Set(r, ResultStatus.NotChecked, reason ?? "The expected value could not be worked out."); return;
            }
        }
        List<string>? allowed = null;
        if (c.Values is not null)
        {
            foreach (var v in c.Values) if (ProjectProfile.IsReference(v) && !_profile.HasValue(v)) { NotInProfile(r, v); return; }
            allowed = _profile.ResolveList(c.Values).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        }
        string? pattern = null;
        if (c.Pattern is not null)
        {
            pattern = Resolve(c.Pattern, out var missingPattern);
            if (pattern is null) { NotInProfile(r, missingPattern ?? c.Pattern); return; }
        }
        if (compare == "folder" && string.IsNullOrWhiteSpace(model.FilePath))
        { Set(r, ResultStatus.NotChecked, "The add-in could not read the model's folder path."); return; }
        var folderPath = compare == "folder" ? FolderOf(model.FilePath!) : "";
        var folder = DocumentRegister.Normal(folderPath);
        if (compare == "folder" && expected is not null && !folder.Contains(DocumentRegister.Normal(expected)) && !Regex.IsMatch(folderPath, @"REVIEW|PKG[ _.]", RegexOptions.IgnoreCase))
        { Set(r, ResultStatus.NotChecked, "This copy of the model was not opened from a review folder, so its folder says nothing about the package."); return; }

        int failCount = 0, checkedCount = 0, reviewCount = 0, wordingCount = 0;
        string lastField = "", lastValue = "";
        foreach (var e in targets)
        {
            var fields = RevisionTable.WithLatestRow(e.Props, out var sources);
            var hits = FindFields(fields, names);
            if (hits.Count == 0) continue;
            checkedCount++;
            // A value over two boxes (SH_SUITABILITY1 and 2) is read as one; the box that is filled in is the one to name.
            var field = (hits.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.Value)) is { Key: not null } filled ? filled : hits[0]).Key;
            // A title split over several fields (TITLE1, TITLE2...) is read as one text, a line per field.
            var value = compare == "lines" || c.MaxLineLength is not null
                ? string.Join("\n", hits.Select(h => h.Value?.Trim() ?? "").Where(v => v.Length > 0))
                : OneLine(hits);
            (lastField, lastValue) = (field, value);
            var problems = new List<string>();
            var expectedHere = expected;
            var rowUsed = row;
            if (perTarget)
            {
                var key = FindFields(fields, Names(c.RegisterKey!)).Select(h => h.Value?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));
                var rowHere = _options.RegisterRow ?? (key is null ? null : _options.Register!.Find(key));
                rowHere ??= _options.Register!.Find(model.FileName);
                if (rowHere is null)
                {
                    problems.Add(key is null
                        ? $"No drawing number was found on this {BlockWord(c)}, and the file name '{model.FileName}' is not in the {reg} either."
                        : $"Drawing not found in the {reg}: '{key}' is not in the {reg}, so {field} could not be compared.");
                }
                else
                {
                    rowUsed = rowHere;
                    expectedHere = Fill(c.Expected!, rowHere, model, out var reason, out var review, out var missingKey);
                    if (missingKey is not null) { NotInProfile(r, missingKey); return; }
                    if (expectedHere is null)
                    {
                        reviewCount++;
                        if (r.Findings.Count < _options.MaxFindingsPerRule)
                        {
                            var rf = NewFinding(e, rule);
                            rf.Found = value; rf.FixProperty = field; rf.ForReview = true;
                            rf.Problem = reason ?? "The expected value could not be worked out. Check by eye.";
                            rf.Box = BoxFor(e, field, sources, names);
                            r.Findings.Add(rf);
                        }
                        continue;
                    }
                }
            }
            if (expectedHere is not null)
            {
                if (compare == "folder")
                {
                    if (!folder.Contains(DocumentRegister.Normal(expectedHere)))
                    {
                        reviewCount++;
                        if (r.Findings.Count < _options.MaxFindingsPerRule)
                        {
                            var rf = NewFinding(e, rule);
                            rf.Found = folderPath; rf.FixProperty = field; rf.ForReview = true;
                            rf.Problem = $"The folder the model is in does not name the package '{expectedHere}' ({Source(c.Expected!)}). Check the model sits in that package's review folder.";
                            rf.On = "model";
                            rf.ShouldBe = $"in the review folder of package {From(c.Expected!, expectedHere, row)}";
                            rf.Action = $"Move or upload the model to the review folder of {expectedHere}, or correct the package in the {reg} if this folder is right.";
                            r.Findings.Add(rf);
                        }
                    }
                }
                else if (compare == "stage" && !SameField(value, expectedHere) && SameStage(value, expectedHere))
                {
                    // "DETAILED DESIGN CONTROL POINT 3" for "DETAIL DESIGN CONTROL POINT 3": the right stage in other words.
                    wordingCount++;
                    if (r.Findings.Count < _options.MaxFindingsPerRule)
                    {
                        var rf = NewFinding(e, rule);
                        rf.Found = value; rf.FixProperty = field; rf.ForReview = true; rf.Suggested = expectedHere;
                        rf.Problem = $"{field} is '{Show(value)}'; {Source(c.Expected!)} writes the same stage as '{expectedHere}'.";
                        rf.On = BlockWord(c); rf.ShouldBe = From(c.Expected!, expectedHere, rowUsed);
                        rf.Action = $"The control point is right. Use the {reg}'s wording if the team wants it the same.";
                        rf.Box = BoxFor(e, field, sources, names);
                        r.Findings.Add(rf);
                    }
                }
                else if (compare == "lines" ? !SameLines(value, expectedHere) : !SameField(value, expectedHere))
                    problems.Add(value == "" ? $"{field} is empty; {Source(c.Expected!)} gives '{expectedHere}'." : $"{field} is '{Show(value)}'; {Source(c.Expected!)} gives '{expectedHere}'.");
            }
            if (allowed is not null && !allowed.Any(a => DocumentRegister.Normal(a) == DocumentRegister.Normal(value)))
                problems.Add($"{field} is {(value == "" ? "empty" : $"'{value}'")}; allowed: {string.Join(", ", allowed)}.");
            if (pattern is not null && !Regex.IsMatch(value.Replace("\n", " "), pattern, RegexOptions.None, TimeSpan.FromSeconds(2)))
                problems.Add(value == "" ? $"{field} is empty." : $"{field} is '{Show(value)}', which does not follow {RuleDescriber.Friendly(c.Pattern)}.");
            if (c.MaxLineLength is int max)
            {
                var longLines = Lines(value).Where(l => l.Length > max).ToList();
                // Name the field that holds the long line (TITLE2, not TITLE1).
                if (longLines.Count > 0 && hits.FirstOrDefault(h => Lines(h.Value ?? "").Contains(longLines[0])) is { Key: not null } longHit)
                    field = longHit.Key;
                if (longLines.Count > 0)
                    problems.Add($"{field} has {(longLines.Count == 1 ? "a line" : longLines.Count + " lines")} longer than {max} characters: " +
                                 string.Join("; ", longLines.Select(l => $"'{l}' ({l.Length})")) + ".");
            }
            if (problems.Count == 0) continue;
            string? better = null;
            if (expectedHere is null && c.MaxLineLength is int limit && SplitTitle(value, limit, hits.Count) is { } lines)
            {
                better = string.Join(" / ", lines);
                problems.Add($"It fits as {string.Join(", ", lines.Select((l, i) => $"line {i + 1} '{l}'"))}.");
            }
            else if (expectedHere is null && c.MaxLineLength is not null) problems.Add($"It does not fit in the title lines: shorten it, with the {reg} description.");
            else if (expectedHere is null && pattern is not null && rule.Fix?.SuggestFrom is { } source && Placeholder.IsMatch(source) && _options.Register is not null)
            {
                var key = c.RegisterKey is null ? null : FindFields(fields, Names(c.RegisterKey)).Select(h => h.Value?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));
                rowUsed = _options.RegisterRow ?? (key is null ? null : _options.Register.Find(key)) ?? _options.Register.Find(model.FileName);
                better = rowUsed is null ? null : Fill(source, rowUsed, model, out _, out _, out _);
                // "To be Confirmed" in the register is no scale to copy.
                if (better is not null && !Regex.IsMatch(better, pattern, RegexOptions.None, TimeSpan.FromSeconds(2))) better = null;
                if (better is not null) problems.Add($"The {reg} gives '{better}'.");
            }
            failCount++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Found = Show(value);
            f.FixProperty = field;
            f.Problem = string.Join(" ", problems);
            f.Suggested = expectedHere ?? (allowed is { Count: 1 } ? allowed[0] : null) ?? better;
            var tagHere = field == RevisionTable.LatestRev ? "the latest revision in the revision table" : field;
            f.On = BlockWord(c);
            f.ShouldBe = expectedHere is not null ? From(c.Expected!, expectedHere, rowUsed)
                : allowed is not null ? string.Join(" or ", allowed) + " (project profile)"
                : c.MaxLineLength is int most ? $"lines of at most {most} characters"
                : better is not null ? From(rule.Fix!.SuggestFrom!, better, rowUsed)
                : pattern is not null ? RuleDescriber.Friendly(c.Pattern) : null;
            f.Action = c.MaxLineLength is not null && better is not null ? $"Write the title over {SplitTitle(value, c.MaxLineLength.Value, hits.Count)!.Count} lines, as in the suggested fix."
                : f.Suggested is { Length: > 0 } to
                    ? (value == "" ? $"Fill in {tagHere} on the {BlockWord(c)}: {to}." : $"Change {tagHere} on the {BlockWord(c)} to {to}." +
                        (expectedHere is not null && IsColumn(c.Expected!) ? $" If the {BlockWord(c)} is right, correct the {reg} instead." : ""))
                : rule.Fix?.Instruction;
            f.Box = BoxFor(e, field, sources, names);
            r.Findings.Add(f);
        }
        if (checkedCount == 0 && VersionOfTheProgram(r, rule, c, model)) return;
        if (checkedCount == 0) { Set(r, ResultStatus.NotChecked, FieldsNotFound([Short(c.Property!)], targets, BlockWord(c))); return; }
        Summarise(r, checkedCount, failCount, c.MaxLineLength is int lineMax && c.Expected is null && c.Values is null && c.Pattern is null
            ? $"{BlockWord(c)}s where the {FieldWords(c.Property!)} has a line longer than {lineMax} characters"
            : $"{BlockWord(c)}s where the {FieldWords(c.Property!)} is wrong");
        if (reviewCount > 0)
        {
            var note = compare == "folder" ? $"{reviewCount} to check by eye: the model's folder does not name its package."
                                           : $"{reviewCount} to check by eye: the expected value could not be worked out.";
            if (failCount == 0) Set(r, ResultStatus.Review, note); else r.Message += " Also " + char.ToLowerInvariant(note[0]) + note.Substring(1);
        }
        else if (wordingCount > 0)
        {
            var note = $"{wordingCount} with the right control point but other wording than the {reg}.";
            if (failCount == 0) Set(r, ResultStatus.Review, note); else r.Message += " Also " + note;
        }
        else if (r.Status == ResultStatus.Pass && checkedCount == 1)
            r.Message = compare == "folder" ? $"The model's folder names its package ({Show(lastValue)})." : $"{lastField} is '{Show(lastValue)}', as expected.";
    }

    /// <summary>The value of a revision table column in the row before the latest one; not for dates and descriptions, which are new each time.</summary>
    private static (string Value, string Rev)? EarlierValue(IReadOnlyDictionary<string, string?> fields, string column)
    {
        if (Regex.IsMatch(column, "DA(Y|TE)|DESC", RegexOptions.IgnoreCase) || RevisionTable.Rows(fields) is not { } rows || RevisionTable.Latest(rows) is not { } latest) return null;
        var before = RevisionTable.Latest(rows.Where(x => x != latest && x.Cells.TryGetValue(column, out var v) && v.Length > 0 && !RevisionTable.IsPlaceholder(v)).ToList());
        return before is null ? null : (before.Cells[column], before.Rev);
    }

    /// <summary>A field's lines: separate fields joined with "\n", MText line breaks ("\P" or a new line).</summary>
    private static IEnumerable<string> Lines(string value) =>
        value.Replace("\\P", "\n").Replace("\\n", "\n").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    /// <summary>
    /// A field that shows a model value (the software version) is not on the splash screen, or is not readable there:
    /// the running program is compared with the allowed values instead (agreed 2026-12-21).
    /// </summary>
    private bool VersionOfTheProgram(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model)
    {
        if (c.Values is null || c.Expected is null || !Regex.IsMatch(c.Expected.Trim(), @"^\{doc:SoftwareVersion\}$")) return false;
        if (!model.Document.TryGetValue("SoftwareVersion", out var version) || string.IsNullOrWhiteSpace(version)) return false;
        if (c.Values.Any(v => ProjectProfile.IsReference(v) && !_profile.HasValue(v))) return false;
        var allowed = _profile.ResolveList(c.Values).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        if (allowed.Count == 0) return false;
        var program = model.Platform.Equals("civil3D", StringComparison.OrdinalIgnoreCase) ? "Civil 3D" : "Revit";
        var list = string.Join(" or ", allowed);
        r.CheckedCount = 1;
        var ok = allowed.Any(a => DocumentRegister.Normal(a) == DocumentRegister.Normal(version));
        var message = $"The model is open in {program} {version}{(ok ? ", as the BEP asks" : $"; the BEP asks for {list}")}. No version was read on the {BlockWord(c)}.";
        if (ok) { Set(r, ResultStatus.Pass, message); return true; }
        Fail(r, new Finding
        {
            Problem = $"The model is open in {program} {version}; the BEP asks for {list}.", Found = version, FixType = rule.Fix?.Type, Suggested = allowed.Count == 1 ? allowed[0] : null,
            On = "model", ShouldBe = $"{program} {list} (BEP)", Action = $"Open and save the model in {program} {list}.",
        }, 1, message);
        return true;
    }

    /// <summary>"Access Control (MIDP, Discipline Name for P2426-1B1-ERN-DD-08051)": an expected value and where it comes from.</summary>
    private string From(string template, string value, Dictionary<string, string>? row)
    {
        if (!UsesRegister(template)) return template.Contains("{doc:SoftwareVersion}") ? $"{value} (the version the model is open in)" : value;
        var columns = Placeholder.Matches(template).Cast<Match>().Select(m => m.Groups["src"].Value.Trim()).Where(s => !s.StartsWith("doc:", StringComparison.OrdinalIgnoreCase)).ToList();
        var number = row is not null && _options.Register is { } reg && row.TryGetValue(reg.KeyColumn, out var k) ? k.Trim() : null;
        return $"{value} ({RegisterLabel}, {string.Join(" and ", columns)}{(number is null || columns.Contains(_options.Register!.KeyColumn) ? "" : " for " + number)})";
    }

    /// <summary>The template is one register column as it is, so the register itself may be the one that is wrong.</summary>
    private static bool IsColumn(string template) => Regex.IsMatch(template.Trim(), @"^\{[^{}|:]+\}$");

    /// <summary>
    /// The title over lines of at most <paramref name="max"/> characters, broken at "_" and between words. Null when a word is
    /// too long, or when it needs more lines than the title block has (<paramref name="fields"/>, at least three).
    /// </summary>
    public static List<string>? SplitTitle(string title, int max, int fields)
    {
        List<string>? Wrap(IEnumerable<string> pieces)
        {
            var result = new List<string>();
            foreach (var piece in pieces)
            {
                var line = "";
                foreach (var word in piece.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word.Length > max) return null;
                    if (line.Length > 0 && line.Length + 1 + word.Length > max) { result.Add(line); line = ""; }
                    line = line.Length == 0 ? word : line + " " + word;
                }
                if (line.Length > 0) result.Add(line);
            }
            return result;
        }
        var room = Math.Max(3, fields);
        var kept = Wrap(Lines(title).SelectMany(l => l.Split('_')));
        if (kept is not null && kept.Count <= room) return kept;
        var joined = Wrap([string.Join(" ", Lines(title)).Replace("_", " ")]);
        return joined is not null && joined.Count <= room ? joined : null;
    }

    /// <summary>The folder part of a path, with either kind of slash (cloud paths use "/").</summary>
    private static string FolderOf(string path)
    {
        var cut = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return cut > 0 ? path.Substring(0, cut) : "";
    }

    private static string Show(string value) => string.Join(" / ", Lines(value));

    /// <summary>
    /// Same title, with "_" and line breaks ignored: the register writes "SECTION 1B1-ROADS_1B1- ROAD MODEL" and the
    /// title block shows it over two lines, split at the "_".
    /// </summary>
    public static bool SameLines(string value, string expected)
    {
        // Lines written above the register's title (the WBS 1 / WBS 2 line "SECTION 1A2 - HSR UNDERBRIDGES") are allowed.
        string N(string s) => DocumentRegister.Normal(string.Concat(Lines(s)).Replace("_", ""));
        var e = N(expected);
        var lines = Lines(value).ToList();
        for (int skip = 0; skip < lines.Count; skip++)
            if (N(string.Concat(lines.Skip(skip))) == e) return true;
        return e.Length == 0 && lines.Count == 0;
    }

    /// <summary>
    /// Same text, ignoring case and spaces. A label written in front of the value is allowed ("PKG. B1_SB1_HYW_002"
    /// or "PKG_B1_SB1_HYW_002" for "B1_SB1_HYW_002"): the extra text must end with "." or ":", or be a short code and "_".
    /// </summary>
    public static bool SameField(string value, string expected)
    {
        var v = DocumentRegister.Normal(value);
        var e = DocumentRegister.Normal(expected);
        if (v == e) return true;
        if (e.Length == 0 || v.Length <= e.Length || !v.EndsWith(e, StringComparison.Ordinal)) return false;
        // The label: "PKG." / "PACKAGE NO:" (any text ending in "." or ":") or a short code joined by "_" ("PKG_").
        var label = v.Substring(0, v.Length - e.Length);
        return label[label.Length - 1] is '.' or ':' || Regex.IsMatch(label, "^[A-Z]{2,8}_$");
    }

    /// <summary>Both texts name the same control point ("CONTROL POINT 3", "DCP3").</summary>
    public static bool SameStage(string a, string b)
    {
        static string? N(string s) => Regex.Match(DocumentRegister.Normal(s), @"(?:CONTROLPOINT|DCP|CP)0*(\d+)") is { Success: true } m ? m.Groups[1].Value : null;
        return N(a) is { } n && n == N(b);
    }

    /// <summary>
    /// Where a field is on the title block: its real position read from the model (derived revision table fields point
    /// at the cell they came from), else the typical position for that field name in the profile's markup.boxes.
    /// </summary>
    private FieldBox? BoxFor(SnapshotElement e, string field, Dictionary<string, string> sources, List<string> names)
    {
        var real = sources.TryGetValue(field, out var src) ? src : field;
        if (e.FieldBoxes is { Count: > 0 } boxes)
        {
            var key = FieldKey(real);
            var hit = boxes.FirstOrDefault(kv => FieldKey(kv.Key) == key);
            if (hit.Value is not null) return hit.Value;
        }
        if (_profile.Get("$profile.markup.boxes") is not JsonObject typical) return null;
        var wanted = new List<string> { real, field };
        wanted.AddRange(names);
        if (field.StartsWith("RevisionTable.", StringComparison.OrdinalIgnoreCase)) wanted.Add("REVISION TABLE");
        foreach (var w in wanted)
        {
            var k = FieldKey(w);
            var hit = typical.FirstOrDefault(kv => FieldKey(kv.Key) == k);
            if (hit.Value is not null && FieldBox.From(hit.Value, approximate: true) is { } box) return box;
        }
        return null;
    }

    private static bool UsesRegister(string? template) =>
        template is not null && Placeholder.Matches(template).Cast<Match>().Any(m => !m.Groups["src"].Value.Trim().StartsWith("doc:", StringComparison.OrdinalIgnoreCase));

    private string Source(string template) => UsesRegister(template) ? "the " + RegisterLabel : "the model";

    /// <summary>
    /// Builds an expected value: "{Column}" is the register row's column, "{doc:Name}" a model value,
    /// "{Column|$profile.map}" looks the value up in a profile table (e.g. stage DCP2 → suffix "-2").
    /// A value with no entry in the table needs a person (review); a missing column or model value is "not checked".
    /// </summary>
    private string? Fill(string template, Dictionary<string, string>? row, ModelSnapshot model, out string? reason, out bool review, out string? missingKey)
    {
        reason = null; review = false; missingKey = null;
        if (ProjectProfile.IsReference(template.Trim()))
        {
            var key = template.Trim();
            if (!_profile.HasValue(key) || _profile.HasConflict(key)) { missingKey = key; return null; }
            return _profile.ResolveString(key);
        }
        string? why = null; bool needsReview = false; string? missingProfile = null;
        var text = Placeholder.Replace(template, m =>
        {
            if (why is not null || missingProfile is not null) return "";
            var src = m.Groups["src"].Value.Trim();
            string? value;
            if (src.StartsWith("doc:", StringComparison.OrdinalIgnoreCase))
            {
                var prop = src.Substring(4).Trim();
                if (!model.Document.TryGetValue(prop, out value) || value is null) { why = $"The add-in could not read {prop} for this file."; return ""; }
            }
            else if (row is null || !row.TryGetValue(src, out value))
            {
                why = $"The {RegisterLabel} has no '{src}' column."; return "";
            }
            if (!m.Groups["map"].Success) return value;
            var map = m.Groups["map"].Value.Trim();
            if (!_profile.HasValue(map) || _profile.Get(map) is not JsonObject table) { missingProfile = map; return ""; }
            var hit = table.FirstOrDefault(kv => DocumentRegister.Normal(kv.Key) == DocumentRegister.Normal(value));
            if (hit.Key is null)
            {
                needsReview = true;
                why = $"{src} is '{value}', which has no ending in the project settings (only {string.Join(", ", table.Select(kv => kv.Key))}). Check by eye.";
                return "";
            }
            return hit.Value?.ToString() ?? "";
        });
        if (missingProfile is not null) { missingKey = missingProfile; return null; }
        if (why is not null) { reason = why; review = needsReview; return null; }
        return text;
    }

    internal static string FieldKey(string s) => new string(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>The element's fields whose names match one of the names (case, spaces and punctuation ignored), in the order of the names.</summary>
    internal static List<KeyValuePair<string, string?>> FindFields(IReadOnlyDictionary<string, string?> fields, List<string> names)
    {
        var result = new List<KeyValuePair<string, string?>>();
        foreach (var n in names)
        {
            if (n.EndsWith("*"))
            {
                var prefix = FieldKey(n.TrimEnd('*'));
                // In name order, so TITLE1, TITLE2, TITLE3 read top to bottom whatever order the block holds them in.
                result.AddRange(fields.Where(kv => FieldKey(kv.Key).StartsWith(prefix, StringComparison.Ordinal))
                    .OrderBy(kv => kv.Key.Length).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                var key = FieldKey(n);
                var hit = fields.FirstOrDefault(kv => FieldKey(kv.Key) == key);
                if (hit.Key is not null) { result.Add(hit); break; }
            }
            if (result.Count > 0) break;
        }
        return result;
    }

    /// <summary>The value of one or more fields in one line: the filled ones, each different text once.</summary>
    internal static string OneLine(List<KeyValuePair<string, string?>> hits) =>
        string.Join(" ", hits.Select(h => h.Value?.Trim() ?? "").Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    private static string FullName(string shortName, CheckSpec c) =>
        (c.Properties ?? []).Append(c.Property).FirstOrDefault(p => p is not null && Short(p) == shortName) ?? shortName;

    /// <summary>A field for a summary line: "modelTitle" → "model title", "RevisionTable.LatestRev" → "latest revision in the revision table".</summary>
    private static string FieldWords(string p) =>
        p == "RevisionTable.LatestRev" ? "latest revision in the revision table" : RuleDescriber.Words(Short(p));

    private static string RuleDescriberField(string p) => p == "RevisionTable.LatestRow.*" ? "the revision table" : p;

    private static string Short(string property) =>
        ProjectProfile.IsReference(property) ? ProjectProfile.Strip(property).Split('.').Last() : property;

    /// <summary>
    /// What the checked block is called in messages: the splash screen (the one cover per model, found on the splash
    /// layout) or a drawing sheet's title block. The two are different things and must not share a name.
    /// </summary>
    private string BlockWord(CheckSpec c)
    {
        if (c.Target?.Where is { } w)
            foreach (var kv in w)
                if (!kv.Value.StartsWith("!", StringComparison.Ordinal) && (Describe(kv.Value) ?? "").IndexOf("SPLASH", StringComparison.OrdinalIgnoreCase) >= 0) return "splash screen";
        return c.Target?.Kind is null or "TitleBlock" ? "title block" : c.Target.Kind;
    }

    private static string FieldsNotFound(List<string> wanted, List<SnapshotElement> targets, string label)
    {
        var fields = targets.SelectMany(e => e.Props.Keys).Where(k => !k.StartsWith("_", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        return $"No field for {string.Join(", ", wanted.Select(w => RuleDescriber.Words(RuleDescriberField(w))))} was found on the {label}, so this was not checked. " +
               "Fields on it: " +
               (fields.Count == 0 ? "(none)" : string.Join(", ", fields.Where(k => k is not "Container" and not "Layout" and not "BlockName").Take(80)) + (fields.Count > 80 ? $" (+{fields.Count - 80} more)" : "")) + ".";
    }

    // ---------------- helpers ----------------

    private static bool CustomPropertiesUnread(ModelSnapshot model) =>
        model.Document.TryGetValue("CustomPropertiesRead", out var v) && string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Elements a check looks at. Null (with the reason) when the add-in did not read this kind of element.</summary>
    private List<SnapshotElement>? Targets(Selector? s, ModelSnapshot model, string? property, out string? why)
    {
        why = null;
        IEnumerable<SnapshotElement> q = model.Elements;
        if (s?.Kinds is { Count: > 0 } kinds)
        {
            bool Of(SnapshotElement e, string k) => e.Kind.Equals(k, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(k, StringComparer.OrdinalIgnoreCase) ?? false);
            if (!kinds.Any(k => model.Elements.Any(e => Of(e, k)) || model.Collections.ContainsKey("kinds." + k)))
            {
                why = $"The add-in did not read any {string.Join(", ", kinds)} elements from this model.";
                return null;
            }
            q = q.Where(e => kinds.Any(k => Of(e, k)));
        }
        else if (s?.Kind is { Length: > 0 } kind)
        {
            q = q.Where(e => e.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(kind, StringComparer.OrdinalIgnoreCase) ?? false));
            if (!model.Elements.Any(e => e.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(kind, StringComparer.OrdinalIgnoreCase) ?? false))
                && !model.Collections.ContainsKey("kinds." + kind))
            {
                why = $"The add-in did not read any {kind} elements from this model.";
                return null;
            }
        }
        else
        {
            q = q.Where(e => !NamedObjectKinds.Contains(e.Kind));
            if (property is not null) q = q.Where(e => e.Has(property));
        }
        if (s?.Category is { Length: > 0 } cat) q = q.Where(e => SameCategory(e.Category, cat));
        if (s?.Where is { Count: > 0 } where)
        {
            foreach (var kv in where)
            {
                // "!" in front: every element except those matching ("!$profile.splashScreen.match" = drawing sheets).
                var not = kv.Value.StartsWith("!", StringComparison.Ordinal);
                var wanted = not ? kv.Value.Substring(1).Trim() : kv.Value;
                var allowed = ProjectProfile.IsReference(wanted) ? _profile.ResolveList([wanted]) : [wanted];
                q = q.Where(e => allowed.Any(a => Wildcard(e.Get(kv.Key) ?? "", a)) != not);
            }
        }
        return q.ToList();
    }

    private static bool SameCategory(string? actual, string wanted)
    {
        if (actual is null) return false;
        string N(string s) { s = s.Trim().ToLowerInvariant(); return s.EndsWith("s") ? s.Substring(0, s.Length - 1) : s; }
        return N(actual) == N(wanted);
    }

    private static bool Wildcard(string value, string pattern) =>
        Regex.IsMatch(value, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);

    private string RealProperty(string property, out string? missingKey)
    {
        missingKey = null;
        if (!PropertyAliases.TryGetValue(property, out var key)) return property;
        if (!_profile.HasValue(key)) { missingKey = ProjectProfile.RefPrefix + key; return property; }
        return _profile.ResolveList([ProjectProfile.RefPrefix + key]).FirstOrDefault() ?? property;
    }

    private string? Resolve(string? value, out string? missingKey)
    {
        missingKey = null;
        if (!ProjectProfile.IsReference(value)) return value;
        if (!_profile.HasValue(value!) || _profile.HasConflict(value!)) { missingKey = value; return null; }
        return _profile.ResolveString(value);
    }

    private string Describe(string value) => ProjectProfile.IsReference(value) ? _profile.ResolveString(value) ?? value : value.Trim('^', '$');

    private static bool Matches(string value, string pattern) =>
        Regex.IsMatch(value, pattern, RegexOptions.None, TimeSpan.FromSeconds(2));

    /// <summary>Adds the corrected name from the naming scheme behind the pattern, or the rename template.</summary>
    private void Suggest(Finding f, string value, string pattern, FixSpec? fix, SnapshotElement? e = null, ModelSnapshot? model = null)
    {
        if (_schemesByRegex.TryGetValue(pattern, out var scheme) && value.Length > 0)
        {
            var d = scheme.Diagnose(value, _standards);
            if (d.Problems.Count > 0) f.Problem += " " + string.Join(" ", d.Problems);
            f.ShouldBe = $"built as {string.Concat(scheme.Fields.Select((x, i) => (i == 0 ? "" : x.Separator) + x.Name))}";
            if (!string.IsNullOrEmpty(d.SuggestedName) && d.SuggestedName != value && d.SuggestedName!.IndexOf('<') < 0)
            {
                f.Suggested = d.SuggestedName;
                f.Action = $"Rename it to {f.Suggested}.";
            }
            else if (e is not null)
            {
                // A default or free name ("Alignment - (1)"): the parts that are known, and in brackets what the team fills in.
                if (d.Fields.Count(x => !x.Ok && string.IsNullOrEmpty(x.Value)) >= 3)
                    f.Problem = $"'{value}' is a default or free name, not built with the project's naming codes.";
                f.Suggested = KnownParts(d, e, model);
                f.Action = $"Rename it to {f.Suggested}, with the parts in brackets filled in.";
            }
            return;
        }
        if (fix?.Template is { } t)
        {
            var template = _profile.ResolveString(t);
            if (!string.IsNullOrEmpty(template) && !ProjectProfile.IsTodo(JsonValue.Create(template))) f.Suggested = "Follow: " + template;
        }
    }

    /// <summary>"JCB_[TRN, UTI or DRA]_M_[EX or PR]_[function]_1B1_[number]": what the object, the file name and the profile's hints already say.</summary>
    private string KnownParts(NameDiagnosis d, SnapshotElement e, ModelSnapshot? model)
    {
        var hints = _profile.Get("$profile.naming.nameHints") as JsonObject;
        var types = _profile.Get("$profile.naming.typeByKind") as JsonObject;
        var inFile = Regex.Split(model?.FileName ?? "", "[-_ ]");
        var sb = new System.Text.StringBuilder();
        foreach (var p in d.Fields)
        {
            var allowed = NamingScheme.AllowedValues(p.Field, _standards, null);
            if (p.Field.Optional && string.IsNullOrEmpty(p.Value)) continue;
            string? known = p.Ok ? p.Value : null;
            if (known is null && allowed.Count > 0 && p.Suggestion is { } s && allowed.Contains(s)) known = s;
            if (known is null && hints?[p.Field.Name]?.ToString() is { Length: > 0 } hint) known = hint;
            if (known is null && p.Field.Name.Equals("Type", StringComparison.OrdinalIgnoreCase)) known = types?[e.Kind]?.ToString();
            if (known is null && allowed.Count > 0 && p.Field.Name.Equals("Location", StringComparison.OrdinalIgnoreCase)) known = inFile.FirstOrDefault(allowed.Contains);
            var word = p.Field.Name.Equals("Sequence", StringComparison.OrdinalIgnoreCase) ? "number" : p.Field.Name.ToLowerInvariant();
            var options = allowed.ToList();
            known ??= options.Count is >= 2 and <= 4 ? $"[{string.Join(", ", options.Take(options.Count - 1))} or {options[options.Count - 1]}]" : $"[{word}]";
            sb.Append(p.Field.Separator).Append(known);
        }
        return sb.ToString();
    }

    private static bool SameValue(string property, string actual, string expected)
    {
        if (string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (Utm(actual) is { } a && Utm(expected) is { } e) return a == e;
        if (Unit(actual) is { } ua && Unit(expected) is { } ue) return ua == ue;
        if (Point(actual) is { } pa && Point(expected) is { } pe)
            return pa.Length >= 2 && pe.Length >= 2 && Enumerable.Range(0, Math.Min(3, Math.Min(pa.Length, pe.Length))).All(i => Math.Abs(pa[i] - pe[i]) <= 0.01);
        return false;
    }

    /// <summary>"UTM84-38N", "EPSG:32638", "WGS 84 / UTM zone 38N" all mean zone 38 north.</summary>
    public static string? Utm(string s)
    {
        var m = Regex.Match(s, @"UTM\s*(?:84)?[-\s]*(?:zone\s*)?(\d{1,2})\s*([NS])\b", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.TrimStart('0') + m.Groups[2].Value.ToUpperInvariant();
        // "UTM-WGS84 Zone 40 North", "WGS 84 / UTM zone 40 North"
        m = Regex.Match(s, @"UTM\b.*?\bzone\s*(\d{1,2})\s*(N|S)(?:orth|outh)?\b", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.TrimStart('0') + m.Groups[2].Value.ToUpperInvariant();
        m = Regex.Match(s, @"(?:EPSG\s*:?\s*)?\b32([67])(\d{2})\b", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[2].Value.TrimStart('0') + (m.Groups[1].Value == "6" ? "N" : "S");
        return null;
    }

    private static string? Unit(string s) => s.Trim().ToLowerInvariant() switch
    {
        "mm" or "millimeter" or "millimeters" or "millimetre" or "millimetres" => "mm",
        "m" or "meter" or "meters" or "metre" or "metres" => "m",
        "cm" or "centimeter" or "centimeters" or "centimetre" or "centimetres" => "cm",
        "ft" or "feet" or "foot" or "decimal feet" => "ft",
        "in" or "inch" or "inches" => "in",
        _ => null,
    };

    private static double[]? Point(string s)
    {
        var parts = s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var nums = new List<double>();
        foreach (var p in parts) { if (!TryNumber(p, out var d)) return null; nums.Add(d); }
        return nums.ToArray();
    }

    private static bool TryNumber(string s, out double d) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    private static Finding NewFinding(SnapshotElement e, Rule rule) => new()
    {
        ElementId = e.Id, ElementName = e.Label, Category = e.Category, FixType = rule.Fix?.Type,
    };

    private static void Summarise(RuleResult r, int total, int fails, string what)
    {
        r.CheckedCount = total;
        r.FailCount = fails;
        if (total == 0) { Set(r, ResultStatus.Pass, "Nothing to check in this model."); return; }
        if (fails == 0) Set(r, ResultStatus.Pass, $"All {total} checked items comply.");
        else Set(r, ResultStatus.Fail, $"{fails} of {total} {what}.");
    }

    private static void Fail(RuleResult r, Finding f, int total, string message)
    {
        r.Findings.Add(f);
        r.FailCount = 1;
        r.CheckedCount = total;
        Set(r, ResultStatus.Fail, message);
    }

    private RuleResult NotInProfile(RuleResult r, string key) =>
        Set(r, ResultStatus.NotChecked, _profile.HasConflict(key)
            ? $"Project documents disagree on {ProjectProfile.Strip(key)}; choose a value in the standards review sheet."
            : $"The project profile has no value for {ProjectProfile.Strip(key)} yet.");

    private static RuleResult Set(RuleResult r, ResultStatus s, string message)
    {
        r.Status = s;
        r.Message = message;
        return r;
    }

    private static string Plural(string kind) => kind.EndsWith("s") ? kind : kind + "s";

    private static string Shorten(ICollection<string> values) =>
        values.Count <= 6 ? string.Join(", ", values) : string.Join(", ", values.Take(6)) + $" (+{values.Count - 6} more)";
}
