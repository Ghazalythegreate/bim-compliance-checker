using System.Reflection;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace BimChecker.Importer.Standards;

/// <summary>
/// Reads one standards document with Claude and returns cited values, naming schemes and gaps.
/// Output is schema-constrained; nothing reaches the project profile until the BIM manager approves it.
/// </summary>
public sealed class ClaudeStandardsExtractor(AnthropicClient client) : StandardsExtractor
{
    public const string Model = ClaudeRuleProposer.Model;

    private static readonly string SystemPrompt = Resource("extract-standards.md");
    private static readonly Dictionary<string, JsonElement> OutputSchema =
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Resource("standards-output.schema.json"))!;

    public override async Task<DocumentExtraction> ExtractAsync(StandardsDocument doc, IReadOnlyList<NeededKey> needed, CancellationToken ct = default)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("<needed_keys>");
        foreach (var k in needed)
            prompt.AppendLine($"- {k.Key}: {k.Description}{(k.RuleIds.Count > 0 ? $" (rules: {string.Join(", ", k.RuleIds.Take(6))})" : "")}");
        prompt.AppendLine("</needed_keys>\n");
        prompt.AppendLine("<document>");
        prompt.AppendLine(doc.ToPromptText());
        prompt.AppendLine("</document>");

        var response = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 32000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = SystemPrompt,
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.High,
                Format = new BetaJsonOutputFormat { Schema = OutputSchema },
            },
            Messages = [new BetaUserMessageParam { Content = prompt.ToString() }],
        }, ct);

        if (response.StopReason != "end_turn")
            return new DocumentExtraction { Document = doc.Number ?? doc.Name, File = doc.Name, Notes = [$"The AI could not finish reading this document (stop reason: {response.StopReason}). Nothing was extracted."] };

        var json = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        var result = JsonSerializer.Deserialize<DocumentExtraction>(json, ExtractionFile.Json) ?? new DocumentExtraction();
        return result with
        {
            Document = doc.Number ?? doc.Name,
            File = doc.Name,
            Revision = string.IsNullOrWhiteSpace(result.Revision) ? doc.Revision : result.Revision,
        };
    }

    private static string Resource(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith(name, StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }
}
