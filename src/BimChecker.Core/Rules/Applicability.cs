using BimChecker.Core;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Rules;

public sealed record RuleApplicability(bool Applies, string? Reason, bool IsOverride);

/// <summary>
/// Decides which rules apply to a project. The project profile holds:
/// <code>
/// "scope": {
///   "bimUses": ["designAuthoring", "3dCoordination", "drawingProduction"],
///   "stages": ["main"],          // add "preSubmission" for the final, workflow 2 run
///   "rules": { "KSIA-REVIT-5.22": { "applies": false, "reason": "No 4D on this project" } }
/// }
/// </code>
/// A per-rule tick wins; otherwise a rule tagged with BIM uses applies only if the project has one of them.
/// Rules that do not apply are reported as "Not applicable" with the reason and left out of the score.
/// </summary>
public static class Applicability
{
    public static RuleApplicability For(Rule rule, ProjectProfile? profile)
    {
        // Rule ids contain dots ("KSIA-REVIT-5.22"), so index the rules object directly instead of using a dotted path.
        if (profile?.Get("scope.rules") is JsonObject ruleTicks && ruleTicks[rule.Id] is JsonObject o && o["applies"] is JsonValue v && v.TryGetValue<bool>(out var applies))
            return new(applies, o["reason"]?.ToString() ?? (applies ? "Ticked on for this project" : "Ticked off for this project"), true);

        // Stage: a pre-submission rule is off until the project turns that stage on.
        var stage = string.IsNullOrEmpty(rule.Stage) ? QcStages.Main : rule.Stage!;
        if (stage != QcStages.Main)
        {
            var stages = (profile?.Get("scope.stages") as JsonArray)?.Select(n => n?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (stages is null || !stages.Contains(stage))
                return new(false, $"{(QcStages.Descriptions.TryGetValue(stage, out var d) ? d : stage)}: off for this run", false);
        }

        if (rule.BimUses is not { Count: > 0 } uses) return new(true, null, false);
        var projectUses = profile?.Get("scope.bimUses") as JsonArray;
        if (projectUses is null) return new(true, null, false); // scope not set: everything applies

        var selected = projectUses.Select(n => n?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (uses.Any(selected.Contains)) return new(true, null, false);
        return new(false, $"BIM use not in project scope: {string.Join(", ", uses)}", false);
    }

    /// <summary>Summary for a whole rule set: how many rules apply and why the others do not.</summary>
    public static (int Applies, int NotApplicable) Count(RuleSet ruleSet, ProjectProfile? profile)
    {
        int a = 0, n = 0;
        foreach (var r in ruleSet.Rules) { if (For(r, profile).Applies) a++; else n++; }
        return (a, n);
    }
}
