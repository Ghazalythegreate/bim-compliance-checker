using BimChecker.Core.Rules;

namespace BimChecker.Importer;

/// <summary>A profile value a proposed rule depends on, for the BIM manager to fill in from the BEP.</summary>
public sealed record ProfileKey(string Key, string Description, string Example);

public sealed record RuleProposal(List<Rule> Rules, List<ProfileKey> ProfileKeys, List<string> Warnings);

public interface IRuleProposer
{
    Task<RuleProposal> ProposeAsync(IReadOnlyList<ChecklistItem> items, CancellationToken ct = default);
}

public static class RuleIds
{
    /// <summary>Stable, readable id: CHECKLISTPREFIX-SHEET-REF, e.g. "KSIA-C3D-1.9" or "C3DUTIL-STORM-R12".</summary>
    public static string For(ChecklistItem item, string prefix)
    {
        var reference = item.Ref is { Length: > 0 } r ? r.Replace(' ', '_') : $"R{item.Row}";
        return $"{prefix}-{SheetCode(item.Sheet, prefix)}-{reference}";
    }

    private static readonly HashSet<string> SheetStopWords =
        new(StringComparer.OrdinalIgnoreCase) { "qa", "qc", "checklist", "check", "list", "model", "sheet", "template" };

    /// <summary>"KSIADC_REVIT QA Checklist" with prefix KSIA becomes "REVIT"; "Storm" becomes "STORM".</summary>
    public static string SheetCode(string sheet, string prefix)
    {
        var tokens = System.Text.RegularExpressions.Regex.Split(sheet, "[^A-Za-z0-9]+")
            .Where(t => t.Length > 0 && !SheetStopWords.Contains(t)
                        && !t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToList();
        var code = string.Concat(tokens).ToUpperInvariant();
        if (code.Length == 0) code = new string(sheet.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return code.Length > 10 ? code[..10] : code;
    }

    public static string PrefixFor(string checklistName)
    {
        var letters = new string(checklistName.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return letters.Length > 8 ? letters[..8] : letters;
    }

    public static Severity ParseSeverity(string? importance) => importance?.Trim().ToLowerInvariant() switch
    {
        "high" or "critical" or "h" => Severity.High,
        "low" or "l" => Severity.Low,
        _ => Severity.Medium,
    };

    public static Platform GuessPlatform(ChecklistItem item)
    {
        var text = $"{item.Checklist} {item.Sheet} {item.SheetContext}".ToLowerInvariant();
        if (text.Contains("revit")) return Platform.Revit;
        if (text.Contains("c3d") || text.Contains("civil")) return Platform.Civil3D;
        return Platform.Any;
    }

    public static RuleSource SourceOf(ChecklistItem item) => new()
    {
        Checklist = item.Checklist,
        Sheet = item.Sheet,
        Ref = item.Ref ?? $"row {item.Row}",
        Text = item.FullText,
    };
}

/// <summary>
/// Works without AI or internet: every checklist line becomes a manual rule the reviewer can upgrade.
/// </summary>
public sealed class OfflineRuleProposer(string prefix) : IRuleProposer
{
    public Task<RuleProposal> ProposeAsync(IReadOnlyList<ChecklistItem> items, CancellationToken ct = default)
    {
        var rules = items.Select(i => new Rule
        {
            Id = RuleIds.For(i, prefix),
            Title = i.Title,
            Description = i.Description,
            Category = i.Category,
            Platform = RuleIds.GuessPlatform(i),
            Severity = RuleIds.ParseSeverity(i.Importance),
            Automation = Automation.Manual,
            Source = RuleIds.SourceOf(i),
            Rationale = "Imported offline; review and add an automated check if possible.",
        }).ToList();
        return Task.FromResult(new RuleProposal(rules, [], []));
    }
}
