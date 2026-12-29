namespace BimChecker.Core.Engine;

/// <summary>
/// The explanation panel's text: what is there, what it should be and where that comes from, what to do, with this
/// file's real values. General rule wording is used only when a check has nothing more precise, and never with templates.
/// </summary>
public static class FindingText
{
    /// <summary>One finding in plain lines.</summary>
    public static List<string> Explain(Finding f, RuleResult r)
    {
        var x = new List<string>();
        if (!string.IsNullOrEmpty(f.ElementName)) x.Add(f.ElementName + (string.IsNullOrEmpty(f.Category) ? "" : $" ({f.Category})"));
        var on = f.On ?? "model";
        if (f.Found is { } found && f.On is not null)
            x.Add($"On the {on}: {(found.Length == 0 ? "empty" : found)}{(f.FixProperty is { Length: > 0 } p && on != "model" ? $" ({Field(p)})" : "")}");
        else x.Add("Found: " + f.Problem);
        var should = f.ShouldBe ?? r.Expected;
        if (!string.IsNullOrEmpty(should) && !Template(should!)) x.Add("Should be: " + should);
        var action = f.Action ?? (string.IsNullOrEmpty(f.Suggested) ? r.Rule.Fix?.Instruction : f.Suggested);
        if (!string.IsNullOrEmpty(action) && !Template(action!)) x.Add("What to do: " + action);
        if (!string.IsNullOrEmpty(f.Confirm)) x.Add("Team to confirm: " + f.Confirm);
        if (f.Level is not null) x.Add("Level: " + Reference.FindingLevels.NameOf(f.Level) + (f.Level == Reference.FindingLevels.Minor ? ". If it is right as it is, write why in the Justification column." : ""));
        return x;
    }

    /// <summary>The whole panel: the selected finding, or with none selected the check's outcome with its first findings.</summary>
    public static List<string> Panel(RuleResult r, Finding? picked)
    {
        var lines = new List<string>();
        if (picked?.Explanation is { Count: > 0 } why)
        {
            lines.AddRange(why);
            // A name finding asks its own question in its lines.
            if (!string.IsNullOrEmpty(picked.Confirm) && !why.Any(l => l.StartsWith("Question: ", StringComparison.Ordinal))) lines.Add("Team to confirm: " + picked.Confirm);
            lines.Add("");
            lines.Add("────────");
            lines.Add("");
        }
        lines.Add(r.Rule.Id + "  " + r.Rule.Title);
        lines.Add("");
        lines.Add("Outcome: " + r.Message);
        if (picked is null && r.Findings.Count > 0)
        {
            const int most = 5;
            lines.Add("");
            foreach (var f in r.Findings.Take(most))
                lines.Add("- " + (string.IsNullOrEmpty(f.ElementName) || f.On is not null ? "" : f.ElementName + ": ") + f.Problem);
            if (r.Findings.Count > most) lines.Add($"- and {Math.Max(r.FailCount, r.Findings.Count) - most} more in the list");
            lines.Add("");
            lines.Add("Click a line above to see what it should be and what to do.");
        }
        else if (r.Findings.Count == 0 && !string.IsNullOrEmpty(r.Expected) && !Template(r.Expected!)) { lines.Add(""); lines.Add("What is checked: " + r.Expected); }
        if (r.FailCount > r.Findings.Count && r.Findings.Count > 0) { lines.Add(""); lines.Add($"Showing the first {r.Findings.Count} of {r.FailCount}."); }
        lines.Add("");
        lines.Add($"Source: {r.Rule.Source.Checklist}{(r.Rule.Source.Ref is null ? "" : " " + r.Rule.Source.Ref)}");
        lines.Add(r.Rule.Source.Text);
        return lines;
    }

    private static bool Template(string s) => s.IndexOf('<') >= 0 || s.IndexOf('{') >= 0 || s.Contains("$profile");

    private static string Field(string p) => p == RevisionTable.LatestRev ? "latest row of the revision table" : p;
}
