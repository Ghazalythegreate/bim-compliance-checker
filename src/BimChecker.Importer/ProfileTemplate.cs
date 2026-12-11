using System.Text.Json;
using System.Text.Json.Nodes;

namespace BimChecker.Importer;

/// <summary>Builds a project-profile JSON skeleton from the profile keys the proposed rules need.</summary>
public static class ProfileTemplate
{
    public static JsonObject Build(IEnumerable<ProfileKey> keys, JsonObject? existing = null)
    {
        var root = existing ?? new JsonObject();
        foreach (var key in keys)
        {
            var parts = key.Key.Replace("$profile.", "").Split('.', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (node[parts[i]] is not JsonObject child) { child = new JsonObject(); node[parts[i]] = child; }
                node = child;
            }
            var leaf = parts[^1];
            if (node[leaf] is null) node[leaf] = $"TODO: {key.Description} (e.g. {key.Example})";
        }
        return root;
    }

    public static void Write(IEnumerable<ProfileKey> keys, string path)
    {
        JsonObject? existing = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        File.WriteAllText(path, Build(keys, existing).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }
}
