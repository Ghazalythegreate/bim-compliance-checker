using Anthropic;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Importer;

// bimcheck: command-line front end for step 1 (checklists -> approved rules).
// The Revit / Civil 3D add-ins and the review window come in later steps and use the same files.

if (args.Length == 0 || args[0] is "-h" or "--help" or "help") return Usage();

try
{
    return args[0] switch
    {
        "read" when args.Length >= 2 => Read(args[1]),
        "import" when args.Length >= 2 => await Import(args[1], Options(args[2..])),
        "review-apply" when args.Length >= 3 => ReviewApply(args[1], args[2]),
        "review-sheet" when args.Length >= 2 => ReviewSheet(args[1]),
        "validate" when args.Length >= 2 => Validate(args[1], Options(args[2..])),
        "scope" when args.Length >= 2 => Scope(args[1], Options(args[2..])),
        "scope-apply" when args.Length >= 3 => ScopeApply(args[1], args[2], Options(args[3..])),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static int Read(string checklist)
{
    var items = ExcelChecklistReader.Read(checklist);
    foreach (var sheet in items.GroupBy(i => i.Sheet))
    {
        Console.WriteLine($"\n== {sheet.Key} ({sheet.Count()} items){(sheet.First().SheetContext is { } c ? $" - {c}" : "")}");
        int n = 0;
        foreach (var i in sheet)
            Console.WriteLine($"  {n++,3}. [{i.Ref ?? $"row {i.Row}"}] {(i.Category is null ? "" : $"({i.Category}) ")}{i.FullText}{(i.Importance is null ? "" : $" | {i.Importance}")}");
    }
    Console.WriteLine($"\nTotal: {items.Count} items in {items.Select(i => i.Sheet).Distinct().Count()} sheets.");
    return 0;
}

static async Task<int> Import(string checklist, Dictionary<string, string> o)
{
    var items = ExcelChecklistReader.Read(checklist, o.GetValueOrDefault("name"));
    if (o.TryGetValue("sheets", out var sheetFilter))
    {
        var wanted = sheetFilter.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        items = items.Where(i => wanted.Contains(i.Sheet, StringComparer.OrdinalIgnoreCase)).ToList();
    }
    if (items.Count == 0) { Console.Error.WriteLine("No checklist items found."); return 1; }

    var name = o.GetValueOrDefault("name") ?? Path.GetFileNameWithoutExtension(checklist);
    var prefix = o.GetValueOrDefault("prefix") ?? RuleIds.PrefixFor(name);
    var outPath = o.GetValueOrDefault("out") ?? Path.ChangeExtension(checklist, ".rules.json");

    var purpose = o.GetValueOrDefault("purpose")?.ToLowerInvariant() is "template-spec" or "template" or "templatespec"
        ? RuleSetPurpose.TemplateSpec : RuleSetPurpose.ModelQa;
    IRuleProposer proposer;
    if (o.TryGetValue("proposals", out var replay)) proposer = new ReplayRuleProposer(replay, prefix) { Log = Console.WriteLine };
    else if (o.ContainsKey("offline")) proposer = new OfflineRuleProposer(prefix);
    else
    {
        if (Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is null && Environment.GetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN") is null)
            Console.WriteLine("Note: no ANTHROPIC_API_KEY set. If the call fails, set it or run with --offline.");
        proposer = new ClaudeRuleProposer(new AnthropicClient(), prefix) { Log = Console.WriteLine, Purpose = purpose };
    }

    Console.WriteLine($"Read {items.Count} items from {Path.GetFileName(checklist)}.");
    var proposal = await proposer.ProposeAsync(items);
    var ruleSet = new RuleSet
    {
        Name = name,
        Client = o.GetValueOrDefault("client"),
        Purpose = purpose,
        Description = purpose == RuleSetPurpose.TemplateSpec
            ? $"Template specification from {name}: what the template must contain. Used to build the template and to verify it; never run on design models. All rules start as Proposed until reviewed."
            : $"Imported from the {name} checklist. All rules start as Proposed until reviewed.",
        Rules = proposal.Rules,
    };
    RuleSetLoader.Save(ruleSet, outPath);

    var reviewPath = Path.ChangeExtension(outPath, null) + ".review.xlsx";
    ReviewWorkbook.Write(ruleSet, reviewPath, proposal.ProfileKeys);
    var profilePath = o.GetValueOrDefault("profile") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, "project-profile.json");
    if (proposal.ProfileKeys.Count > 0) ProfileTemplate.Write(proposal.ProfileKeys, profilePath);

    foreach (var w in proposal.Warnings) Console.WriteLine($"Warning: {w}");
    PrintSummary(ruleSet);
    Console.WriteLine($"\nRules:        {outPath}\nReview sheet: {reviewPath}");
    if (proposal.ProfileKeys.Count > 0) Console.WriteLine($"Profile:      {profilePath} ({proposal.ProfileKeys.Count} values to fill from the BEP)");
    Console.WriteLine("\nNext: open the review sheet, Approve/Reject each rule, then run: bimcheck review-apply <rules.json> <review.xlsx>");
    return 0;
}

static int ReviewSheet(string rulesPath)
{
    var ruleSet = RuleSetLoader.Load(rulesPath);
    var reviewPath = Path.ChangeExtension(rulesPath, null) + ".review.xlsx";
    ReviewWorkbook.Write(ruleSet, reviewPath);
    Console.WriteLine($"Review sheet written: {reviewPath}");
    return 0;
}

static int ReviewApply(string rulesPath, string reviewPath)
{
    var (updated, approved, rejected, pending) = ReviewWorkbook.ApplyDecisions(RuleSetLoader.Load(rulesPath), reviewPath);
    RuleSetLoader.Save(updated, rulesPath);
    Console.WriteLine($"Approved {approved}, rejected {rejected}, still pending {pending}. Saved {rulesPath}.");
    return 0;
}

static int Validate(string rulesPath, Dictionary<string, string> o)
{
    var ruleSet = RuleSetLoader.Load(rulesPath);
    var profile = o.TryGetValue("profile", out var p) ? ProjectProfile.Load(p) : null;
    var issues = RuleSetLoader.Validate(ruleSet, profile);
    foreach (var i in issues) Console.WriteLine($"{(i.IsError ? "ERROR" : "warn ")} {i.RuleId}: {i.Message}");
    PrintSummary(ruleSet);
    if (profile is not null)
    {
        var (a, n) = Applicability.Count(ruleSet, profile);
        Console.WriteLine($"Project scope: {a} rules apply, {n} not applicable.");
    }
    var errors = issues.Count(i => i.IsError);
    Console.WriteLine(errors == 0 ? "Valid." : $"{errors} error(s).");
    return errors == 0 ? 0 : 2;
}

static int Scope(string rulesPath, Dictionary<string, string> o)
{
    var ruleSet = RuleSetLoader.Load(rulesPath);
    var profile = o.TryGetValue("profile", out var p) && File.Exists(p) ? ProjectProfile.Load(p) : null;
    var outPath = o.GetValueOrDefault("out") ?? Path.ChangeExtension(rulesPath, null) + ".scope.xlsx";
    ScopeWorkbook.Write(ruleSet, profile, outPath);
    var (a, n) = Applicability.Count(ruleSet, profile);
    Console.WriteLine($"Scope sheet written: {outPath}\n{a} rules apply, {n} not applicable with the current profile.");
    Console.WriteLine("Tick BIM uses and rules, then run: bimcheck scope-apply <rules.json> <scope.xlsx> --profile <project-profile.json>");
    return 0;
}

static int ScopeApply(string rulesPath, string scopePath, Dictionary<string, string> o)
{
    if (!o.TryGetValue("profile", out var profilePath)) { Console.Error.WriteLine("--profile is required."); return 1; }
    var (a, n, overrides) = ScopeWorkbook.ApplyToProfile(RuleSetLoader.Load(rulesPath), scopePath, profilePath);
    Console.WriteLine($"Saved scope to {profilePath}: {a} rules apply, {n} not applicable ({overrides} individual ticks).");
    return 0;
}

static void PrintSummary(RuleSet rs)
{
    Console.WriteLine($"\nPurpose: {(rs.Purpose == RuleSetPurpose.TemplateSpec ? "template spec (build and verify a template; not run on design models)" : "model QA")}");
    Console.WriteLine($"{rs.Rules.Count} rules: " + string.Join(", ", rs.Rules.GroupBy(r => r.Automation).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
    Console.WriteLine("Status: " + string.Join(", ", rs.Rules.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
}

static Dictionary<string, string> Options(string[] rest)
{
    var o = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < rest.Length; i++)
    {
        if (!rest[i].StartsWith("--")) continue;
        var key = rest[i][2..];
        o[key] = i + 1 < rest.Length && !rest[i + 1].StartsWith("--") ? rest[++i] : "true";
    }
    return o;
}

static int Usage()
{
    Console.WriteLine("""
        bimcheck - BIM compliance checker, rule tools

          bimcheck read <checklist.xlsx>
              Show the items found in a client checklist (to confirm it was read correctly).

          bimcheck import <checklist.xlsx> [--out rules.json] [--name "Client QA"] [--client "Client"]
                          [--prefix KSIA] [--sheets "Sheet1,Sheet2"] [--offline | --proposals saved.json]
                          [--purpose model-qa | template-spec]
              Turn a checklist into proposed rules with Claude (needs ANTHROPIC_API_KEY),
              plus an Excel review sheet and a project-profile template.
              Use --purpose template-spec for template-creation proposals: the result describes what a
              DWT/RTE must contain, is used to build and verify templates, and never runs on design models.

          bimcheck review-apply <rules.json> <rules.review.xlsx>
              Write your Approve / Reject decisions back into the rule set.

          bimcheck review-sheet <rules.json>
              Re-create the review sheet from a rule set.

          bimcheck scope <rules.json> [--profile project-profile.json] [--out scope.xlsx]
              Tick sheet: choose the project's BIM uses (3D coordination, 4D, 5D...) and tick rules on/off.

          bimcheck scope-apply <rules.json> <scope.xlsx> --profile project-profile.json
              Save the ticks into the project profile. Unticked rules show as "Not applicable" with the reason
              and are left out of the pass/fail score.

          bimcheck validate <rules.json> [--profile project-profile.json]
              Check a rule set is well-formed and that the profile has every value it needs.
        """);
    return 1;
}
