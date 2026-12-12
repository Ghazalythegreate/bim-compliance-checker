using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;

namespace BimChecker.Core.Engine;

public sealed class CheckOptions
{
    /// <summary>Run rules still marked "proposed" (not yet approved in the review sheet). They are labelled in the report.</summary>
    public bool IncludeProposed { get; set; } = true;
    /// <summary>Most findings listed per rule; the rest are counted.</summary>
    public int MaxFindingsPerRule { get; set; } = 500;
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
            if (rule.Platform != Platform.Any && rule.Platform != platform) continue;
            report.Results.Add(RunRule(rule, model));
        }
        return report;
    }

    public RuleResult RunRule(Rule rule, ModelSnapshot model)
    {
        var r = new RuleResult
        {
            Rule = rule,
            Expected = RuleDescriber.Describe(rule.Check),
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
                default: Set(r, ResultStatus.NotChecked, $"Check type '{c.Type}' is not supported yet."); break;
            }
        }
        catch (Exception ex)
        {
            Set(r, ResultStatus.NotChecked, "The check could not run: " + ex.Message);
        }

        if (r.Status == ResultStatus.Fail && rule.Automation == Automation.Assisted) r.Status = ResultStatus.Review;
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
            else Fail(r, new Finding { Problem = $"{prop} is {actual}; it must be {op} {e}.", Found = actual, FixType = r.Rule.Fix?.Type }, 1, $"{prop} is {actual}; limit {op} {e}.");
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
        int fails = 0;
        foreach (var e in targets)
        {
            var value = e.Get(prop) ?? "";
            if (regex.IsMatch(value)) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Found = value;
            f.FixProperty = prop;
            f.Problem = value == "" ? $"{prop} is empty." : $"{prop} '{value}' does not follow the convention.";
            Suggest(f, value, pattern!, rule.Fix);
            r.Findings.Add(f);
        }
        Summarise(r, targets.Count, fails, $"{Plural(c.Target?.Kind ?? "element")} where {prop} does not follow the convention");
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

        var targets = Targets(c.Target, model, null, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        if (CustomPropertiesUnread(model) && targets.Count > 0 && !targets.Any(e => props.Any(e.Props.ContainsKey)))
        { Set(r, ResultStatus.NotChecked, "The add-in does not read property sets / custom properties of these objects yet."); return; }
        int fails = 0;
        foreach (var e in targets)
        {
            var absent = props.Where(p => !e.Props.ContainsKey(p)).ToList();
            var empty = props.Where(p => e.Props.TryGetValue(p, out var v) && string.IsNullOrWhiteSpace(v)).ToList();
            if (absent.Count == 0 && empty.Count == 0) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            var parts = new List<string>();
            if (absent.Count > 0) parts.Add("missing parameter" + (absent.Count > 1 ? "s" : "") + ": " + string.Join(", ", absent));
            if (empty.Count > 0) parts.Add("empty: " + string.Join(", ", empty));
            f.Problem = string.Join("; ", parts);
            f.FixProperty = string.Join(", ", absent.Concat(empty));
            r.Findings.Add(f);
        }
        Summarise(r, targets.Count, fails, $"{Plural(c.Target?.Kind ?? "element")} with missing or empty parameters");
    }

    private void InList(RuleResult r, Rule rule, CheckSpec c, ModelSnapshot model, bool mustBeIn)
    {
        foreach (var v in c.Values ?? [])
            if (ProjectProfile.IsReference(v) && !_profile.HasValue(v)) { NotInProfile(r, v); return; }
        var values = _profile.ResolveList(c.Values).Select(v => v.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prop = RealProperty(c.Property ?? "Name", out var aliasMissing);
        if (aliasMissing is not null) { NotInProfile(r, aliasMissing); return; }

        var targets = Targets(c.Target, model, prop, out var why);
        if (targets is null) { Set(r, ResultStatus.NotChecked, why!); return; }
        int fails = 0, checkedCount = 0;
        foreach (var e in targets)
        {
            if (!e.Has(prop)) continue;
            checkedCount++;
            var value = (e.Get(prop) ?? "").Trim();
            bool inList = values.Contains(value);
            if (inList == mustBeIn) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Found = value;
            f.FixProperty = prop;
            f.Problem = mustBeIn
                ? $"{prop} is {(value == "" ? "empty" : $"'{value}'")}; allowed: {Shorten(values)}."
                : $"{prop} is '{value}', which is not allowed.";
            if (mustBeIn && values.Count == 1) f.Suggested = values.First();
            else if (rule.Fix?.Value is { } fv) f.Suggested = _profile.ResolveString(fv);
            r.Findings.Add(f);
        }
        if (checkedCount == 0 && targets.Count > 0) { Set(r, ResultStatus.NotChecked, $"No element has a '{prop}' value to check."); return; }
        Summarise(r, checkedCount, fails, mustBeIn ? $"items where {prop} is not an allowed value" : $"items where {prop} is not allowed");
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
        int fails = 0, checkedCount = 0;
        foreach (var e in targets)
        {
            var open = e.Get("OpenEnds");
            if (open is null) continue;
            checkedCount++;
            if (!TryNumber(open, out var n) || n <= 0) continue;
            fails++;
            if (r.Findings.Count >= _options.MaxFindingsPerRule) continue;
            var f = NewFinding(e, rule);
            f.Problem = n == 1 ? "One end is not connected." : $"{n} ends are not connected.";
            if (e.Get("OpenEndDetail") is { Length: > 0 } d) f.Problem += " " + d;
            r.Findings.Add(f);
        }
        if (checkedCount == 0 && targets.Count > 0) { Set(r, ResultStatus.NotChecked, "The add-in could not read connections."); return; }
        Summarise(r, checkedCount, fails, $"{Plural(c.Target?.Kind ?? "part")} with open ends");
    }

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
        { Set(r, ResultStatus.NotChecked, $"The add-in could not read {c.Collection}."); return; }
        var max = c.Max ?? 0;
        r.CheckedCount = items.Count;
        if (items.Count <= max) { Set(r, ResultStatus.Pass, $"{items.Count} {c.Collection} (limit {max})."); return; }
        foreach (var i in items.Take(_options.MaxFindingsPerRule))
            r.Findings.Add(new Finding
            {
                ElementId = i.Id, ElementName = i.ElementName ?? i.Name, Category = i.Category, Problem = i.Name,
                Suggested = i.Suggested, FixType = rule.Fix?.Type,
            });
        r.FailCount = items.Count;
        Set(r, ResultStatus.Fail, max == 0 ? $"{items.Count} found." : $"{items.Count} found; the limit is {max}.");
    }

    // ---------------- helpers ----------------

    private static bool CustomPropertiesUnread(ModelSnapshot model) =>
        model.Document.TryGetValue("CustomPropertiesRead", out var v) && string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Elements a check looks at. Null (with the reason) when the add-in did not read this kind of element.</summary>
    private List<SnapshotElement>? Targets(Selector? s, ModelSnapshot model, string? property, out string? why)
    {
        why = null;
        IEnumerable<SnapshotElement> q = model.Elements;
        if (s?.Kind is { Length: > 0 } kind)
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
                var allowed = ProjectProfile.IsReference(kv.Value) ? _profile.ResolveList([kv.Value]) : [kv.Value];
                q = q.Where(e => allowed.Any(a => Wildcard(e.Get(kv.Key) ?? "", a)));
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
    private void Suggest(Finding f, string value, string pattern, FixSpec? fix)
    {
        if (_schemesByRegex.TryGetValue(pattern, out var scheme) && value.Length > 0)
        {
            var d = scheme.Diagnose(value, _standards);
            if (d.Problems.Count > 0) f.Problem += " " + string.Join(" ", d.Problems);
            if (!string.IsNullOrEmpty(d.SuggestedName) && d.SuggestedName != value) f.Suggested = d.SuggestedName;
            return;
        }
        if (fix?.Template is { } t)
        {
            var template = _profile.ResolveString(t);
            if (!string.IsNullOrEmpty(template) && !ProjectProfile.IsTodo(JsonValue.Create(template))) f.Suggested = "Follow: " + template;
        }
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
    internal static string? Utm(string s)
    {
        var m = Regex.Match(s, @"UTM\s*(?:84)?[-\s]*(?:zone\s*)?(\d{1,2})\s*([NS])\b", RegexOptions.IgnoreCase);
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
