namespace BimChecker.Core.Rules;

/// <summary>Plain-language wording of checks and fixes, for review sheets and reports.</summary>
public static class RuleDescriber
{
    public static string Describe(CheckSpec? c)
    {
        if (c is null) return "Manual check by the reviewer.";
        var target = DescribeTarget(c.Target);
        string List(List<string>? v) => v is null ? "" : string.Join(", ", v);
        var only = c.DocumentWhere is { Count: > 0 } dw ? " Only for files where " + string.Join(" and ", dw.Select(kv => $"{kv.Key} matches {kv.Value}")) + "." : "";
        return c.Type switch
        {
            CheckTypes.PropertyRequired => $"{target}: '{List(c.Properties ?? (c.Property is null ? null : [c.Property]))}' must be filled in.",
            CheckTypes.PropertyPattern => $"{target}: {c.Property} must match {c.Pattern}.",
            CheckTypes.PropertyInList => $"{target}: {c.Property} must be one of [{List(c.Values)}].",
            CheckTypes.PropertyNotInList => $"{target}: {c.Property} must not be [{List(c.Values)}].",
            CheckTypes.LayerMapping => $"{target}: each object must be on the layer set for it in the project profile.",
            CheckTypes.Connectivity => $"{target}: every part must be connected (no open ends or loose parts).",
            CheckTypes.NoDuplicates => $"{target}: no duplicated or overlapping elements.",
            CheckTypes.DocumentValue => $"Model {c.Property} must be {(c.Expected == "" ? "empty (not set)" : c.Expected ?? c.Pattern)}.",
            CheckTypes.CollectionContains => $"Model must contain {c.Collection}: [{List(c.Values)}].",
            CheckTypes.CollectionMaxCount => $"Model may have at most {c.Max} {c.Collection}.",
            CheckTypes.FieldMatch when c.Property is null && c.Properties is null => "The model must be listed in the project's register (MIDP).",
            CheckTypes.FieldMatch when c.Expected is null && c.Values is null => $"{target}: '{List(c.Properties ?? [c.Property!])}' must be filled in.",
            CheckTypes.FieldMatch => $"{target}: {c.Property} must be {c.Expected ?? "one of [" + List(c.Values) + "]"}{(c.Expected is not null && c.Values is not null ? " and one of [" + List(c.Values) + "]" : "")}.",
            _ => $"Unknown check '{c.Type}'.",
        } + only;
    }

    public static string Describe(FixSpec? f)
    {
        if (f is null) return "";
        var text = f.Type switch
        {
            FixTypes.Rename => $"Suggest new name from {f.Template ?? "the naming convention"}.",
            FixTypes.SetProperty => $"Suggest {f.Property} = {f.Value ?? "(value to confirm)"}.",
            FixTypes.MoveToLayer => "Suggest moving to the correct layer.",
            FixTypes.Remove => "Suggest removing / purging.",
            FixTypes.Highlight => "Highlight and snapshot for the reviewer.",
            FixTypes.Instruction => "",
            _ => f.Type,
        };
        if (f.Snapshot && f.Type != FixTypes.Highlight) text += " Snapshot attached.";
        return string.Join(" ", new[] { text, f.Instruction }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
    }

    private static string DescribeTarget(Selector? s)
    {
        if (s is null) return "All elements";
        var parts = new List<string>();
        if (s.Kind is not null) parts.Add(s.Kind);
        if (s.Category is not null) parts.Add($"in {s.Category}");
        if (s.Where is { Count: > 0 }) parts.Add("where " + string.Join(", ", s.Where.Select(kv => $"{kv.Key}={kv.Value}")));
        return parts.Count == 0 ? "All elements" : string.Join(" ", parts);
    }
}
