using BimChecker.Core.Profiles;

namespace BimChecker.Core.Rules;

public enum CoverageStatus
{
    /// <summary>The rule needs no project values.</summary>
    NoValuesNeeded,
    /// <summary>Every value the rule needs is in the profile.</summary>
    Supplied,
    /// <summary>Some values are in, some are missing.</summary>
    Partial,
    /// <summary>None of the values the rule needs are in the profile yet.</summary>
    Missing,
    /// <summary>Documents disagree about a value and nobody has chosen yet.</summary>
    Conflict,
    /// <summary>Ticked off for this project (BIM use not in scope or a per-rule tick).</summary>
    NotApplicable,
}

public sealed record RuleCoverageRow(
    Rule Rule,
    CoverageStatus Status,
    List<string> Supplied,
    List<string> Missing,
    List<string> Conflicts,
    /// <summary>Documents the supplied values came from, e.g. "PLN-000002 rev 04 Table 27".</summary>
    List<string> Sources);

/// <summary>
/// Gap report: for each rule, are the project values it needs supplied (and from which document), missing, or in conflict.
/// This is what turns "as per BEP" into an automatic check: a rule runs automatically once its values are Supplied.
/// </summary>
public static class RuleCoverage
{
    public static List<RuleCoverageRow> For(RuleSet ruleSet, ProjectProfile profile)
    {
        var rows = new List<RuleCoverageRow>();
        foreach (var rule in ruleSet.Rules)
        {
            var refs = RuleSetLoader.ProfileReferences(rule).Select(ProjectProfile.Strip).Distinct().ToList();
            var supplied = refs.Where(r => profile.HasValue(r) && !profile.HasConflict(r)).ToList();
            var conflicts = refs.Where(profile.HasConflict).ToList();
            var missing = refs.Except(supplied).Except(conflicts).ToList();
            var sources = supplied.Select(r => SourceOf(profile, r)).Where(s => s is not null).Select(s => s!).Distinct().ToList();

            CoverageStatus status;
            if (!Applicability.For(rule, profile).Applies) status = CoverageStatus.NotApplicable;
            else if (refs.Count == 0) status = CoverageStatus.NoValuesNeeded;
            else if (conflicts.Count > 0) status = CoverageStatus.Conflict;
            else if (missing.Count == 0) status = CoverageStatus.Supplied;
            else if (supplied.Count > 0) status = CoverageStatus.Partial;
            else status = CoverageStatus.Missing;
            rows.Add(new(rule, status, supplied, missing, conflicts, sources));
        }
        return rows;
    }

    /// <summary>"Document rev X, location" for a profile key, from the profile's _sources section.</summary>
    public static string? SourceOf(ProjectProfile profile, string key)
    {
        if (profile.Root[ProjectProfile.SourcesKey]?[ProjectProfile.Strip(key)] is not System.Text.Json.Nodes.JsonObject s) return null;
        var doc = s["document"]?.ToString();
        var rev = s["revision"]?.ToString();
        var loc = s["location"]?.ToString();
        return string.Join(", ", new[] { doc is null ? null : rev is null ? doc : $"{doc} rev {rev}", loc }.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>
    /// Every profile key the rule set needs, with the rules that need it, whether it is supplied or in conflict,
    /// and whether any rule that needs it applies to this project (keys only used by out-of-scope rules are not gaps).
    /// </summary>
    public static List<KeyCoverage> Keys(RuleSet ruleSet, ProjectProfile? profile) =>
        ruleSet.Rules
            .SelectMany(r => RuleSetLoader.ProfileReferences(r).Select(ProjectProfile.Strip).Distinct().Select(k => (k, r)))
            .GroupBy(t => t.k)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new KeyCoverage(g.Key, g.Select(t => t.r.Id).ToList(),
                          profile is not null && profile.HasValue(g.Key) && !profile.HasConflict(g.Key),
                          profile is not null && profile.HasConflict(g.Key),
                          g.Any(t => Applicability.For(t.r, profile).Applies)))
            .ToList();
}

public sealed record KeyCoverage(string Key, List<string> RuleIds, bool Supplied, bool Conflict, bool InScope);
