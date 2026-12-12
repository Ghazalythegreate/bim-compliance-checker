using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using BimChecker.Core.Rules;

namespace BimChecker.Importer;

/// <summary>
/// Asks Claude to map checklist lines onto the engine's check vocabulary.
/// Output is constrained by a JSON schema, validated, and every rule starts as Proposed:
/// nothing is used until the BIM manager approves it.
/// </summary>
public sealed class ClaudeRuleProposer(AnthropicClient client, string prefix, int batchSize = 25)
    : StructuredRuleProposer(prefix, batchSize)
{
    /// <summary>Set for template-creation proposals so rules target the template file, not design models.</summary>
    public RuleSetPurpose Purpose { get; init; } = RuleSetPurpose.ModelQa;

    public const string Model = "claude-opus-5-5";

    private static readonly string SystemPrompt = LoadResource("propose-rules.md");
    private static readonly Dictionary<string, JsonElement> OutputSchema =
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(LoadResource("rule-output.schema.json"))!;

    protected override async Task<(string? Json, string? StopReason)> GetProposalJsonAsync(List<ChecklistItem> batch, CancellationToken ct)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"Checklist: {batch[0].Checklist}");
        prompt.AppendLine($"Sheet: {batch[0].Sheet}");
        if (batch[0].SheetContext is { } ctx) prompt.AppendLine($"Sheet context: {ctx}");
        if (Purpose == RuleSetPurpose.TemplateSpec)
            prompt.AppendLine("Purpose: TEMPLATE SPECIFICATION. These lines describe what a new template (DWT/RTE) must contain. " +
                              "Rules are checked against the template file itself, not design models: prefer collection_contains, " +
                              "document_value and NameTemplate checks (kind NameTemplate, where ObjectType=<object>, property Template).");
        prompt.AppendLine();
        prompt.AppendLine("<items>");
        for (int i = 0; i < batch.Count; i++)
        {
            var it = batch[i];
            prompt.AppendLine($"{i}. ref={it.Ref ?? "-"} | category={it.Category ?? "-"} | importance={it.Importance ?? "-"} | {it.FullText}");
        }
        prompt.AppendLine("</items>");

        var response = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            // If a safety classifier declines, the API re-serves the request on a recommended fallback model.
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

        if (response.StopReason != "end_turn") return (null, response.StopReason?.ToString());
        return (string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text)), null);
    }

    private static string LoadResource(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith(name, StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Replays proposals saved in a JSON file ({ "sheet name": { "rules": [...] } }, same shape as the AI output).
/// Lets rule sets be regenerated without an API key and makes the import pipeline testable.
/// </summary>
public sealed class ReplayRuleProposer(string proposalsPath, string prefix) : StructuredRuleProposer(prefix, int.MaxValue)
{
    private readonly Dictionary<string, JsonElement> _sheets =
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(proposalsPath))!;

    protected override Task<(string? Json, string? StopReason)> GetProposalJsonAsync(List<ChecklistItem> batch, CancellationToken ct) =>
        Task.FromResult<(string?, string?)>(_sheets.TryGetValue(batch[0].Sheet, out var el)
            ? (el.GetRawText(), null)
            : (null, "no saved proposals for this sheet"));
}

/// <summary>Shared logic: batching, converting structured proposals to rules, validating, downgrading bad ones.</summary>
public abstract class StructuredRuleProposer(string prefix, int batchSize) : IRuleProposer
{

    private static readonly JsonSerializerOptions DtoOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public Action<string>? Log { get; init; }

    public async Task<RuleProposal> ProposeAsync(IReadOnlyList<ChecklistItem> items, CancellationToken ct = default)
    {
        var rules = new List<Rule>();
        var keys = new Dictionary<string, ProfileKey>();
        var warnings = new List<string>();

        // Batch per sheet so the sheet context (e.g. "Pressure Network - Gas") stays with its items.
        foreach (var sheet in items.GroupBy(i => (i.Checklist, i.Sheet)))
        {
            var sheetItems = sheet.ToList();
            for (int start = 0; start < sheetItems.Count; start += batchSize)
            {
                var batch = sheetItems.Skip(start).Take(batchSize).ToList();
                Log?.Invoke($"Proposing rules for {sheet.Key.Sheet} items {start + 1}-{start + batch.Count} of {sheetItems.Count}...");
                var (batchRules, batchKeys, batchWarnings) = await ProposeBatchAsync(batch, ct);
                rules.AddRange(batchRules);
                foreach (var k in batchKeys) keys.TryAdd(k.Key, k);
                warnings.AddRange(batchWarnings);
            }
        }
        return new RuleProposal(rules, keys.Values.OrderBy(k => k.Key).ToList(), warnings);
    }

    private async Task<(List<Rule>, List<ProfileKey>, List<string>)> ProposeBatchAsync(List<ChecklistItem> batch, CancellationToken ct)
    {
        var warnings = new List<string>();
        var (json, stopReason) = await GetProposalJsonAsync(batch, ct);
        if (json is null)
        {
            warnings.Add($"{batch[0].Sheet}: no proposal ({stopReason}); {batch.Count} items imported as manual rules.");
            var offline = await new OfflineRuleProposer(prefix).ProposeAsync(batch, ct);
            return (offline.Rules, [], warnings);
        }

        var output = JsonSerializer.Deserialize<ProposedBatch>(json, DtoOptions)
                     ?? throw new InvalidDataException("Empty response from Claude.");

        var rules = new List<Rule>();
        var byIndex = output.Rules.GroupBy(r => r.ItemIndex).ToDictionary(g => g.Key, g => g.First());
        for (int i = 0; i < batch.Count; i++)
        {
            var item = batch[i];
            if (!byIndex.TryGetValue(i, out var p))
            {
                warnings.Add($"{item.Sheet} {item.Ref ?? $"row {item.Row}"}: no proposal returned; added as manual.");
                rules.AddRange((await new OfflineRuleProposer(prefix).ProposeAsync([item], ct)).Rules);
                continue;
            }
            rules.Add(ToRule(item, p));
        }

        // Anything the validator rejects is downgraded to manual so a bad proposal can never run.
        var issues = RuleSetLoader.Validate(new RuleSet { Name = "batch", Rules = rules }).Where(x => x.IsError).ToList();
        foreach (var bad in issues.GroupBy(x => x.RuleId))
        {
            var idx = rules.FindIndex(r => r.Id == bad.Key);
            if (idx < 0) continue;
            warnings.Add($"{bad.Key}: proposal was invalid ({string.Join("; ", bad.Select(b => b.Message))}); changed to manual.");
            rules[idx] = rules[idx] with
            {
                Automation = Automation.Manual,
                Check = null,
                Rationale = $"{rules[idx].Rationale} [Downgraded to manual: {string.Join("; ", bad.Select(b => b.Message))}]",
            };
        }

        var keys = output.Rules.SelectMany(r => r.ProfileKeys ?? []).Select(k => new ProfileKey(k.Key, k.Description, k.Example)).ToList();
        return (rules, keys, warnings);
    }

    protected Rule ToRule(ChecklistItem item, ProposedRule p) => new()
    {
        Id = RuleIds.For(item, prefix),
        Title = p.Title,
        Description = item.Description,
        Category = item.Category,
        Platform = p.Platform switch { "revit" => Platform.Revit, "civil3d" => Platform.Civil3D, _ => Platform.Any },
        Severity = item.Importance is not null ? RuleIds.ParseSeverity(item.Importance) : RuleIds.ParseSeverity(p.Severity),
        Automation = p.Automation switch { "automated" => Automation.Automated, "assisted" => Automation.Assisted, _ => Automation.Manual },
        Status = RuleStatus.Proposed,
        Source = RuleIds.SourceOf(item),
        Check = p.Automation == "manual" || p.Check is null ? null : new CheckSpec
        {
            Type = p.Check.Type,
            Target = p.Check.Target is null ? null : new Selector
            {
                Kind = p.Check.Target.Kind,
                Category = p.Check.Target.Category,
                Where = p.Check.Target.Where is { Count: > 0 } w ? w.ToDictionary(x => x.Key, x => x.Value) : null,
            },
            Property = p.Check.Property,
            Properties = p.Check.Properties is { Count: > 0 } props ? props : null,
            Pattern = p.Check.Pattern,
            Values = p.Check.Values is { Count: > 0 } vals ? vals : null,
            Expected = p.Check.Expected,
            Max = p.Check.Max,
            Collection = p.Check.Collection,
        },
        Fix = p.Fix is null ? null : new FixSpec
        {
            Type = p.Fix.Type,
            Template = p.Fix.Template,
            Property = p.Fix.Property,
            Value = p.Fix.Value,
            Instruction = p.Fix.Instruction,
            Snapshot = p.Fix.Snapshot,
        },
        Rationale = p.Rationale,
        BimUses = p.BimUses is { Count: > 0 } bu ? bu : null,
    };

    protected abstract Task<(string? Json, string? StopReason)> GetProposalJsonAsync(List<ChecklistItem> batch, CancellationToken ct);

    // DTOs matching rule-output.schema.json
    protected sealed record ProposedBatch(List<ProposedRule> Rules);
    protected sealed record ProposedRule(
        int ItemIndex, string Title, string Platform, string Automation, string Severity,
        ProposedCheck? Check, ProposedFix? Fix, string Rationale, List<ProposedKey>? ProfileKeys, List<string>? BimUses = null);
    protected sealed record ProposedCheck(
        string Type, ProposedTarget? Target, string? Property, List<string>? Properties, string? Pattern,
        List<string>? Values, string? Expected, double? Max, string? Collection);
    protected sealed record ProposedTarget(string? Kind, string? Category, List<ProposedWhere>? Where);
    protected sealed record ProposedWhere(string Key, string Value);
    protected sealed record ProposedFix(string Type, string? Template, string? Property, string? Value, string? Instruction, bool Snapshot);
    protected sealed record ProposedKey(string Key, string Description, string Example);
}
