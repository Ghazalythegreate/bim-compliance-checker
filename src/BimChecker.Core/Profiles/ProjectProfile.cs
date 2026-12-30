using System.Text.Json;
using System.Text.Json.Nodes;

namespace BimChecker.Core.Profiles;

/// <summary>
/// The project's BEP / EIR values. Rules say "as per the approved BEP"; the profile says what the BEP actually requires.
/// Stored as free-form JSON so every client's BEP can be captured without code changes.
/// Rules reference values with "$profile.path.to.value".
/// </summary>
public sealed class ProjectProfile
{
    public const string RefPrefix = "$profile.";

    private readonly JsonNode _root;

    public ProjectProfile(JsonNode root) => _root = root;

    public static ProjectProfile Load(string path) =>
        new(JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new JsonObject());

    /// <summary>The whole profile, for a program that reads it again with <see cref="Load"/>.</summary>
    public string ToJson() => _root.ToJsonString();

    public static bool IsReference(string? value) =>
        value is not null && value.StartsWith(RefPrefix, StringComparison.Ordinal);

    /// <summary>Returns the node at "$profile.a.b.c" (or "a.b.c"), or null when missing.</summary>
    public JsonNode? Get(string reference)
    {
        var path = Strip(reference);
        JsonNode? node = _root;
        foreach (var part in path.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
        {
            node = node is JsonObject obj && obj.TryGetPropertyValue(part, out var child) ? child : null;
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>Resolves a string that may be a profile reference. Non-references are returned unchanged.</summary>
    public string? ResolveString(string? value)
    {
        if (!IsReference(value)) return value;
        var node = Get(value!);
        return node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToJsonString();
    }

    /// <summary>Resolves a list that is either literal values or a single profile reference to an array.</summary>
    public List<string> ResolveList(IEnumerable<string>? values)
    {
        var result = new List<string>();
        if (values is null) return result;
        foreach (var value in values)
        {
            if (!IsReference(value)) { result.Add(value); continue; }
            switch (Get(value))
            {
                case JsonArray arr: result.AddRange(arr.Select(n => n?.ToString() ?? "")); break;
                case JsonNode n: result.Add(n.ToString()); break;
            }
        }
        return result;
    }

    /// <summary>All "$profile." references in a rule set that this profile cannot resolve.</summary>
    public IEnumerable<string> MissingReferences(IEnumerable<string> references) =>
        references.Where(r => Get(r) is null).Distinct();

    public JsonObject Root => _root as JsonObject ?? throw new InvalidDataException("The project profile must be a JSON object.");

    /// <summary>True when a value is absent or still a "TODO: ..." placeholder from the profile template.</summary>
    public static bool IsTodo(JsonNode? node) =>
        node is null || (node is JsonValue v && v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith("TODO", StringComparison.OrdinalIgnoreCase));

    public bool HasValue(string reference) => !IsTodo(Get(reference));

    /// <summary>Sets "a.b.c" (or "$profile.a.b.c"), creating objects on the way.</summary>
    public void Set(string reference, JsonNode? value)
    {
        var parts = Strip(reference).Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
        var node = Root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (node[parts[i]] is not JsonObject child) { child = new JsonObject(); node[parts[i]] = child; }
            node = child;
        }
        node[parts[parts.Length - 1]] = value;
    }

    /// <summary>Where each value came from: document, revision, location, quote. Keyed by the full dotted key.</summary>
    public JsonObject Sources => Section(SourcesKey);
    /// <summary>Keys where documents disagree and nobody has chosen yet: key -> list of candidates.</summary>
    public JsonObject Conflicts => Section(ConflictsKey);
    public const string SourcesKey = "_sources";
    public const string ConflictsKey = "_conflicts";

    public bool HasConflict(string reference) => Root[ConflictsKey] is JsonObject c && c[Strip(reference)] is not null;

    private JsonObject Section(string name)
    {
        if (Root[name] is not JsonObject o) { o = new JsonObject(); Root[name] = o; }
        return o;
    }

    public static string Strip(string reference) =>
        reference.StartsWith(RefPrefix, StringComparison.Ordinal) ? reference.Substring(RefPrefix.Length) : reference;

    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void Save(string path) => File.WriteAllText(path, _root.ToJsonString(WriteOptions));
}
