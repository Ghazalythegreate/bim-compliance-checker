using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic.Models.Beta.Messages;

namespace BimAgent;

/// <summary>What a tool gives back to the brain: text, optionally pictures, or an error it should react to.</summary>
public sealed class ToolOutput
{
    public string Text { get; init; } = "";
    public List<byte[]> Pictures { get; init; } = [];
    public bool IsError { get; init; }

    public static ToolOutput Ok(string text) => new() { Text = text };
    public static ToolOutput Error(string text) => new() { Text = text, IsError = true };
    public static ToolOutput Json(object value) => new() { Text = JsonSerializer.Serialize(value, AgentJson.Options) };
}

public static class AgentJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>
/// One thing the agent can do. Tools that change something (save a rule set, record approved fixes)
/// ask the person first through an approval card; the app enforces that, not the agent.
/// </summary>
public abstract class AgentTool
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    /// <summary>JSON schema of the input, as an object with "properties" and "required".</summary>
    public abstract JsonObject Schema { get; }
    /// <summary>Short plain-language line shown in the chat while the tool runs, e.g. "Running the KSIA checks".</summary>
    public virtual string Activity(JsonElement input) => Name.Replace('_', ' ');

    public abstract Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct);

    public BetaTool ToApiTool()
    {
        var props = Schema["properties"]?.AsObject() ?? new JsonObject();
        var required = Schema["required"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
        return new BetaTool
        {
            Name = Name,
            Description = Description,
            InputSchema = new()
            {
                Properties = props.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                Required = required,
            },
        };
    }

    // ---------------- input helpers ----------------

    protected static string? Str(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    protected static string Req(JsonElement input, string name) =>
        Str(input, name) is { Length: > 0 } s ? s : throw new AgentToolException($"\"{name}\" is required.");

    protected static int Int(JsonElement input, string name, int fallback) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    protected static bool Bool(JsonElement input, string name, bool fallback) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    protected static List<string> StrList(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];

    protected static IEnumerable<JsonElement> Objects(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
            : [];

    // ---------------- schema helpers ----------------

    protected static JsonObject S(params (string Name, JsonObject Prop, bool Required)[] props)
    {
        var p = new JsonObject();
        var req = new JsonArray();
        foreach (var (n, prop, r) in props) { p[n] = prop; if (r) req.Add(n); }
        return new JsonObject { ["properties"] = p, ["required"] = req };
    }

    protected static JsonObject PStr(string description, params string[] choices)
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = description };
        if (choices.Length > 0) o["enum"] = new JsonArray(choices.Select(c => (JsonNode)c).ToArray());
        return o;
    }

    protected static JsonObject PInt(string description) => new() { ["type"] = "integer", ["description"] = description };
    protected static JsonObject PBool(string description) => new() { ["type"] = "boolean", ["description"] = description };
    protected static JsonObject PStrList(string description) =>
        new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description };
    protected static JsonObject PObjList(string description, JsonObject itemSchema) =>
        new() { ["type"] = "array", ["description"] = description, ["items"] = new JsonObject { ["type"] = "object", ["properties"] = itemSchema["properties"]!.DeepClone(), ["required"] = itemSchema["required"]!.DeepClone() } };
}
