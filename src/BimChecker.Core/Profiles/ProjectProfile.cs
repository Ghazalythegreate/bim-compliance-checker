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

    public static bool IsReference(string? value) =>
        value is not null && value.StartsWith(RefPrefix, StringComparison.Ordinal);

    /// <summary>Returns the node at "$profile.a.b.c" (or "a.b.c"), or null when missing.</summary>
    public JsonNode? Get(string reference)
    {
        var path = reference.StartsWith(RefPrefix, StringComparison.Ordinal) ? reference[RefPrefix.Length..] : reference;
        JsonNode? node = _root;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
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
}
