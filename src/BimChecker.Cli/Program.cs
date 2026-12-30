using Anthropic;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;
using BimChecker.Importer;
using BimChecker.Importer.Standards;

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
        "standards" when args.Length >= 3 && args[1] == "read" => StandardsRead(args[2..]),
        "standards" when args.Length >= 3 && args[1] == "extract" => await StandardsExtract(args[2..]),
        "standards" when args.Length >= 3 && args[1] == "apply" => StandardsApply(args[2], Options(args[3..])),
        "standards" when args.Length >= 5 && args[1] == "name" => StandardsName(args[2], args[3], args[4..]),
        "coverage" when args.Length >= 2 => Coverage(args[1], Options(args[2..])),
        "check" when Positional(args[1..]).Count >= 2 => Check(Positional(args[1..])[0], Positional(args[1..])[1], Options(args[1..])),
        "drawings" when args.Length >= 2 => Drawings(args[1], Options(args[2..])),
        "reference" when args.Length >= 2 => Reference(args[1], Options(args[2..])),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

// Drawing check on PDFs (a file or a folder). DWGs need the Civil 3D add-in, which can read them.
static int Drawings(string path, Dictionary<string, string> o)
{
    if (!o.TryGetValue("rules", out var rulesFolder) || !o.TryGetValue("profile", out var profilePath))
    { Console.Error.WriteLine("drawings needs --rules <folder> and --profile <profile.json>."); return 1; }
    var profile = ProjectProfile.Load(profilePath);
    var titleBlocks = RuleSetLoader.FindTool(rulesFolder, "titleblocks") ?? throw new InvalidDataException("No title block rule set in " + rulesFolder);
    var layers = RuleSetLoader.FindTool(rulesFolder, "model");
    var register = o.TryGetValue("register", out var reg)
        ? BimChecker.Core.Registers.DocumentRegister.Load(reg, profile.ResolveString("$profile.register.sheet"), profile.ResolveString("$profile.register.keyColumn")) : null;
    var pdfs = File.Exists(path) ? [path] : Directory.GetFiles(path, "*.pdf", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
    var off = o.TryGetValue("off", out var x) ? x.Split(',') : [];
    var check = new BimChecker.Core.Drawings.DrawingCheck(RuleSetLoader.Load(titleBlocks), layers is null ? null : RuleSetLoader.Load(layers), profile, register, off);
    var report = check.Run(pdfs.Select(f => BimChecker.Pdf.PdfDrawingReader.Read(f, profile)).ToList(), path);
    foreach (var d in report.Drawings)
    {
        Console.WriteLine($"\n{d.Number} [{d.Files}] {d.Status}: {d.Wrong} wrong, {d.ToCheck} to check");
        foreach (var f in d.Findings) Console.WriteLine($"  {(f.ForReview ? "check" : "WRONG")} {f.Source,-11} {f.Problem}");
        foreach (var n in d.Notes) Console.WriteLine($"  note  {n}");
        Console.WriteLine("  --- comment ---\n" + d.Comment);
    }
    if (o.TryGetValue("out", out var json)) File.WriteAllText(json, report.ToJson());
    return 0;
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

static int StandardsRead(string[] paths)
{
    foreach (var path in paths.Where(p => !p.StartsWith("--")))
    {
        var doc = StandardsDocument.Read(path);
        Console.WriteLine($"\n== {doc.Name}\n   number {doc.Number ?? "-"}, revision {doc.Revision ?? "-"}, title {doc.Title ?? "-"}");
        Console.WriteLine($"   {doc.Chunks.Count} text sections, {doc.Chunks.Sum(c => c.Text.Length):N0} characters");
        foreach (var t in doc.CodeTables)
            Console.WriteLine($"   code table [{t.Id}] {t.Title} ({t.Location}): {t.Codes.Count} codes, e.g. {string.Join(", ", t.Codes.Take(4).Select(kv => $"{kv.Key}={kv.Value}"))}");
        if (paths.Contains("--text")) Console.WriteLine(doc.ToPromptText());
    }
    return 0;
}

static async Task<int> StandardsExtract(string[] rest)
{
    var docs = rest.TakeWhile(a => !a.StartsWith("--")).ToList();
    var o = Options(rest.SkipWhile(a => !a.StartsWith("--")).ToArray());
    var ruleSet = o.TryGetValue("rules", out var rp) ? RuleSetLoader.Load(rp) : null;
    var profile = o.TryGetValue("profile", out var pp) && File.Exists(pp) ? ProjectProfile.Load(pp) : null;
    var needed = StandardsExtractor.NeededKeys(ruleSet, profile);

    StandardsExtractor extractor;
    if (o.TryGetValue("replay", out var replay)) extractor = new ReplayStandardsExtractor(ExtractionFile.Load(replay));
    else if (Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 }) extractor = new ClaudeStandardsExtractor(new AnthropicClient());
    else { Console.Error.WriteLine("Set ANTHROPIC_API_KEY to read documents with Claude, or pass --replay saved-extraction.json."); return 1; }

    var results = new List<(StandardsDocument, DocumentExtraction)>();
    foreach (var path in docs)
    {
        var doc = StandardsDocument.Read(path);
        Console.WriteLine($"Reading {doc.Name} ({doc.Chunks.Count} sections, {doc.CodeTables.Count} code tables)...");
        var result = await extractor.ExtractAsync(doc, needed);
        Console.WriteLine($"  {result.Values.Count} values, {result.NamingSchemes.Count} naming schemes, {result.NotFound.Count} not found, {result.Notes.Count} notes");
        results.Add((doc, result));
    }
    var merge = StandardsMerge.Build(results, needed);
    var outPath = o.GetValueOrDefault("out") ?? "standards.review.xlsx";
    ExtractionWorkbook.Write(merge, needed, outPath);
    if (o.TryGetValue("save", out var savePath)) new ExtractionFile { Documents = results.Select(r => r.Item2).ToList() }.Save(savePath);

    Console.WriteLine($"\nReview sheet: {outPath}");
    Console.WriteLine($"{merge.Keys.Count} values found ({merge.Keys.Count(k => k.IsConflict)} where documents disagree), {merge.Schemes.Count} naming schemes, {merge.Gaps.Count} needed values not found.");
    Console.WriteLine("Approve / Reject each row, then run: bimcheck standards apply <review.xlsx> --profile <project-profile.json>");
    return 0;
}

static int StandardsApply(string reviewPath, Dictionary<string, string> o)
{
    if (!o.TryGetValue("profile", out var profilePath)) { Console.Error.WriteLine("--profile is required."); return 1; }
    var r = ExtractionWorkbook.Apply(reviewPath, profilePath);
    Console.WriteLine($"Saved to {profilePath}: {r.ValuesSaved} values, {r.SchemesSaved} naming schemes, {r.CodeListsSaved} code lists. {r.Pending} rows still undecided.");
    if (r.Conflicts.Count > 0) Console.WriteLine($"Still in conflict (approve one value): {string.Join(", ", r.Conflicts)}");
    return 0;
}

static int StandardsName(string profilePath, string schemeKey, string[] names)
{
    var standards = new ProfileStandards(ProjectProfile.Load(profilePath));
    if (!standards.Schemes().TryGetValue(schemeKey, out var scheme))
    {
        Console.Error.WriteLine($"No naming scheme '{schemeKey}' in the profile. Known: {string.Join(", ", standards.Schemes().Keys)}");
        return 1;
    }
    Console.WriteLine($"{scheme.Name}: {scheme.ToTemplate()}");
    foreach (var name in names)
    {
        var d = scheme.Diagnose(name, standards);
        Console.WriteLine(d.Ok ? $"  OK    {name}" : $"  FAIL  {name}\n        {string.Join("\n        ", d.Problems)}{(d.SuggestedName is { } s ? $"\n        Suggested: {s}" : "")}");
    }
    return 0;
}

static int Check(string rulesPath, string modelJson, Dictionary<string, string> o)
{
    // Re-runs the checks on model data saved by the Revit / Civil 3D add-in ("Save model data").
    // rulesPath may be a folder with one rule set per tool (hsr-splash, hsr-model, ...): --tool picks one.
    string? tool = o.GetValueOrDefault("tool");
    if (Directory.Exists(rulesPath))
    {
        if (tool is null) { Console.Error.WriteLine("Give --tool splash|titleblocks|model|graphical|nongraphical with a rules folder."); return 1; }
        rulesPath = RuleSetLoader.FindTool(rulesPath, tool) ?? throw new FileNotFoundException($"No rule set for the tool '{tool}' in {rulesPath}.");
    }
    var rules = RuleSetLoader.Load(rulesPath);
    tool ??= rules.Tool;
    if (o.ContainsKey("geometry") && BimChecker.Core.Engine.BuiltInRules.TakesGeometry(rules)) rules = BimChecker.Core.Engine.BuiltInRules.WithGeometry(rules);
    var profile = o.TryGetValue("profile", out var pp) ? ProjectProfile.Load(pp) : new ProjectProfile(new System.Text.Json.Nodes.JsonObject());
    var model = BimChecker.Core.Engine.ModelSnapshot.FromJson(File.ReadAllText(modelJson));
    BimChecker.Core.Registers.DocumentRegister? register = null;
    if (o.TryGetValue("register", out var regPath))
    {
        string? Setting(string key) => profile.HasValue(key) ? profile.ResolveString(key) : null;
        register = BimChecker.Core.Registers.DocumentRegister.Load(regPath, Setting("$profile.register.sheet"), Setting("$profile.register.keyColumn"));
        Console.WriteLine($"Register: {register}");
    }
    var runner = new BimChecker.Core.Engine.CheckRunner(rules, profile, new() { IncludeProposed = !o.ContainsKey("approved-only"), Register = register });
    var report = runner.Run(model, pp is null ? null : Path.GetFileName(pp));
    foreach (var r in BimChecker.Core.Engine.HtmlReport.Order(report.Results))
        Console.WriteLine($"{BimChecker.Core.Engine.HtmlReport.Label(r.Status),-14} {r.Rule.Id,-24} {r.Message}");
    Console.WriteLine($"\nScore {report.Score?.ToString() ?? "-"}% · pass {report.Count(BimChecker.Core.Engine.ResultStatus.Pass)} · fail {report.Count(BimChecker.Core.Engine.ResultStatus.Fail)} · review {report.Count(BimChecker.Core.Engine.ResultStatus.Review)} · not checked {report.Count(BimChecker.Core.Engine.ResultStatus.NotChecked)} · manual {report.Count(BimChecker.Core.Engine.ResultStatus.Manual)} · n/a {report.Count(BimChecker.Core.Engine.ResultStatus.NotApplicable)}");
    if (report.SkippedNote is { } skippedNote) Console.WriteLine(skippedNote);
    if (o.TryGetValue("json", out var jsonOut))
    {
        File.WriteAllText(jsonOut, BimChecker.Core.Engine.ReportJson.Write(report, tool));
        Console.WriteLine($"Findings (JSON): {jsonOut}");
    }
    if (o.TryGetValue("review", out var reviewBase))
    {
        // Review comments for an ACC review: text to paste, findings file and instructions for a browser agent.
        var doc = register?.Find(model.FileName) is { } row ? row[register.KeyColumn] : null;
        var regName = profile.HasValue("$profile.register.name") ? profile.ResolveString("$profile.register.name") : register is null ? null : "register";
        var rc = BimChecker.Core.Review.ReviewComments.From(report, profile, doc, regName);
        File.WriteAllText(reviewBase + ".txt", rc.ToText());
        File.WriteAllText(reviewBase + ".json", rc.ToJson());
        File.WriteAllText(reviewBase + " - for Claude in Chrome.md", rc.AgentInstructions(Path.GetFileName(reviewBase) + ".json", Path.GetFileName(reviewBase) + ".txt"));
        Console.WriteLine($"Review comments ({rc.Comments.Count}): {reviewBase}.txt, .json, - for Claude in Chrome.md");
    }
    if (o.TryGetValue("out", out var outPath))
    {
        File.WriteAllText(outPath, BimChecker.Core.Engine.HtmlReport.Build(report));
        Console.WriteLine($"Report: {outPath}");
    }
    return 0;
}

static int Coverage(string rulesPath, Dictionary<string, string> o)
{
    if (!o.TryGetValue("profile", out var profilePath)) { Console.Error.WriteLine("--profile is required."); return 1; }
    var ruleSet = RuleSetLoader.Load(rulesPath);
    var profile = ProjectProfile.Load(profilePath);
    var rows = RuleCoverage.For(ruleSet, profile);
    foreach (var g in rows.GroupBy(r => r.Status).OrderBy(g => g.Key))
        Console.WriteLine($"{CoverageWorkbook.Label(g.Key),-18} {g.Count(),4} rules");
    var keys = RuleCoverage.Keys(ruleSet, profile);
    var inScope = keys.Where(k => k.InScope).ToList();
    Console.WriteLine($"\nProfile values for rules in scope: {inScope.Count(k => k.Supplied)} of {inScope.Count} supplied, {inScope.Count(k => k.Conflict)} in conflict, {inScope.Count(k => !k.Supplied && !k.Conflict)} missing.");
    foreach (var k in inScope.Where(k => !k.Supplied)) Console.WriteLine($"  {(k.Conflict ? "conflict" : "missing "),-8} {k.Key}  ({string.Join(", ", k.RuleIds)})");
    var outOfScope = keys.Where(k => !k.InScope && !k.Supplied).Select(k => k.Key).ToList();
    if (outOfScope.Count > 0) Console.WriteLine($"Not needed (only used by rules out of scope): {string.Join(", ", outOfScope)}");
    var outPath = o.GetValueOrDefault("out") ?? Path.ChangeExtension(rulesPath, null) + ".coverage.xlsx";
    CoverageWorkbook.Write(ruleSet, profile, outPath);
    Console.WriteLine($"\nGap report: {outPath}");
    return 0;
}

static void PrintSummary(RuleSet rs)
{
    Console.WriteLine($"\nPurpose: {(rs.Purpose == RuleSetPurpose.TemplateSpec ? "template spec (build and verify a template; not run on design models)" : "model QA")}");
    Console.WriteLine($"{rs.Rules.Count} rules: " + string.Join(", ", rs.Rules.GroupBy(r => r.Automation).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
    Console.WriteLine("Status: " + string.Join(", ", rs.Rules.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
}

/// <summary>The arguments that are not options or option values, so options can come anywhere ("check rules --tool splash model.json").</summary>
// Shows what a reference model file (from "Collect reference model" in Civil 3D) holds, re-suggests the network types
// and, with --pictures <folder>, writes its plan pictures.
static int Reference(string path, Dictionary<string, string> options)
{
    var m = BimChecker.Core.Reference.ReferencePackage.Load(path);
    if (m.Networks.Any(n => n.SuggestedReason is null)) BimChecker.Core.Reference.NetworkClassifier.Classify(m);
    Console.Write(BimChecker.Core.Reference.ReferencePackage.Summary(m));
    if (options.TryGetValue("pictures", out var dir))
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "overview.svg"), BimChecker.Core.Reference.ReferencePictures.Overview(m));
        foreach (var n in m.Networks)
            File.WriteAllText(Path.Combine(dir, BimChecker.Core.Reference.ReferencePackage.SafeFileName(n.Name) + ".svg"), BimChecker.Core.Reference.ReferencePictures.Network(m, n));
        Console.WriteLine($"Pictures: {dir}");
    }
    return 0;
}

static List<string> Positional(string[] rest)
{
    var list = new List<string>();
    for (int i = 0; i < rest.Length; i++)
    {
        if (rest[i].StartsWith("--")) { if (i + 1 < rest.Length && !rest[i + 1].StartsWith("--")) i++; continue; }
        list.Add(rest[i]);
    }
    return list;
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

          bimcheck standards read <document.docx|xlsx> [...] [--text]
              Show what was read from client standards (sections, code tables).

          bimcheck standards extract <BEP.docx> <naming.xlsx> ... [--rules rules.json] [--profile project-profile.json]
                                     [--out standards.review.xlsx] [--save extraction.json] [--replay extraction.json]
              Read the client's BEP, EIR, naming standard, LOIN... with Claude and find the values the rules need,
              each with document, location and quote. Naming conventions become checkable schemes.
              Writes a review sheet; nothing is used until you approve it.

          bimcheck standards apply <standards.review.xlsx> --profile project-profile.json
              Save approved values and naming schemes (with their sources) into the project profile.

          bimcheck standards name <project-profile.json> <scheme> <name> [...]
              Test names against a naming scheme and get a suggested corrected name.

          bimcheck coverage <rules.json> --profile project-profile.json [--out coverage.xlsx]
              Gap report: which rules have every value they need, which are missing, which are in conflict.

          bimcheck check <rules.json | rules folder --tool splash|titleblocks|model|graphical|nongraphical> <model-data.json> [--profile project-profile.json] [--json findings.json] [--geometry] [--out report.html] [--approved-only] [--register midp-export.xlsx] [--review <base name>]
              Run the checks on model data saved by the Revit / Civil 3D add-in ("Save model data").

          bimcheck drawings <pdf | folder> --rules <rules folder> --profile <profile.json> [--register <MIDP.xlsx>] [--off pairs,scale...] [--out findings.json]
              Check drawing PDFs: title block against the MIDP, with a comment per drawing to paste in ACC. (DWGs: Civil 3D add-in.)

          bimcheck reference <reference model.zip | reference.json> [--pictures <folder>]
              Show what a reference model (Civil 3D "Collect reference model") holds: networks, their types and why.
        """);
    return 1;
}
