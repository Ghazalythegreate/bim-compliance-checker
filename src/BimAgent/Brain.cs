using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace BimAgent;

/// <summary>
/// One turn of the conversation as raw API content blocks (JSON), so assistant replies (including thinking blocks)
/// go back to the API exactly as they came, and tool results can carry pictures.
/// </summary>
public sealed class Turn
{
    public required string Role { get; init; }   // "user" or "assistant"
    public List<JsonElement> Blocks { get; init; } = [];

    public static Turn UserText(string text) => new() { Role = "user", Blocks = [Json(new JsonObject { ["type"] = "text", ["text"] = text })] };

    public static JsonElement Json(JsonNode node) => JsonSerializer.SerializeToElement(node);
}

/// <summary>What the brain answered: its content blocks and why it stopped.</summary>
public sealed record BrainReply(List<JsonElement> Blocks, string StopReason, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens);

public interface IBrain
{
    Task<BrainReply> NextAsync(string system, IReadOnlyList<AgentTool> tools, IReadOnlyList<Turn> history, CancellationToken ct);
}

/// <summary>Claude (Opus 5.5) through the Claude API. Thinks adaptively; falls back to another model if a request is refused.</summary>
public sealed class ClaudeBrain(string apiKey, string? model = null) : IBrain
{
    public const string DefaultModel = "claude-opus-5-5";
    private readonly AnthropicClient _client = Clients.Make(apiKey);
    public string Model { get; } = string.IsNullOrWhiteSpace(model) ? DefaultModel : model!;

    public async Task<BrainReply> NextAsync(string system, IReadOnlyList<AgentTool> tools, IReadOnlyList<Turn> history, CancellationToken ct)
    {
        var messages = new List<BetaMessageParam>();
        foreach (var t in history)
        {
            var content = t.Blocks.Select(b => new BetaContentBlockParam(b)).ToList();
            messages.Add(t.Role == "assistant"
                ? new BetaAssistantMessageParam { Content = content }
                : new BetaUserMessageParam { Content = content });
        }

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 32000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = system,
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = Effort.High },
            CacheControl = new BetaCacheControlEphemeral(),
            Tools = tools.Select(t => (BetaToolUnion)t.ToApiTool()).ToList(),
            Messages = messages,
        }, ct);

        var u = response.Usage;
        return new BrainReply(
            response.Content.Select(b => b.Json).ToList(),
            (response.StopReason is { } sr ? sr.Raw() : "end_turn"),
            u.InputTokens, u.OutputTokens, u.CacheReadInputTokens ?? 0, u.CacheCreationInputTokens ?? 0);
    }
}

public static class Clients
{
    /// <summary>A Claude API client. BIM_AGENT_API_URL points it at a test server instead of the real API (used by the tests only).</summary>
    public static AnthropicClient Make(string apiKey) =>
        Environment.GetEnvironmentVariable("BIM_AGENT_API_URL") is { Length: > 0 } url
            ? new AnthropicClient { ApiKey = apiKey, BaseUrl = url }
            : new AnthropicClient { ApiKey = apiKey };
}
