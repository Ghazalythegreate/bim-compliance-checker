using System.Text.RegularExpressions;

namespace BimChecker.Core.Rules;

/// <summary>
/// Plain-language wording of checks and fixes, for the checker window, review sheets and reports.
/// Never shows profile references ($profile...), templates ({Column}) or regular expressions: those are
/// turned into words ("the project's layer naming convention", "the MIDP 'Description'").
/// </summary>
public static class RuleDescriber
{
    /// <summary>What the rule expects, in plain words. A rule's own description wins over the generated text.</summary>
    public static string Describe(Rule rule) =>
        !string.IsNullOrWhiteSpace(rule.Description) ? rule.Description!.Trim() : Describe(rule.Check);

    public static string Describe(CheckSpec? c)
    {
        if (c is null) return "Manual check by the reviewer.";
        var target = DescribeTarget(c.Target);
        var prop = Field(c.Property ?? "Name");
        var only = c.DocumentWhere is { Count: > 0 } dw ? " Only for files where " + string.Join(" and ", dw.Select(kv => kv.Value.StartsWith("$", StringComparison.Ordinal) ? $"the {Words(kv.Key)} follows {Friendly(kv.Value)}" : $"the {Words(kv.Key)} is {Simple(kv.Value)}")) + "." : "";
        return c.Type switch
        {
            CheckTypes.PropertyRequired => $"{target}: {Join((c.Properties ?? (c.Property is null ? [] : [c.Property])).Select(Field))} must be filled in.",
            CheckTypes.PropertyPattern => $"{target}: the {prop} must follow {Friendly(c.Pattern)}.",
            CheckTypes.PropertyInList => $"{target}: the {prop} must be {Allowed(c.Values)}.",
            CheckTypes.PropertyNotInList => $"{target}: the {prop} must not be {Join(c.Values ?? [], "or")}.",
            CheckTypes.LayerMapping => $"{target}: each object must be on the layer set for it in the project settings.",
            CheckTypes.Connectivity => $"{target}: every part must be connected (no open ends or loose parts).",
            CheckTypes.NoDuplicates => $"{target}: no duplicated or overlapping elements.",
            CheckTypes.DocumentValue => $"The model's {Words(c.Property ?? "value")} must be {(c.Expected == "" ? "empty (not set)" : c.Expected is not null ? Friendly(c.Expected) : "in the required format")}.",
            CheckTypes.CollectionContains => $"The model must contain these {Words(c.Collection ?? "items")}: {Join((c.Values ?? []).Select(v => v.StartsWith("$", StringComparison.Ordinal) ? Friendly(v) : v))}.",
            CheckTypes.CollectionMaxCount => $"The model may have at most {c.Max} {Words(c.Collection ?? "items")}.",
            CheckTypes.FieldMatch when c.Property is null && c.Properties is null => "The model must be listed in the project's register (MIDP).",
            CheckTypes.FieldMatch when c.Expected is null && c.Values is null && c.Pattern is null && c.MaxLineLength is null =>
                $"{target}: {Join((c.Properties ?? [c.Property!]).Select(Field))} must be filled in.",
            CheckTypes.FieldMatch => $"{target}: the {prop} field must " + string.Join(", and ", FieldMatchParts(c)) + "." +
                (c.RegisterKey is not null ? $" Each one is looked up in the MIDP by its {Field(c.RegisterKey)}." : ""),
            _ => $"Unknown check '{c.Type}'.",
        } + only;
    }

    public static string Describe(FixSpec? f)
    {
        if (f is null) return "";
        var text = f.Type switch
        {
            FixTypes.Rename => "The suggested name is in the 'Suggested fix' column.",
            FixTypes.SetProperty => f.Value is { Length: > 0 } v && !v.StartsWith("$", StringComparison.Ordinal)
                ? $"Set {Field(f.Property ?? "the value")} to '{v}'." : "",
            FixTypes.MoveToLayer => "Move the objects to the correct layer.",
            FixTypes.Remove => "Remove or purge the items.",
            FixTypes.Highlight => "The items are highlighted with a snapshot for the reviewer.",
            _ => "",
        };
        if (f.Snapshot && f.Type != FixTypes.Highlight) text += " A snapshot is attached.";
        return string.Join(" ", new[] { f.Instruction, text }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
    }

    private static string DescribeTarget(Selector? s)
    {
        if (s is null) return "All elements";
        if (s.Where is { } w && w.Values.Any(v => v.IndexOf("splash", StringComparison.OrdinalIgnoreCase) >= 0))
            return w.Values.Any(v => v.StartsWith("!", StringComparison.Ordinal)) ? "Drawing title blocks (not the splash screen)" : "Splash screen";
        var kind = s.Kinds is { Count: > 0 } ks
            ? string.Join(", ", ks.Select((k, i) => i == 0 ? KindWords(k) : KindWords(k).ToLowerInvariant()))
            : s.Kind is null ? "Elements" : KindWords(s.Kind);
        return s.Category is null ? kind : $"{kind} in {s.Category}";
    }

    private static string KindWords(string kind) => kind switch
    {
        "TitleBlock" => "Title blocks",
        "Civil3DObject" => "Civil 3D objects (surfaces, alignments, profiles, corridors, networks)",
        "Layer" => "Layers",
        "Family" => "Families",
        "FamilyInstance" => "Family instances",
        _ => Words(kind) is var w && w.EndsWith("s") ? Cap(w) : Cap(w) + "s",
    };

    /// <summary>"^2D$" → "2D"; anything more complex goes through <see cref="Friendly"/>.</summary>
    private static string Simple(string pattern)
    {
        var m = Regex.Match(pattern, @"^\^?([A-Za-z0-9 ]+)\$?$");
        if (m.Success) return m.Groups[1].Value;
        m = Regex.Match(pattern, @"^\^?\(\??:?([A-Za-z0-9 |]+)\)\$?$");
        if (m.Success) return Join(m.Groups[1].Value.Split('|'), "or");
        return Friendly(pattern);
    }

    /// <summary>A profile reference, template or pattern in words.</summary>
    internal static string Friendly(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "the required value";
        var v = value!.Trim();
        var cmp = Regex.Match(v, @"^(<=|>=|<|>|=)\s*(.+)$");
        if (cmp.Success)
            return cmp.Groups[1].Value switch { "<=" => "at most ", ">=" => "at least ", "<" => "less than ", ">" => "more than ", _ => "" } + Friendly(cmp.Groups[2].Value);
        if (v.StartsWith("$profile.", StringComparison.Ordinal))
        {
            var key = v.Substring("$profile.".Length);
            return key switch
            {
                "naming.layer" => "the project's layer naming convention",
                "naming.layerList" => "a layer in the project's approved layer list (Layer Database and New Layers Log)",
                "naming.c3dObject" => "the project's Civil 3D object naming convention",
                "naming.family" => "the project's family naming convention",
                "naming.file" => "the project's file naming convention",
                "naming.workset" => "the project's workset naming convention",
                "coordinates.system" => "the project coordinate system",
                "splashScreen.titlePattern" => "the drawing title convention (SECTION <WBS 1>-<WBS 2 name>_<WBS 1>- <model title>, e.g. SECTION 1B1-ROADS AND HIGHWAYS_1B1- ROAD ALIGNMENT 3D MODEL)",
                "titleBlock.sheetPattern" => "the sheet number form 'n OF m' (e.g. 1 OF 2)",
                "titleBlock.scalePattern" => "a real scale (e.g. 1:250), AS SHOWN or NTS",
                _ when key.StartsWith("naming.", StringComparison.Ordinal) => $"the project's {Words(key.Split('.').Last())} naming convention",
                _ => "the project's " + Words(key.Split('.').Last()),
            };
        }
        if (v.Contains('{')) return Template(v);
        if (v.StartsWith("^") || v.EndsWith("$") || Regex.IsMatch(v, @"[\\\[\]\(\)\|\*\+\?]")) return "the required format";
        return $"'{v}'";
    }

    /// <summary>"{Number}{Current Design Stage|$profile.splashScreen.stageSuffix}" → "the MIDP 'Number', then the stage ending for the MIDP 'Current Design Stage'".</summary>
    internal static string Template(string t)
    {
        var parts = new List<string>();
        foreach (Match m in Regex.Matches(t, @"\{([^}]*)\}|([^{]+)"))
        {
            if (m.Groups[2].Success) { if (m.Groups[2].Value.Trim().Length > 0) parts.Add($"'{m.Groups[2].Value.Trim()}'"); continue; }
            var inner = m.Groups[1].Value;
            var bar = inner.IndexOf('|');
            if (inner.StartsWith("doc:", StringComparison.OrdinalIgnoreCase))
                parts.Add("the model's " + Words(inner.Substring(4)));
            else if (bar > 0)
                parts.Add($"the {Words(inner.Substring(bar + 1).Split('.').Last())} for the MIDP '{inner.Substring(0, bar)}'");
            else
                parts.Add($"the MIDP '{inner}'");
        }
        return parts.Count == 0 ? $"'{t}'" : string.Join(", then ", parts);
    }

    private static List<string> FieldMatchParts(CheckSpec c)
    {
        var parts = new List<string>();
        if (c.Expected is not null)
            parts.Add((c.Compare ?? "").Trim().ToLowerInvariant() switch
            {
                "folder" => "appear in the model's folder path as " + Template(c.Expected),
                "lines" => "match " + Template(c.Expected) + " (the title's lines, split at the \"_\")",
                _ => "match " + Template(c.Expected),
            });
        if (c.Values is not null) parts.Add("be " + Allowed(c.Values));
        if (c.Pattern is not null) parts.Add("follow " + Friendly(c.Pattern));
        if (c.MaxLineLength is int max) parts.Add($"have no line longer than {max} characters");
        return parts;
    }

    private static string Allowed(List<string>? values)
    {
        if (values is null || values.Count == 0) return "an allowed value";
        if (values.Any(v => v.StartsWith("$", StringComparison.Ordinal)))
        {
            var refs = values.Where(v => v.StartsWith("$", StringComparison.Ordinal)).Select(Friendly).ToList();
            var plain = values.Where(v => !v.StartsWith("$", StringComparison.Ordinal)).ToList();
            return "one of " + string.Join(" or ", refs) + (plain.Count > 0 ? $" (also allowed: {Join(plain)})" : "");
        }
        return values.Count > 10 ? $"one of the {values.Count} allowed values" : "one of: " + Join(values);
    }

    /// <summary>A field name for people: profile alias lists become their last word ("author"), RevisionTable.LatestRow.* becomes "latest revision row".</summary>
    private static string Field(string p)
    {
        if (p.StartsWith("RevisionTable.LatestRow.", StringComparison.Ordinal))
        {
            var col = p.Substring("RevisionTable.LatestRow.".Length);
            return col == "*" ? "every cell of the latest revision row" : $"the latest revision row's {col}";
        }
        if (p == "RevisionTable.LatestRev") return "latest revision in the revision table";
        if (p.StartsWith("$profile.", StringComparison.Ordinal)) return Words(p.Split('.').Last());
        return p;
    }

    private static string Join(IEnumerable<string> items, string last = "and")
    {
        var l = items.ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + $" {last} " + l[l.Count - 1];
    }

    /// <summary>"softwareVersion" → "software version", "CoordinateSystem" → "coordinate system".</summary>
    internal static string Words(string s) =>
        Regex.Replace(s.Replace('_', ' '), "(?<=[a-z0-9])(?=[A-Z])", " ").ToLowerInvariant().Trim();

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
}
