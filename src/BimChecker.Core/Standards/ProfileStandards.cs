using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Standards;

/// <summary>
/// Code lists and naming schemes stored in the project profile:
///   codes.&lt;list&gt;            = { "title": "...", "codes": { "AR": "Architectural", ... } }
///   naming.schemes.&lt;scheme&gt;  = a NamingScheme
/// A scheme can be linked to the regex/template keys the rules use (e.g. naming.family + naming.familyTemplate),
/// which are then generated from the scheme so the two never drift apart.
/// </summary>
public sealed class ProfileStandards(ProjectProfile profile) : ICodeLists
{
    private static readonly Dictionary<string, string> Empty = new();

    public IReadOnlyDictionary<string, string> Codes(string listKey)
    {
        if (profile.Get("codes")?[listKey] is not JsonObject list) return Empty;
        var codes = list["codes"] as JsonObject ?? list;
        return codes.Where(kv => kv.Key != "title" && kv.Value is JsonValue)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
    }

    public IEnumerable<string> CodeListKeys => (profile.Get("codes") as JsonObject)?.Select(kv => kv.Key) ?? [];

    public void SetCodeList(string key, string title, IReadOnlyDictionary<string, string> codes)
    {
        var obj = new JsonObject { ["title"] = title, ["codes"] = new JsonObject(codes.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))) };
        if (profile.Get("codes") is not JsonObject root) { root = new JsonObject(); profile.Set("codes", root); }
        root[key] = obj;
    }

    public Dictionary<string, NamingScheme> Schemes()
    {
        var result = new Dictionary<string, NamingScheme>();
        if (profile.Get("naming")?["schemes"] is not JsonObject schemes) return result;
        foreach (var kv in schemes)
            if (kv.Value is JsonObject o && o.Deserialize<NamingScheme>(RuleSet.JsonOptions) is { } s) result[kv.Key] = s;
        return result;
    }

    /// <summary>Stores a scheme and, when given, writes its regex and template to the keys the rules read.</summary>
    public void SetScheme(string key, NamingScheme scheme, string? regexKey = null, string? templateKey = null)
    {
        profile.Set($"naming.schemes.{key}", JsonSerializer.SerializeToNode(scheme, RuleSet.JsonOptions));
        if (regexKey is { Length: > 0 }) profile.Set(regexKey, scheme.ToRegex(this));
        if (templateKey is { Length: > 0 }) profile.Set(templateKey, scheme.ToTemplate());
    }
}
