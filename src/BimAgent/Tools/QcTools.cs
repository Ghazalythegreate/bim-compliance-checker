using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Packages;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;

namespace BimAgent.Tools;

// The quality-check tools. Pass / fail always comes from the check engine; the agent reads, groups and explains.

public sealed class ListFilesTool : AgentTool
{
    public override string Name => "list_files";
    public override string Description =>
        "List the files in the BIM Agent folder: model packages exported from Revit / Civil 3D (packages), client rule sets and project profiles (rules), " +
        "client documents such as BEP, EIR, naming standards, LOIN and checklists (documents), and reports the agent has written (outputs). Newest first.";
    public override JsonObject Schema => S(("area", PStr("Which folder. Default all.", "packages", "rules", "documents", "outputs", "all"), false));
    public override string Activity(JsonElement input) => "Looking at the files";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var area = Str(input, "area") ?? "all";
        var areas = area == "all"
            ? Enum.GetValues<Workspace.Area>()
            : [Enum.Parse<Workspace.Area>(area, ignoreCase: true)];
        var result = new JsonObject();
        foreach (var a in areas)
            result[a.ToString().ToLowerInvariant()] = new JsonArray(ctx.Workspace.List(a).Take(60)
                .Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["kb"] = f.Size / 1024, ["modified"] = f.Modified.ToString("yyyy-MM-dd HH:mm") }).ToArray());
        return Task.FromResult(ToolOutput.Ok(result.ToJsonString(AgentJson.Options)));
    }
}

public sealed class OpenPackageTool : AgentTool
{
    public override string Name => "open_package";
    public override string Description =>
        "Open a model package and summarise it: which model and product it came from, when, the rule set and profile chosen on the work PC, " +
        "model-level values (units, coordinate system, file size...), element counts by kind and category, collections read, pictures included, and anything the add-in could not read.";
    public override JsonObject Schema => S(("package", PStr("Package file name (or a unique part of it)."), true));
    public override string Activity(JsonElement input) => $"Opening {Str(input, "package")}";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (path, pkg) = ctx.Package(Req(input, "package"));
        var m = pkg.Model;
        var summary = new
        {
            package = Path.GetFileName(path),
            model = m.FileName,
            platform = m.Platform,
            readBy = m.ReadBy,
            exported = pkg.Manifest.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
            ruleSetOnWorkPc = pkg.Manifest.RuleSet,
            profileOnWorkPc = pkg.Manifest.Profile,
            checkOnWorkPc = pkg.Manifest.CheckSummary,
            ruleFilesInPackage = pkg.RuleFiles.Keys,
            document = m.Document,
            elements = m.Elements.Count,
            byKind = m.Elements.GroupBy(e => e.Kind).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count()),
            byCategory = m.Elements.Where(e => e.Category is not null).GroupBy(e => e.Category!).OrderByDescending(g => g.Count()).Take(40).ToDictionary(g => g.Key, g => g.Count()),
            collections = m.Collections.ToDictionary(c => c.Key, c => c.Value.Count),
            pictures = pkg.Pictures.Count,
            couldNotRead = m.ReadNotes,
            geometryTolerances = m.Tolerances,
        };
        return Task.FromResult(ToolOutput.Json(summary));
    }
}

public sealed class RunChecksTool : AgentTool
{
    public override string Name => "run_checks";
    public override string Description =>
        "Run a client rule set (plus the built-in geometry and connection checks) on a model package. Returns one line per rule: id, status " +
        "(Pass, Fail, Review, NotChecked, NotApplicable, Manual), message and number of issues. This is the evidence: never change or invent a result. " +
        "Without rule_set it uses the rule set chosen on the work PC. Use get_findings for the items behind a rule.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("rule_set", PStr("Rule set file in the rules folder (*.rules.json). Optional."), false),
        ("profile", PStr("Project profile file in the rules folder. Optional; by default the one matching the rule set."), false),
        ("include_geometry", PBool("Include the built-in geometry and connection checks. Default true."), false),
        ("include_proposed", PBool("Also run rules not yet approved by the person (they are labelled notApproved). Default true."), false));
    public override string Activity(JsonElement input) => $"Running the checks on {Str(input, "package")}";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (path, pkg) = ctx.Package(Req(input, "package"));
        var (rulesPath, rules) = ResolveRules(ctx, pkg, Str(input, "rule_set"));
        var (profilePath, profile) = ResolveProfile(ctx, pkg, Str(input, "profile"), rulesPath);
        if (Bool(input, "include_geometry", true) && BuiltInRules.TakesGeometry(rules)) rules = BuiltInRules.WithGeometry(rules);

        var runner = new CheckRunner(rules, profile, new CheckOptions { IncludeProposed = Bool(input, "include_proposed", true), Register = Register(pkg, profile) });
        var report = runner.Run(pkg.Model, profilePath is null ? null : Path.GetFileNameWithoutExtension(profilePath));
        ctx.Checks[path] = new CheckRun(path, rulesPath, profilePath, report);

        var rows = HtmlReport.Order(report.Results).Select(r => new
        {
            id = r.Rule.Id,
            @ref = r.Rule.Source.Ref,
            title = r.Rule.Title,
            status = r.Status.ToString(),
            severity = r.Rule.Severity.ToString(),
            message = r.Message,
            issues = r.FailCount > 0 ? r.FailCount : r.Findings.Count,
            pictures = r.Findings.Count(f => f.ElementId is not null && pkg.Pictures.ContainsKey(f.ElementId)),
            notApproved = r.Rule.Status == RuleStatus.Proposed ? true : (bool?)null,
        });
        return Task.FromResult(ToolOutput.Json(new
        {
            ruleSet = Path.GetFileName(rulesPath) is { } rn && rn.Length > 0 ? rn : rules.Name,
            profile = profilePath is null ? null : Path.GetFileName(profilePath),
            score = report.Score,
            counts = Enum.GetValues<ResultStatus>().ToDictionary(s => s.ToString(), report.Count),
            skipped = report.SkippedNote,
            results = rows,
            couldNotRead = pkg.Model.ReadNotes,
        }));
    }

    internal static (string Path, RuleSet Rules) ResolveRules(AgentContext ctx, ModelPackage pkg, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var p = ctx.Workspace.Resolve(Workspace.Area.Rules, name);
            return (p, RuleSetLoader.Load(p));
        }
        if (pkg.Manifest.RuleSet is { } chosen)
        {
            var local = Path.Combine(ctx.Workspace.Rules, chosen);
            var inRules = File.Exists(local) ? local : ctx.Workspace.List(Workspace.Area.Rules).Select(f => Path.Combine(ctx.Workspace.Rules, f.Name))
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), chosen, StringComparison.OrdinalIgnoreCase));
            if (inRules is not null) return (inRules, RuleSetLoader.Load(inRules));
            if (pkg.RuleFiles.TryGetValue(chosen, out var json)) return ("(package) " + chosen, RuleSetLoader.Parse(json));
        }
        var all = ctx.Workspace.List(Workspace.Area.Rules).Where(f => f.Name.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name).ToList();
        throw new AgentToolException($"Which rule set? None was chosen on the work PC. Rule sets available: {(all.Count == 0 ? "(none yet)" : string.Join(", ", all))}.");
    }

    /// <summary>The MIDP / register the work PC used (saved in the package as CSV), for the splash screen checks.</summary>
    internal static BimChecker.Core.Registers.DocumentRegister? Register(ModelPackage pkg, ProjectProfile profile)
    {
        if (!pkg.RuleFiles.TryGetValue(ModelPackage.RegisterFileName, out var csv)) return null;
        var key = profile.HasValue("$profile.register.keyColumn") ? profile.ResolveString("$profile.register.keyColumn") : null;
        try { return BimChecker.Core.Registers.DocumentRegister.FromCsv(csv, "MIDP (from the package)", key); }
        catch (Exception) { return null; }
    }

    internal static (string? Path, ProjectProfile Profile) ResolveProfile(AgentContext ctx, ModelPackage pkg, string? name, string rulesPath)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var p = ctx.Workspace.Resolve(Workspace.Area.Rules, name);
            return (p, ProjectProfile.Load(p));
        }
        // Same first word as the rule set: ksia-qa.rules.json goes with ksia.project-profile.json.
        var word = FirstWord(Path.GetFileName(rulesPath.Replace("(package) ", "")));
        var match = ctx.Workspace.List(Workspace.Area.Rules)
            .Where(f => !f.Name.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        && !f.Name.EndsWith(".proposals.json", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("extraction", StringComparison.OrdinalIgnoreCase)
                        && FirstWord(Path.GetFileName(f.Name)) == word)
            .Select(f => Path.Combine(ctx.Workspace.Rules, f.Name)).FirstOrDefault();
        if (match is not null) return (match, ProjectProfile.Load(match));
        if (pkg.Manifest.Profile is { } chosen && pkg.RuleFiles.TryGetValue(chosen, out var json))
            return ("(package) " + chosen, new ProjectProfile(JsonNode.Parse(json) ?? new JsonObject()));
        return (null, new ProjectProfile(new JsonObject()));
    }

    private static string FirstWord(string name) => new string(name.TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}

public sealed class GetFindingsTool : AgentTool
{
    public override string Name => "get_findings";
    public override string Description =>
        "The items behind one rule from the last run_checks on a package: element id, name, category, problem, value found, suggested fix, and whether a picture exists. " +
        "Also returns the rule's source text from the client checklist, what it expects and how to fix it.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("rule_id", PStr("Rule id from run_checks."), true),
        ("offset", PInt("Skip this many items. Default 0."), false),
        ("limit", PInt("Most items to return. Default 60, max 200."), false));
    public override string Activity(JsonElement input) => $"Reading the issues for {Str(input, "rule_id")}";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var run = ctx.LastCheck(Req(input, "package"));
        var (_, pkg) = ctx.Package(Req(input, "package"));
        var id = Req(input, "rule_id");
        var res = run.Report.Results.FirstOrDefault(r => string.Equals(r.Rule.Id, id, StringComparison.OrdinalIgnoreCase))
                  ?? throw new AgentToolException($"No rule {id} in the last check.");
        int offset = Math.Max(0, Int(input, "offset", 0)), limit = Math.Clamp(Int(input, "limit", 60), 1, 200);
        return Task.FromResult(ToolOutput.Json(new
        {
            rule = res.Rule.Id,
            title = res.Rule.Title,
            status = res.Status.ToString(),
            message = res.Message,
            expected = res.Expected,
            howToFix = res.FixInstruction,
            fixType = res.Rule.Fix?.Type,
            source = new { checklist = res.Rule.Source.Checklist, sheet = res.Rule.Source.Sheet, @ref = res.Rule.Source.Ref, text = res.Rule.Source.Text },
            total = Math.Max(res.FailCount, res.Findings.Count),
            listed = res.Findings.Count,
            items = res.Findings.Skip(offset).Take(limit).Select(f => new
            {
                id = f.ElementId,
                name = f.ElementName,
                category = f.Category,
                problem = f.Problem,
                found = f.Found,
                suggested = f.Suggested,
                picture = f.ElementId is not null && pkg.Pictures.ContainsKey(f.ElementId) ? true : (bool?)null,
            }),
        }));
    }
}

public sealed class SearchElementsTool : AgentTool
{
    public override string Name => "search_elements";
    public override string Description =>
        "Search the elements in a package by text in the name, kind, category or a property value. Use it to look into a cause, e.g. all pipes in one network, " +
        "all elements using a family, or elements whose Layer contains 'STORM'. Returns id, kind, category, name and the asked-for properties.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("text", PStr("Text to find in the name (case-insensitive). Optional."), false),
        ("kind", PStr("Element kind, e.g. Pipe, Structure, Family, FamilyInstance, View, Sheet, Layer, Workset. Optional."), false),
        ("category", PStr("Revit category or Civil 3D object type. Optional."), false),
        ("property", PStr("Property to filter on or show. Optional."), false),
        ("value_contains", PStr("Only elements whose property contains this text. Needs property."), false),
        ("limit", PInt("Most results. Default 50, max 300."), false));
    public override string Activity(JsonElement input) => "Searching the model data";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (_, pkg) = ctx.Package(Req(input, "package"));
        string? text = Str(input, "text"), kind = Str(input, "kind"), cat = Str(input, "category"), prop = Str(input, "property"), val = Str(input, "value_contains");
        bool Has(string? hay, string? needle) => needle is null || (hay ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase);
        var hits = pkg.Model.Elements.Where(e =>
            Has(e.Name, text) &&
            (kind is null || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase) || (e.AlsoKinds?.Contains(kind, StringComparer.OrdinalIgnoreCase) ?? false)) &&
            (cat is null || Has(e.Category, cat)) &&
            (prop is null || val is null || Has(e.Get(prop), val))).ToList();
        var limit = Math.Clamp(Int(input, "limit", 50), 1, 300);
        return Task.FromResult(ToolOutput.Json(new
        {
            found = hits.Count,
            shown = Math.Min(limit, hits.Count),
            items = hits.Take(limit).Select(e => new
            {
                id = e.Id, kind = e.Kind, category = e.Category, name = e.Name,
                value = prop is null ? null : e.Get(prop),
            }),
        }));
    }
}

public sealed class InspectElementTool : AgentTool
{
    public override string Name => "inspect_element";
    public override string Description =>
        "Everything the package holds about one element: kind, category, name and all properties read (e.g. for a pipe: network, start and end structure, inverts, slope, size, layer). " +
        "Also lists the issues on it from the last check.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("element_id", PStr("Element id (Revit element id or Civil 3D handle)."), true));
    public override string Activity(JsonElement input) => $"Looking closer at element {Str(input, "element_id")}";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (path, pkg) = ctx.Package(Req(input, "package"));
        var id = Req(input, "element_id");
        var e = pkg.Model.Elements.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? throw new AgentToolException($"No element with id {id} in this package.");
        var issues = ctx.Checks.TryGetValue(path, out var run)
            ? run.Report.Results.SelectMany(r => r.Findings.Where(f => string.Equals(f.ElementId, id, StringComparison.OrdinalIgnoreCase))
                .Select(f => new { rule = r.Rule.Id, problem = f.Problem, found = f.Found, suggested = f.Suggested })).ToList()
            : null;
        return Task.FromResult(ToolOutput.Json(new
        {
            id = e.Id, kind = e.Kind, alsoKinds = e.AlsoKinds, category = e.Category, name = e.Name, properties = e.Props,
            picture = pkg.Pictures.ContainsKey(e.Id) ? true : (bool?)null,
            issues,
        }));
    }
}

public sealed class ViewPicturesTool : AgentTool
{
    public override string Name => "view_pictures";
    public override string Description =>
        "Look at the pictures the add-in took of elements with geometry or connection problems (the element is highlighted in red). " +
        "They are also shown to the person in the chat. Up to 6 at a time.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("element_ids", PStrList("Element ids that have pictures (see get_findings)."), true),
        ("caption", PStr("Short caption for the person, e.g. 'Pipes not attached to a manhole'."), false));
    public override string Activity(JsonElement input) => "Looking at the pictures";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (path, pkg) = ctx.Package(Req(input, "package"));
        var ids = StrList(input, "element_ids").Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
        var have = ids.Where(pkg.Pictures.ContainsKey).ToList();
        var missing = ids.Except(have, StringComparer.OrdinalIgnoreCase).ToList();
        if (have.Count == 0) return Task.FromResult(ToolOutput.Error($"No pictures for {string.Join(", ", ids)}. Elements with pictures: {string.Join(", ", pkg.Pictures.Keys.Take(30))}"));
        ctx.Session.Emit("pictures", new JsonObject
        {
            ["caption"] = Str(input, "caption"),
            ["items"] = new JsonArray(have.Select(id => (JsonNode)new JsonObject
            {
                ["url"] = ctx.PictureUrl(path, id),
                ["label"] = pkg.Model.Elements.FirstOrDefault(e => e.Id == id)?.Label ?? id,
            }).ToArray()),
        });
        return Task.FromResult(new ToolOutput
        {
            Text = $"Pictures of {string.Join(", ", have)} (in that order), now also shown to the person."
                   + (missing.Count > 0 ? $" No picture for: {string.Join(", ", missing)}." : ""),
            Pictures = have.Select(id => pkg.Pictures[id]).ToList(),
        });
    }
}

public sealed class ComparePackagesTool : AgentTool
{
    public override string Name => "compare_packages";
    public override string Description =>
        "Compare two packages of the same model (an earlier and a later export) with the same rules: which issues were fixed, which are new and which are still open, per rule.";
    public override JsonObject Schema => S(
        ("older", PStr("Earlier package."), true),
        ("newer", PStr("Later package."), true),
        ("rule_set", PStr("Rule set. Optional: the one chosen on the work PC for the newer package."), false),
        ("profile", PStr("Project profile. Optional."), false));
    public override string Activity(JsonElement input) => "Comparing with the earlier package";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (_, oldPkg) = ctx.Package(Req(input, "older"));
        var (newPath, newPkg) = ctx.Package(Req(input, "newer"));
        var (rulesPath, rules) = RunChecksTool.ResolveRules(ctx, newPkg, Str(input, "rule_set"));
        var (profilePath, profile) = RunChecksTool.ResolveProfile(ctx, newPkg, Str(input, "profile"), rulesPath);
        if (BuiltInRules.TakesGeometry(rules)) rules = BuiltInRules.WithGeometry(rules);
        var oldRep = new CheckRunner(rules, profile, new CheckOptions { IncludeProposed = true, Register = RunChecksTool.Register(oldPkg, profile) }).Run(oldPkg.Model);
        var newRep = new CheckRunner(rules, profile, new CheckOptions { IncludeProposed = true, Register = RunChecksTool.Register(newPkg, profile) }).Run(newPkg.Model);
        ctx.Checks[newPath] = new CheckRun(newPath, rulesPath, profilePath, newRep);

        static string Key(Finding f) => $"{f.ElementId}|{f.Problem}";
        var rows = new List<object>();
        int fixedTotal = 0, newTotal = 0, openTotal = 0;
        foreach (var nr in newRep.Results)
        {
            var or = oldRep.Results.FirstOrDefault(r => r.Rule.Id == nr.Rule.Id);
            var before = or?.Findings.Select(Key).ToHashSet() ?? [];
            var after = nr.Findings.Select(Key).ToHashSet();
            int fixedN = before.Count(k => !after.Contains(k)), newN = after.Count(k => !before.Contains(k)), open = after.Count(before.Contains);
            fixedTotal += fixedN; newTotal += newN; openTotal += open;
            if (fixedN + newN + open == 0 && or?.Status == nr.Status) continue;
            rows.Add(new { rule = nr.Rule.Id, title = nr.Rule.Title, before = or?.Status.ToString(), after = nr.Status.ToString(), @fixed = fixedN, @new = newN, stillOpen = open });
        }
        return Task.FromResult(ToolOutput.Json(new
        {
            older = new { model = oldPkg.Model.FileName, exported = oldPkg.Manifest.CreatedAt, score = oldRep.Score },
            newer = new { model = newPkg.Model.FileName, exported = newPkg.Manifest.CreatedAt, score = newRep.Score },
            totals = new { @fixed = fixedTotal, @new = newTotal, stillOpen = openTotal },
            rules = rows,
        }));
    }
}
