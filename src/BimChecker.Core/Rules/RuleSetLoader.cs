using System.Text.Json;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Rules;

public sealed record ValidationIssue(string RuleId, string Message, bool IsError);

public static class RuleSetLoader
{
    public static RuleSet Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>
    /// The rule set file for a checking tool ("splash", "titleblocks", "model", "graphical", "nongraphical") in a folder, e.g. the
    /// HSR folder holding hsr-general.rules.json, hsr-splash.rules.json... Null when none has that tool.
    /// </summary>
    public static string? FindTool(string folder, string tool)
    {
        foreach (var f in Directory.GetFiles(folder, "*.rules.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { if (string.Equals(Load(f).Tool, tool, StringComparison.OrdinalIgnoreCase)) return f; }
            catch (Exception) { /* not a rule set */ }
        }
        return null;
    }

    /// <summary>
    /// Rule set files replaced by newer ones: test version 9 split hsr-qa.rules.json into one file per tool, and 9.1
    /// moved hsr-general.rules.json into the model, graphical and non-graphical rule sets.
    /// </summary>
    public static readonly IReadOnlyList<string> RetiredFiles = ["hsr-qa.rules.json", "hsr-general.rules.json"];

    /// <summary>
    /// The files in the add-ins' rules folder and its sub-folders, without the install backups ("backup-..." folders
    /// hold old copies the installer kept, which must never be picked by mistake).
    /// </summary>
    public static List<string> FilesIn(string folder, string pattern = "*.*")
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, pattern, SearchOption.AllDirectories)
            .Where(f => !InBackup(folder, f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>True when the file sits in a "backup-..." folder under <paramref name="root"/> (or anywhere, with no root).</summary>
    public static bool InBackup(string? root, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var stop = root is null ? null : Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (dir.Length > 0 && !string.Equals(dir, stop, StringComparison.OrdinalIgnoreCase))
        {
            if (Path.GetFileName(dir).StartsWith("backup-", StringComparison.OrdinalIgnoreCase)) return true;
            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) break;
            dir = parent;
        }
        return false;
    }

    /// <summary>Why a rule set file should not be used, or null: an old copy from a backup folder, or a retired file.</summary>
    public static string? RetiredReason(string path)
    {
        var name = Path.GetFileName(path);
        if (RetiredFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"{name} is an old rule set: it is replaced by one rule set per check (splash screen, title blocks, model, graphical and non-graphical elements). Open the check's own tab, command or button, or pick its rule set.";
        if (InBackup(null, path))
            return $"{name} is an old copy from an install backup folder ({Path.GetFileName(Path.GetDirectoryName(path))}). Pick the rule set in the Rules folder itself.";
        return null;
    }

    public static RuleSet Parse(string json) =>
        JsonSerializer.Deserialize<RuleSet>(json, RuleSet.JsonOptions)
        ?? throw new InvalidDataException("Rule set file is empty.");

    public static void Save(RuleSet ruleSet, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(ruleSet, RuleSet.JsonOptions));

    private static readonly System.Text.RegularExpressions.Regex ProfileRefRegex =
        new(@"\$profile\.[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Every "$profile." reference used anywhere in the rule set (including inside "&lt;= $profile.x" and templates).</summary>
    public static IEnumerable<string> ProfileReferences(RuleSet ruleSet) => ruleSet.Rules.SelectMany(ProfileReferences);

    /// <summary>The "$profile." references one rule uses.</summary>
    public static IEnumerable<string> ProfileReferences(Rule rule)
    {
        var c = rule.Check;
        var f = rule.Fix;
        var candidates = new List<string?> { c?.Pattern, c?.Expected, c?.Property, f?.Template, f?.Value };
        if (c?.Values is not null) candidates.AddRange(c.Values);
        if (c?.Properties is not null) candidates.AddRange(c.Properties);
        if (c?.Target?.Where is not null) candidates.AddRange(c.Target.Where.Values);
        if (c?.DocumentWhere is not null) candidates.AddRange(c.DocumentWhere.Values);
        foreach (var s in candidates)
            if (s is not null)
                foreach (System.Text.RegularExpressions.Match m in ProfileRefRegex.Matches(s))
                    yield return m.Value;
    }

    /// <summary>
    /// Checks a rule set is well-formed: unique ids, known check / fix types, required fields per check type,
    /// compilable regexes, and (if a profile is given) that every profile reference resolves.
    /// </summary>
    public static List<ValidationIssue> Validate(RuleSet ruleSet, ProjectProfile? profile = null)
    {
        var issues = new List<ValidationIssue>();
        void Error(Rule r, string m) => issues.Add(new(r.Id, m, true));
        void Warn(Rule r, string m) => issues.Add(new(r.Id, m, false));

        foreach (var dup in ruleSet.Rules.GroupBy(r => r.Id).Where(g => g.Count() > 1))
            issues.Add(new(dup.Key, $"Duplicate rule id ({dup.Count()} rules).", true));

        foreach (var rule in ruleSet.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Source.Text)) Warn(rule, "Source text is empty; the rule is not traceable to the checklist.");

            if (rule.Automation == Automation.Manual)
            {
                if (rule.Check is not null) Warn(rule, "Manual rule has a check; it will be ignored.");
            }
            else if (rule.Check is null)
            {
                // An assisted rule may be evidence-only: no check, but a snapshot for the reviewer.
                bool evidenceOnly = rule.Automation == Automation.Assisted && rule.Fix is { Snapshot: true };
                if (!evidenceOnly) Error(rule, $"{rule.Automation} rule has no check (assisted rules without a check must take a snapshot).");
            }

            if (rule.Check is { } c)
            {
                if (!CheckTypes.All.Contains(c.Type)) Error(rule, $"Unknown check type '{c.Type}'.");
                switch (c.Type)
                {
                    case CheckTypes.PropertyRequired when c.Properties is not { Count: > 0 } && c.Property is null:
                        Error(rule, "property_required needs 'properties' or 'property'."); break;
                    case CheckTypes.PropertyPattern when c.Property is null || c.Pattern is null:
                        Error(rule, "property_pattern needs 'property' and 'pattern'."); break;
                    case CheckTypes.PropertyInList or CheckTypes.PropertyNotInList when c.Property is null || c.Values is not { Count: > 0 }:
                        Error(rule, $"{c.Type} needs 'property' and 'values'."); break;
                    case CheckTypes.DocumentValue when c.Property is null || (c.Expected is null && c.Pattern is null):
                        Error(rule, "document_value needs 'property' and 'expected' or 'pattern'."); break;
                    case CheckTypes.CollectionContains when c.Collection is null || c.Values is not { Count: > 0 }:
                        Error(rule, "collection_contains needs 'collection' and 'values'."); break;
                    case CheckTypes.CollectionMaxCount when c.Collection is null || c.Max is null:
                        Error(rule, "collection_max_count needs 'collection' and 'max'."); break;
                    case CheckTypes.Connectivity or CheckTypes.LayerMapping or CheckTypes.NoDuplicates when c.Target?.Kind is null:
                        Error(rule, $"{c.Type} needs 'target.kind'."); break;
                }

                if (c.Pattern is { } p && !ProjectProfile.IsReference(p))
                {
                    try { _ = new System.Text.RegularExpressions.Regex(p); }
                    catch (ArgumentException ex) { Error(rule, $"Invalid regex: {ex.Message}"); }
                }
            }

            foreach (var use in rule.BimUses ?? [])
                if (!Rules.BimUses.All.Contains(use)) Error(rule, $"Unknown BIM use '{use}'.");
            if (!string.IsNullOrEmpty(rule.Stage) && !QcStages.All.Contains(rule.Stage!)) Error(rule, $"Unknown QC stage '{rule.Stage}'.");

            if (rule.Fix is { } f && !FixTypes.All.Contains(f.Type))
                Error(rule, $"Unknown fix type '{f.Type}'.");
            if (rule.Fix is { Type: FixTypes.Rename } rf && rf.Template is null)
                Warn(rule, "Rename fix has no template; the reviewer will have to type the new name.");
            if (rule.Automation != Automation.Manual && rule.Fix is null)
                Warn(rule, "No fix defined; findings will have no suggestion.");
        }

        if (profile is not null)
        {
            var refs = ProfileReferences(ruleSet).Distinct().ToList();
            foreach (var missing in profile.MissingReferences(refs))
                issues.Add(new("(profile)", $"Profile has no value for {missing}.", true));
            foreach (var todo in refs.Where(r => profile.Get(r)?.ToString().StartsWith("TODO", StringComparison.Ordinal) == true))
                issues.Add(new("(profile)", $"{todo} is not filled in yet (still TODO).", false));
        }

        return issues;
    }
}
