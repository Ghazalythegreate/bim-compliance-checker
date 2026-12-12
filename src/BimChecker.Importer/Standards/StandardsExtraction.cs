using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;

namespace BimChecker.Importer.Standards;

// ---------- What an extractor returns for one document (also the replay file format) ----------

public sealed record ExtractedValue
{
    /// <summary>Profile key, e.g. "software.revit" or "naming.file".</summary>
    public string Key { get; init; } = "";
    /// <summary>The value as JSON text ("\"2024\"", "300", "[\"a\",\"b\"]", "{...}").</summary>
    public string ValueJson { get; init; } = "null";
    /// <summary>Where in the document: heading path + table caption, or Sheet!Cell.</summary>
    public string Location { get; init; } = "";
    /// <summary>Exact words from the document that support the value.</summary>
    public string Quote { get; init; } = "";
    public string Confidence { get; init; } = "medium";
    public string? Note { get; init; }
}

public sealed record ExtractedField
{
    public string Name { get; init; } = "";
    public string? Separator { get; init; }
    /// <summary>Code table ids (from the document's code tables) whose codes are allowed.</summary>
    public List<string>? CodeTables { get; init; }
    public List<string>? Values { get; init; }
    public string? Pattern { get; init; }
    public string? DependsOn { get; init; }
    /// <summary>Earlier field's code -> code table id (e.g. AR -> CateARCT).</summary>
    public List<CodeTableChoice>? CodeTableByValue { get; init; }
    public bool Optional { get; init; }
    public string? NotApplicable { get; init; }
    public string? Description { get; init; }
}

public sealed record CodeTableChoice(string Value, string CodeTable);

public sealed record ExtractedScheme
{
    /// <summary>Short key for the scheme in the profile, e.g. "objectNaming", "fileNaming".</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public List<string>? AppliesTo { get; init; }
    public List<ExtractedField> Fields { get; init; } = [];
    public int? MaxLength { get; init; }
    public string? AllowedCharacters { get; init; }
    public List<string>? Examples { get; init; }
    public string? Notes { get; init; }
    /// <summary>Profile keys this scheme fills, e.g. "naming.family" (regex) and "naming.familyTemplate".</summary>
    public List<SchemeTarget>? Targets { get; init; }
    public string Location { get; init; } = "";
    public string Quote { get; init; } = "";
}

public sealed record SchemeTarget(string RegexKey, string? TemplateKey);

public sealed record NotFound(string Key, string Reason, string? LikelyDocument);

public sealed record DocumentExtraction
{
    public string Document { get; init; } = "";
    public string? File { get; init; }
    public string? Revision { get; init; }
    public string? Title { get; init; }
    public List<ExtractedValue> Values { get; init; } = [];
    public List<ExtractedScheme> NamingSchemes { get; init; } = [];
    public List<NotFound> NotFound { get; init; } = [];
    /// <summary>Observations for the BIM manager, e.g. contradictions inside the document.</summary>
    public List<string> Notes { get; init; } = [];
}

public sealed record ExtractionFile
{
    public List<DocumentExtraction> Documents { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new(RuleSet.JsonOptions);

    public static ExtractionFile Load(string path) =>
        JsonSerializer.Deserialize<ExtractionFile>(File.ReadAllText(path), Json) ?? new ExtractionFile();

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
}

/// <summary>The profile keys a rule set needs, with a description, for the extractor's prompt.</summary>
public sealed record NeededKey(string Key, string Description, List<string> RuleIds);

// ---------- Extractors ----------

public abstract class StandardsExtractor
{
    public abstract Task<DocumentExtraction> ExtractAsync(StandardsDocument doc, IReadOnlyList<NeededKey> needed, CancellationToken ct = default);

    /// <summary>Profile keys every project needs (from the rule set + a few always asked for).</summary>
    public static List<NeededKey> NeededKeys(RuleSet? ruleSet, ProjectProfile? profile)
    {
        var keys = new List<NeededKey>
        {
            new("project", "Project name, number and code", []),
            new("scope.bimUses", $"BIM uses in scope, from: {string.Join(", ", BimUses.All)}", []),
        };
        if (ruleSet is null) return keys;
        foreach (var (key, ruleIds, _, _, _) in RuleCoverage.Keys(ruleSet, null))
        {
            var existing = keys.FindIndex(k => k.Key == key);
            var desc = profile?.Get(key) is JsonValue v && v.TryGetValue<string>(out var s) && s.StartsWith("TODO:") ? s.Substring(5).Trim() : key;
            if (existing >= 0) keys[existing] = keys[existing] with { RuleIds = ruleIds };
            else keys.Add(new(key, desc, ruleIds));
        }
        return keys;
    }
}

/// <summary>Replays a saved extraction (from an earlier AI run or written by hand), matched by file name first, then by document number
/// (an appendix often shares its parent document's number, e.g. PL-00003 and "PL-00003 - Appendix A").</summary>
public sealed class ReplayStandardsExtractor(ExtractionFile saved) : StandardsExtractor
{
    public override Task<DocumentExtraction> ExtractAsync(StandardsDocument doc, IReadOnlyList<NeededKey> needed, CancellationToken ct = default)
    {
        var hit = saved.Documents.FirstOrDefault(d => d.File is not null && doc.Name.EndsWith(d.File, StringComparison.OrdinalIgnoreCase))
            ?? saved.Documents.FirstOrDefault(d => doc.Number is not null && d.Document.Contains(doc.Number, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(hit ?? new DocumentExtraction { Document = doc.Number ?? doc.Name, File = doc.Name, Notes = ["No saved extraction for this document."] });
    }
}

// ---------- Merging several documents ----------

/// <summary>One candidate value for a key, from one document.</summary>
public sealed record Candidate(string Key, JsonNode? Value, string Document, string? Revision, ExtractedValue Source);

public sealed record MergedKey(string Key, List<Candidate> Candidates, NeededKey? Needed)
{
    /// <summary>True when documents give different values for the key.</summary>
    public bool IsConflict => Candidates.Select(c => Normalize(c.Value)).Distinct().Count() > 1;

    internal static string Normalize(JsonNode? n) =>
        n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim().ToUpperInvariant() : n.ToJsonString().ToUpperInvariant();
}

public sealed class StandardsMerge
{
    public List<MergedKey> Keys { get; } = [];
    public List<(DocumentExtraction Doc, ExtractedScheme Scheme)> Schemes { get; } = [];
    public List<(string Key, string Reason, string? LikelyDocument, List<string> RuleIds)> Gaps { get; } = [];
    public List<(string Document, string Note)> Notes { get; } = [];
    public Dictionary<string, CodeTable> CodeTables { get; } = new();

    public static StandardsMerge Build(IEnumerable<(StandardsDocument Doc, DocumentExtraction Result)> results, IReadOnlyList<NeededKey> needed)
    {
        var merge = new StandardsMerge();
        var byKey = new Dictionary<string, List<Candidate>>(StringComparer.Ordinal);
        foreach (var (doc, r) in results)
        {
            foreach (var t in doc.CodeTables)
                // Same list title in two documents (e.g. "Discipline" in the MIDP and in the client's master lists): keep both, apart.
                merge.CodeTables[t.Id] = merge.CodeTables.Values.Any(o => o.Key == t.Key && o.Id != t.Id)
                    ? t with { Key = t.Key + "-" + StandardsDocument.Slug(doc.Number ?? doc.Name) }
                    : t;
            var docName = r.Document.Length > 0 ? r.Document : doc.Number ?? doc.Name;
            var rev = r.Revision ?? doc.Revision;
            foreach (var v in r.Values)
            {
                JsonNode? value;
                try { value = JsonNode.Parse(v.ValueJson); }
                catch (JsonException) { value = JsonValue.Create(v.ValueJson); }
                var key = ProjectProfile.Strip(v.Key);
                if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
                list.Add(new(key, value, docName, rev, v));
            }
            foreach (var s in r.NamingSchemes) merge.Schemes.Add((r with { Document = docName, Revision = rev }, s));
            foreach (var n in r.Notes) merge.Notes.Add((docName, n));
            foreach (var nf in r.NotFound)
                if (!merge.Gaps.Any(g => g.Key == nf.Key))
                    merge.Gaps.Add((nf.Key, nf.Reason, nf.LikelyDocument, needed.FirstOrDefault(n => n.Key == nf.Key)?.RuleIds ?? []));
        }

        var schemeKeys = merge.Schemes.SelectMany(s => s.Scheme.Targets ?? []).SelectMany(t => new[] { t.RegexKey, t.TemplateKey }).Where(k => k is not null).ToHashSet();
        foreach (var kv in byKey.OrderBy(k => k.Key, StringComparer.Ordinal))
            merge.Keys.Add(new(kv.Key, kv.Value, needed.FirstOrDefault(n => n.Key == kv.Key)));

        // Keys a document said it could not find are only gaps if no other document (or naming scheme) supplied them.
        merge.Gaps.RemoveAll(g => byKey.ContainsKey(g.Key) || schemeKeys.Contains(g.Key));
        foreach (var n in needed)
            if (!byKey.ContainsKey(n.Key) && !schemeKeys.Contains(n.Key) && !merge.Gaps.Any(g => g.Key == n.Key))
                merge.Gaps.Add((n.Key, "Not found in the documents provided.", null, n.RuleIds));
        merge.Gaps.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return merge;
    }

    /// <summary>Turns an extracted scheme into a NamingScheme, mapping code table ids to profile code-list keys.</summary>
    public NamingScheme ToScheme(ExtractedScheme s) => new()
    {
        Name = s.Name,
        AppliesTo = s.AppliesTo,
        MaxLength = s.MaxLength is > 0 ? s.MaxLength : null,
        AllowedCharacters = string.IsNullOrEmpty(s.AllowedCharacters) ? null : s.AllowedCharacters,
        Examples = s.Examples,
        Notes = s.Notes,
        Fields = s.Fields.Select(f => new NamingField
        {
            Name = f.Name,
            Separator = string.IsNullOrEmpty(f.Separator) ? null : f.Separator,
            CodeLists = f.CodeTables is { Count: > 0 } ? f.CodeTables.Select(ListKey).ToList() : null,
            Values = f.Values is { Count: > 0 } ? f.Values : null,
            Pattern = string.IsNullOrEmpty(f.Pattern) ? null : f.Pattern,
            DependsOn = string.IsNullOrEmpty(f.DependsOn) ? null : f.DependsOn,
            CodeListByValue = f.CodeTableByValue is { Count: > 0 } ? f.CodeTableByValue.ToDictionary(c => c.Value, c => ListKey(c.CodeTable)) : null,
            Optional = f.Optional,
            NotApplicable = string.IsNullOrEmpty(f.NotApplicable) ? null : f.NotApplicable,
            Description = string.IsNullOrEmpty(f.Description) ? null : f.Description,
        }).ToList(),
    };

    public string ListKey(string tableId) => CodeTables.TryGetValue(tableId, out var t) ? t.Key : StandardsDocument.Slug(tableId);

    /// <summary>Code lists a scheme uses, as stored in the profile's "codes" section.</summary>
    public IEnumerable<CodeTable> TablesFor(ExtractedScheme s) =>
        s.Fields.SelectMany(f => (f.CodeTables ?? []).Concat(f.CodeTableByValue?.Select(c => c.CodeTable) ?? []))
                .Distinct().Where(CodeTables.ContainsKey).Select(id => CodeTables[id]);

    /// <summary>Code lists available while the schemes are still proposals (before anything is written to the profile).</summary>
    public ICodeLists CodeListsView() =>
        new DictionaryCodeLists(CodeTables.Values.GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First().Codes));
}
