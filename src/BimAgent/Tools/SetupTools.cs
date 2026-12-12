using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Rules;
using BimChecker.Importer;
using BimChecker.Importer.Standards;
using ClosedXML.Excel;

namespace BimAgent.Tools;

// Setting up a new client by chat: read their checklist into rules, read their standards into project values,
// and save both only after the person approves them on a card.

public sealed class ReadChecklistTool : AgentTool
{
    public override string Name => "read_checklist";
    public override string Description =>
        "Read a client QA/QC checklist (Excel) from the documents folder and turn each line into a proposed rule: what the engine will check, the fix, " +
        "and which project values it needs from the BEP. Saves a new rule set (all rules 'proposed', so none runs until approved) in the rules folder " +
        "and a review sheet in outputs. Takes a few minutes for long checklists. Follow with approve_rules.";
    public override JsonObject Schema => S(
        ("document", PStr("Checklist file in the documents folder (.xlsx)."), true),
        ("client", PStr("Client or project short name, e.g. 'KSIA' or 'HSR'. Used for file names and rule ids."), true),
        ("sheets", PStrList("Only these sheets. Optional."), false),
        ("template_spec", PBool("True when the file specifies a template (DWT/RTE) to build, not a model QA checklist. Default false."), false));
    public override string Activity(JsonElement input) => $"Reading the checklist {Str(input, "document")}";

    public override async Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var client = ctx.Client() ?? throw new AgentToolException("No Claude API key is set, so I can't read documents.");
        var docPath = ctx.Workspace.Resolve(Workspace.Area.Documents, Req(input, "document"));
        var name = Req(input, "client");
        var items = ExcelChecklistReader.Read(docPath, name);
        var sheets = StrList(input, "sheets");
        if (sheets.Count > 0) items = items.Where(i => sheets.Contains(i.Sheet, StringComparer.OrdinalIgnoreCase)).ToList();
        if (items.Count == 0) throw new AgentToolException("No checklist items found in that file.");

        var purpose = Bool(input, "template_spec", false) ? RuleSetPurpose.TemplateSpec : RuleSetPurpose.ModelQa;
        var prefix = RuleIds.PrefixFor(name);
        var proposer = new ClaudeRuleProposer(client, prefix) { Purpose = purpose };
        var proposal = await proposer.ProposeAsync(items, ct);

        var stem = Workspace.Safe(name.ToLowerInvariant().Replace(' ', '-') + (purpose == RuleSetPurpose.TemplateSpec ? "-template" : "-qa"));
        var rulesPath = Path.Combine(ctx.Workspace.Rules, stem + ".rules.json");
        for (int i = 2; File.Exists(rulesPath); i++) rulesPath = Path.Combine(ctx.Workspace.Rules, $"{stem}-{i}.rules.json");
        var ruleSet = new RuleSet
        {
            Name = $"{name} {(purpose == RuleSetPurpose.TemplateSpec ? "template spec" : "QA")}",
            Client = name,
            Purpose = purpose,
            Description = $"Read from {Path.GetFileName(docPath)} by the BIM Agent. Rules stay proposed until approved.",
            Rules = proposal.Rules,
        };
        RuleSetLoader.Save(ruleSet, rulesPath);
        var reviewPath = ctx.Workspace.NewOutput(Path.GetFileNameWithoutExtension(rulesPath) + " review", ".xlsx");
        ReviewWorkbook.Write(ruleSet, reviewPath, proposal.ProfileKeys);

        var profilePath = Path.Combine(ctx.Workspace.Rules, Workspace.Safe(name.ToLowerInvariant().Replace(' ', '-')) + ".project-profile.json");
        if (proposal.ProfileKeys.Count > 0)
        {
            var existing = File.Exists(profilePath) ? JsonNode.Parse(File.ReadAllText(profilePath)) as JsonObject : null;
            File.WriteAllText(profilePath, ProfileTemplate.Build(proposal.ProfileKeys, existing).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        ctx.Session.Emit("file", new JsonObject { ["name"] = Path.GetFileName(reviewPath), ["path"] = ctx.Workspace.RelativeToRoot(reviewPath), ["kind"] = "sheet" });

        return ToolOutput.Json(new
        {
            ruleSet = Path.GetFileName(rulesPath),
            profile = proposal.ProfileKeys.Count > 0 ? Path.GetFileName(profilePath) : null,
            reviewSheet = Path.GetFileName(reviewPath),
            rules = ruleSet.Rules.Count,
            byAutomation = ruleSet.Rules.GroupBy(r => r.Automation).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            valuesNeededFromBep = proposal.ProfileKeys.Select(k => new { key = k.Key, k.Description }),
            warnings = proposal.Warnings,
            list = ruleSet.Rules.Take(200).Select(r => new
            {
                id = r.Id, title = r.Title, automation = r.Automation.ToString(), platform = r.Platform.ToString(),
                checks = RuleDescriber.Describe(r.Check), source = r.Source.Text.Length > 140 ? r.Source.Text[..140] + "..." : r.Source.Text,
            }),
        });
    }
}

public sealed class ApproveRulesTool : AgentTool
{
    public override string Name => "approve_rules";
    public override string Description =>
        "Ask the person to approve rules in a rule set, on a card with one line per rule (what it checks). Approved rules are run from then on; rejected ones never. " +
        "Use after read_checklist, or to approve rules still 'proposed'. Up to 150 rules per card.";
    public override JsonObject Schema => S(
        ("rule_set", PStr("Rule set file in the rules folder."), true),
        ("rule_ids", PStrList("Rules to put on the card. Default: all rules still proposed."), false),
        ("title", PStr("Card title."), false),
        ("why", PStr("What the person should know before approving, e.g. which rules you think are out of scope and why."), false));
    public override string Activity(JsonElement input) => "Asking you to approve the rules";

    public override async Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var path = ctx.Workspace.Resolve(Workspace.Area.Rules, Req(input, "rule_set"));
        var rs = RuleSetLoader.Load(path);
        var ids = StrList(input, "rule_ids");
        var pick = (ids.Count > 0 ? rs.Rules.Where(r => ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase)) : rs.Rules.Where(r => r.Status == RuleStatus.Proposed))
            .Take(150).ToList();
        if (pick.Count == 0) return ToolOutput.Ok("No rules to approve: all are already decided.");

        var items = pick.Select(r => new ApprovalItem(r.Id, $"{r.Source.Ref ?? r.Id}: {r.Title}",
            $"{r.Automation}. {RuleDescriber.Describe(r.Check)}{(r.Fix is null ? "" : " Fix: " + RuleDescriber.Describe(r.Fix))}",
            null, null)).ToList();
        var answers = await ctx.Session.AskApprovalAsync(Str(input, "title") ?? $"Approve {pick.Count} rules for {rs.Name}", Str(input, "why"), items, ct);

        var current = RuleSetLoader.Load(path);   // re-read in case it changed while waiting
        int ok = 0, no = 0;
        var updated = current with
        {
            Rules = current.Rules.Select(r =>
            {
                if (!answers.TryGetValue(r.Id, out var a)) return r;
                if (a.Approved) { ok++; return r with { Status = RuleStatus.Approved, ReviewerNote = a.Note ?? r.ReviewerNote }; }
                no++;
                return r with { Status = RuleStatus.Rejected, ReviewerNote = a.Note ?? r.ReviewerNote };
            }).ToList(),
        };
        RuleSetLoader.Save(updated, path);
        return ToolOutput.Json(new { approved = ok, rejected = no, saved = Path.GetFileName(path),
            stillProposed = updated.Rules.Count(r => r.Status == RuleStatus.Proposed) });
    }
}

public sealed class ReadStandardsTool : AgentTool
{
    public override string Name => "read_standards";
    public override string Description =>
        "Read client standards documents (BEP, EIR, naming convention, LOIN, MIDP, appendices: .pdf, .docx, .xlsx) and find the project values the rule set needs " +
        "('as per BEP' values: units, coordinate system, naming patterns, code lists...), each with the document, location and a quote. " +
        "Writes a review sheet in outputs. Nothing is saved to the project profile until approve_values. Takes a few minutes per document.";
    public override JsonObject Schema => S(
        ("documents", PStrList("Files in the documents folder."), true),
        ("rule_set", PStr("Rule set whose values are needed."), true),
        ("profile", PStr("Project profile to fill (in the rules folder). Default: the one matching the rule set, or a new one."), false));
    public override string Activity(JsonElement input) => $"Reading {string.Join(", ", StrList(input, "documents"))}";

    public override async Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var client = ctx.Client() ?? throw new AgentToolException("No Claude API key is set, so I can't read documents.");
        var rulesPath = ctx.Workspace.Resolve(Workspace.Area.Rules, Req(input, "rule_set"));
        var ruleSet = RuleSetLoader.Load(rulesPath);
        var profilePath = ProfilePathFor(ctx, rulesPath, Str(input, "profile"));
        var profile = File.Exists(profilePath) ? BimChecker.Core.Profiles.ProjectProfile.Load(profilePath) : null;
        var needed = StandardsExtractor.NeededKeys(ruleSet, profile);

        var extractor = new ClaudeStandardsExtractor(client);
        var results = new List<(StandardsDocument, DocumentExtraction)>();
        foreach (var d in StrList(input, "documents"))
        {
            var doc = StandardsDocument.Read(ctx.Workspace.Resolve(Workspace.Area.Documents, d));
            results.Add((doc, await extractor.ExtractAsync(doc, needed, ct)));
        }
        var merge = StandardsMerge.Build(results, needed);
        var stem = Path.GetFileName(rulesPath).Replace(".rules.json", "", StringComparison.OrdinalIgnoreCase);
        var reviewPath = ctx.Workspace.NewOutput($"{stem} standards review {DateTime.Now:yyyy-MM-dd}", ".xlsx");
        ExtractionWorkbook.Write(merge, needed, reviewPath);
        new ExtractionFile { Documents = results.Select(r => r.Item2).ToList() }.Save(Path.ChangeExtension(reviewPath, ".extraction.json"));
        ctx.Session.Emit("file", new JsonObject { ["name"] = Path.GetFileName(reviewPath), ["path"] = ctx.Workspace.RelativeToRoot(reviewPath), ["kind"] = "sheet" });

        return ToolOutput.Json(new
        {
            reviewSheet = Path.GetFileName(reviewPath),
            profile = Path.GetFileName(profilePath),
            values = merge.Keys.Select(k => new
            {
                key = k.Key,
                conflict = k.IsConflict ? true : (bool?)null,
                candidates = k.Candidates.Select(c => new { value = c.Value?.ToJsonString(), document = c.Document, location = c.Source.Location, quote = c.Source.Quote, confidence = c.Source.Confidence }),
            }),
            namingSchemes = merge.Schemes.Select(s => new { key = s.Scheme.Key, name = s.Scheme.Name, document = s.Doc.Document, examples = s.Scheme.Examples }),
            notFound = merge.Gaps.Select(g => new { key = g.Key, reason = g.Reason, likelyDocument = g.LikelyDocument }),
            notes = merge.Notes.Select(n => $"{n.Document}: {n.Note}"),
        });
    }

    internal static string ProfilePathFor(AgentContext ctx, string rulesPath, string? named)
    {
        if (!string.IsNullOrWhiteSpace(named))
        {
            try { return ctx.Workspace.Resolve(Workspace.Area.Rules, named); }
            catch (AgentToolException) { return Path.Combine(ctx.Workspace.Rules, Workspace.Safe(named.EndsWith(".json") ? named : named + ".project-profile.json")); }
        }
        var word = new string(Path.GetFileName(rulesPath).TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var existing = Directory.GetFiles(ctx.Workspace.Rules, "*.json", SearchOption.AllDirectories)
            .FirstOrDefault(f => !f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase) && !f.Contains("extraction", StringComparison.OrdinalIgnoreCase)
                                 && new string(Path.GetFileName(f).TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant() == word);
        return existing ?? Path.Combine(ctx.Workspace.Rules, word + ".project-profile.json");
    }
}

public sealed class ApproveValuesTool : AgentTool
{
    public override string Name => "approve_values";
    public override string Description =>
        "Ask the person to approve the project values and naming schemes found by read_standards, on a card with the value, the document and the quote for each. " +
        "Approved ones are saved to the project profile with their source; rejected ones are not. Where documents disagree, put only the candidate you recommend " +
        "on the card and say why in 'why'.";
    public override JsonObject Schema => S(
        ("review_sheet", PStr("Review sheet from read_standards (in outputs)."), true),
        ("rule_set", PStr("Rule set the values are for."), true),
        ("profile", PStr("Project profile to save into. Default: the one matching the rule set."), false),
        ("skip_rows", PStrList("Row ids (as returned in the card list, e.g. 'v12') to leave off the card. Optional."), false),
        ("why", PStr("What the person should know before approving."), false));
    public override string Activity(JsonElement input) => "Asking you to approve the project values";

    public override async Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var sheet = ctx.Workspace.Resolve(Workspace.Area.Outputs, Req(input, "review_sheet"));
        var rulesPath = ctx.Workspace.Resolve(Workspace.Area.Rules, Req(input, "rule_set"));
        var profilePath = ReadStandardsTool.ProfilePathFor(ctx, rulesPath, Str(input, "profile"));
        var skip = StrList(input, "skip_rows").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = new List<ApprovalItem>();
        using (var wb = new XLWorkbook(sheet))
        {
            foreach (var row in wb.Worksheet("Values").RowsUsed().Skip(1))
            {
                var id = "v" + row.RowNumber();
                if (skip.Contains(id) || row.Cell(2).GetString().Trim().Length == 0) continue;
                items.Add(new ApprovalItem(id, row.Cell(2).GetString(), $"{row.Cell(4).GetString()}, {row.Cell(5).GetString()}: \"{Short(row.Cell(6).GetString())}\"",
                    null, row.Cell(3).GetString()));
            }
            if (wb.TryGetWorksheet("Naming schemes", out var ns))
                foreach (var row in ns.RowsUsed().Skip(1))
                {
                    var id = "s" + row.RowNumber();
                    if (skip.Contains(id) || row.Cell(2).GetString().Trim().Length == 0) continue;
                    items.Add(new ApprovalItem(id, "Naming: " + row.Cell(3).GetString(), $"{row.Cell(9).GetString()}, {row.Cell(10).GetString()}. Examples: {Short(row.Cell(7).GetString())}",
                        null, row.Cell(5).GetString()));
                }
        }
        if (items.Count == 0) return ToolOutput.Ok("The review sheet has nothing to approve.");

        var answers = await ctx.Session.AskApprovalAsync($"Approve {items.Count} project values for {Path.GetFileName(rulesPath).Replace(".rules.json", "")}", Str(input, "why"), items.Take(200).ToList(), ct);

        using (var wb = new XLWorkbook(sheet))
        {
            foreach (var (id, a) in answers)
            {
                var ws = wb.Worksheet(id[0] == 'v' ? "Values" : "Naming schemes");
                ws.Cell(int.Parse(id[1..]), 1).Value = a.Approved ? "Approve" : "Reject";
            }
            wb.Save();
        }
        var r = ExtractionWorkbook.Apply(sheet, profilePath);
        var coverage = RuleCoverage.Keys(RuleSetLoader.Load(rulesPath), BimChecker.Core.Profiles.ProjectProfile.Load(profilePath)).Where(k => k.InScope).ToList();
        return ToolOutput.Json(new
        {
            profile = Path.GetFileName(profilePath),
            valuesSaved = r.ValuesSaved, namingSchemesSaved = r.SchemesSaved, codeListsSaved = r.CodeListsSaved,
            stillInConflict = r.Conflicts,
            rejected = answers.Count(a => !a.Value.Approved),
            profileCoverage = $"{coverage.Count(k => k.Supplied)} of {coverage.Count} values the rules need are now filled",
            stillMissing = coverage.Where(k => !k.Supplied).Select(k => k.Key),
        });
    }

    private static string Short(string s) => s.Length > 220 ? s[..220] + "..." : s;
}
