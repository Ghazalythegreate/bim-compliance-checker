using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Importer;
using ClosedXML.Excel;

namespace BimChecker.Tests;

public class ExcelChecklistReaderTests
{
    [Fact]
    public void Reads_qa_table_layout_with_merged_categories()
    {
        var items = ExcelChecklistReader.Read(Fixtures.QaTable(Fixtures.TempDir()), "QA");

        Assert.Equal(3, items.Count); // cover sheet ignored
        Assert.All(items, i => Assert.Equal("C3D QA", i.Sheet));
        Assert.Equal(["1.1", "1.2", "2.1"], items.Select(i => i.Ref));
        Assert.Equal(["Project Setup", "Project Setup", "Model Checking"], items.Select(i => i.Category));
        Assert.Equal("Units", items[0].Title);
        Assert.Equal("Model has units as per approved BEP", items[0].Description);
        Assert.Equal("High", items[0].Importance);
    }

    [Fact]
    public void Reads_template_layout_with_bold_section_headings()
    {
        var items = ExcelChecklistReader.Read(Fixtures.TemplateList(Fixtures.TempDir()), "T");

        Assert.Equal(["Units set up in Metric", "Model Coordinate System", "Pipe Styles"], items.Select(i => i.Title));
        Assert.Equal(["General", "General", "Annotation (3D)"], items.Select(i => i.Category));
        Assert.All(items, i => Assert.Contains("Storm", i.SheetContext));
        Assert.DoesNotContain(items, i => i.Sheet == "Dropdown");
    }
}

public class ProfileTests
{
    private static ProjectProfile Profile() => new(JsonNode.Parse("""
        { "units": { "length": "Meters" }, "naming": { "pipe": "^ST-P-\\d{3}$" }, "layers0": ["0", "Defpoints"] }
        """)!);

    [Fact]
    public void Resolves_strings_lists_and_missing_references()
    {
        var p = Profile();
        Assert.Equal("Meters", p.ResolveString("$profile.units.length"));
        Assert.Equal("literal", p.ResolveString("literal"));
        Assert.Equal(["0", "Defpoints", "X"], p.ResolveList(["$profile.layers0", "X"]));
        Assert.Null(p.Get("$profile.units.area"));
    }

    [Fact]
    public void Template_builds_nested_todo_values()
    {
        var root = ProfileTemplate.Build([new ProfileKey("naming.view", "View regex", "^A_.+$"), new ProfileKey("units.length", "Unit", "m")]);
        Assert.StartsWith("TODO", root["naming"]!["view"]!.ToString());
        Assert.NotNull(root["units"]!["length"]);
    }
}

public class ValidationTests
{
    private static Rule Rule(string id, Automation a, CheckSpec? c, FixSpec? f = null) => new()
    {
        Id = id, Title = id, Automation = a, Check = c, Fix = f,
        Source = new RuleSource { Checklist = "t", Text = "text" },
    };

    [Fact]
    public void Flags_unknown_types_bad_regex_missing_fields_and_duplicates()
    {
        var rs = new RuleSet
        {
            Name = "t",
            Rules =
            [
                Rule("a", Automation.Automated, new CheckSpec { Type = "magic" }),
                Rule("b", Automation.Automated, new CheckSpec { Type = CheckTypes.PropertyPattern, Property = "Name", Pattern = "([" }),
                Rule("c", Automation.Automated, new CheckSpec { Type = CheckTypes.Connectivity }),
                Rule("c", Automation.Manual, null),
            ],
        };
        var errors = RuleSetLoader.Validate(rs).Where(i => i.IsError).ToList();
        Assert.Contains(errors, e => e.RuleId == "a" && e.Message.Contains("Unknown check type"));
        Assert.Contains(errors, e => e.RuleId == "b" && e.Message.Contains("Invalid regex"));
        Assert.Contains(errors, e => e.RuleId == "c" && e.Message.Contains("target.kind"));
        Assert.Contains(errors, e => e.RuleId == "c" && e.Message.Contains("Duplicate"));
    }

    [Fact]
    public void Assisted_rule_without_check_is_valid_only_with_snapshot()
    {
        var ok = Rule("ok", Automation.Assisted, null, new FixSpec { Type = FixTypes.Highlight, Snapshot = true });
        var bad = Rule("bad", Automation.Assisted, null, new FixSpec { Type = FixTypes.Instruction });
        var errors = RuleSetLoader.Validate(new RuleSet { Name = "t", Rules = [ok, bad] }).Where(i => i.IsError).ToList();
        Assert.DoesNotContain(errors, e => e.RuleId == "ok");
        Assert.Contains(errors, e => e.RuleId == "bad");
    }

    [Fact]
    public void Reports_profile_references_the_profile_cannot_resolve()
    {
        var rule = Rule("f", Automation.Automated, new CheckSpec
        {
            Type = CheckTypes.DocumentValue, Property = "FileSizeMb", Expected = "<= $profile.limits.fileSizeMb",
        });
        var rs = new RuleSet { Name = "t", Rules = [rule] };
        Assert.Equal(["$profile.limits.fileSizeMb"], RuleSetLoader.ProfileReferences(rs));
        var empty = new ProjectProfile(new JsonObject());
        Assert.Contains(RuleSetLoader.Validate(rs, empty), i => i.IsError && i.Message.Contains("limits.fileSizeMb"));
    }

    [Fact]
    public void Rule_set_round_trips_through_json_with_camel_case_enums()
    {
        var rs = new RuleSet { Name = "t", Rules = [Rule("x", Automation.Assisted, null, new FixSpec { Type = "highlight", Snapshot = true }) with { Platform = Platform.Civil3D }] };
        var json = JsonSerializer.Serialize(rs, RuleSet.JsonOptions);
        Assert.Contains("\"civil3D\"", json);
        Assert.Contains("\"assisted\"", json);
        var back = RuleSetLoader.Parse(json);
        Assert.Equal(Platform.Civil3D, back.Rules[0].Platform);
        Assert.True(back.Rules[0].Fix!.Snapshot);
    }
}

public class ProposerAndReviewTests
{
    [Fact]
    public async Task Replayed_proposals_become_rules_and_invalid_ones_are_downgraded()
    {
        var dir = Fixtures.TempDir();
        var items = ExcelChecklistReader.Read(Fixtures.QaTable(dir), "QA");
        var proposals = Path.Combine(dir, "p.json");
        File.WriteAllText(proposals, """
        { "C3D QA": { "rules": [
          { "itemIndex": 0, "title": "Units", "platform": "civil3d", "automation": "automated", "severity": "high",
            "check": { "type": "document_value", "target": null, "property": "LengthUnit", "properties": [], "pattern": null, "values": [], "expected": "$profile.units.length", "max": null, "collection": null },
            "fix": { "type": "instruction", "template": null, "property": null, "value": null, "instruction": "Set units.", "snapshot": false },
            "rationale": "r", "profileKeys": [ { "key": "units.length", "description": "Unit", "example": "Meters" } ] },
          { "itemIndex": 1, "title": "Layer 0", "platform": "civil3d", "automation": "automated", "severity": "medium",
            "check": { "type": "property_not_in_list", "target": null, "property": "Layer", "properties": [], "pattern": null, "values": [], "expected": null, "max": null, "collection": null },
            "fix": null, "rationale": "r", "profileKeys": [] }
        ] } }
        """);

        var result = await new ReplayRuleProposer(proposals, "QA").ProposeAsync(items);

        Assert.Equal(3, result.Rules.Count);
        Assert.Equal("QA-C3D-1.1", result.Rules[0].Id);
        Assert.Equal(Automation.Automated, result.Rules[0].Automation);
        Assert.Equal(Severity.High, result.Rules[0].Severity);
        // item 1 had no values -> invalid -> manual
        Assert.Equal(Automation.Manual, result.Rules[1].Automation);
        Assert.Null(result.Rules[1].Check);
        // item 2 had no proposal -> manual
        Assert.Equal(Automation.Manual, result.Rules[2].Automation);
        Assert.All(result.Rules, r => Assert.Equal(RuleStatus.Proposed, r.Status));
        Assert.Single(result.ProfileKeys);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void Review_sheet_decisions_are_applied_back_to_rules()
    {
        var dir = Fixtures.TempDir();
        var rs = new RuleSet
        {
            Name = "t",
            Rules = new[] { "a", "b", "c" }.Select(id => new Rule { Id = id, Title = id, Source = new RuleSource { Checklist = "t", Text = id } }).ToList(),
        };
        var path = Path.Combine(dir, "review.xlsx");
        ReviewWorkbook.Write(rs, path);

        using (var wb = new XLWorkbook(path))
        {
            var ws = wb.Worksheet("Rules");
            ws.Cell(2, 1).Value = "Approve";
            ws.Cell(3, 1).Value = "Reject"; ws.Cell(3, 2).Value = "Wrong parameter";
            wb.Save();
        }

        var (updated, approved, rejected, pending) = ReviewWorkbook.ApplyDecisions(rs, path);
        Assert.Equal((1, 1, 1), (approved, rejected, pending));
        Assert.Equal(RuleStatus.Approved, updated.Rules[0].Status);
        Assert.Equal(RuleStatus.Rejected, updated.Rules[1].Status);
        Assert.Equal("Wrong parameter", updated.Rules[1].ReviewerNote);
        Assert.Equal(RuleStatus.Proposed, updated.Rules[2].Status);
    }

    [Theory]
    [InlineData("samples", "ksia-qa.rules.json", "ksia.project-profile.json", RuleSetPurpose.ModelQa)]
    [InlineData("template-specs", "c3d-utilities.template-spec.json", "c3d-utilities.project-profile.json", RuleSetPurpose.TemplateSpec)]
    public void Sample_rule_sets_are_valid(string folder, string rules, string profile, RuleSetPurpose purpose)
    {
        var dir = Path.Combine(RepoRoot(), "rulesets", folder);
        var rs = RuleSetLoader.Load(Path.Combine(dir, rules));
        Assert.Equal(purpose, rs.Purpose);
        var issues = RuleSetLoader.Validate(rs, ProjectProfile.Load(Path.Combine(dir, profile)));
        Assert.Empty(issues.Where(i => i.IsError));
    }

    [Fact]
    public void Sheet_codes_are_short_and_readable()
    {
        Assert.Equal("REVIT", RuleIds.SheetCode("KSIADC_REVIT QA Checklist", "KSIA"));
        Assert.Equal("CIVIL3D", RuleIds.SheetCode("KSIADC_Civil3D QA Checklist", "KSIA"));
        Assert.Equal("STORM", RuleIds.SheetCode("Storm", "C3DT"));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BimComplianceChecker.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}

public class ScopeTests
{
    private static Rule R(string id, params string[] uses) => new()
    {
        Id = id, Title = id, BimUses = uses.Length > 0 ? uses.ToList() : null,
        Source = new RuleSource { Checklist = "t", Text = id },
    };

    private static ProjectProfile P(string json) => new(JsonNode.Parse(json)!);

    [Fact]
    public void Without_a_scope_every_rule_applies()
    {
        Assert.True(Applicability.For(R("a.1", BimUses.Scheduling4D), null).Applies);
        Assert.True(Applicability.For(R("a.1", BimUses.Scheduling4D), P("{}")).Applies);
    }

    [Fact]
    public void Rules_for_bim_uses_outside_the_scope_are_not_applicable_and_untagged_rules_always_apply()
    {
        var p = P("""{ "scope": { "bimUses": ["3dCoordination"] } }""");
        var fourD = Applicability.For(R("X-5.22", BimUses.Scheduling4D), p);
        Assert.False(fourD.Applies);
        Assert.Contains("4d", fourD.Reason);
        Assert.True(Applicability.For(R("X-6.1", BimUses.Coordination3D), p).Applies);
        Assert.True(Applicability.For(R("X-1.1"), p).Applies);
    }

    [Fact]
    public void A_per_rule_tick_overrides_bim_uses_even_with_dots_in_the_id()
    {
        var p = P("""
            { "scope": { "bimUses": ["3dCoordination"],
                         "rules": { "X-5.22": { "applies": true, "reason": "Client wants phasing anyway" },
                                    "X-1.1": { "applies": false, "reason": "No shared coordinates yet" } } } }
            """);
        var on = Applicability.For(R("X-5.22", BimUses.Scheduling4D), p);
        Assert.True(on.Applies);
        Assert.Equal("Client wants phasing anyway", on.Reason);
        Assert.False(Applicability.For(R("X-1.1"), p).Applies);
    }

    [Fact]
    public void Scope_sheet_ticks_are_saved_into_the_profile()
    {
        var dir = Fixtures.TempDir();
        var rs = new RuleSet { Name = "t", Rules = [R("X-1.1"), R("X-5.17", BimUses.Cost5D), R("X-5.22", BimUses.Scheduling4D)] };
        var scopePath = Path.Combine(dir, "scope.xlsx");
        var profilePath = Path.Combine(dir, "profile.json");
        File.WriteAllText(profilePath, """{ "units": { "length": "Meters" } }""");
        ScopeWorkbook.Write(rs, ProjectProfile.Load(profilePath), scopePath);

        using (var wb = new XLWorkbook(scopePath))
        {
            foreach (var row in wb.Worksheet("BIM uses").RowsUsed().Skip(1))
                if (row.Cell(2).GetString() is "4d" or "5d") row.Cell(1).Value = "No";
            var rules = wb.Worksheet("Rules in scope");
            var r522 = rules.RowsUsed().First(r => r.Cell(3).GetString() == "X-5.22");
            r522.Cell(1).Value = "Yes"; r522.Cell(2).Value = "Phasing required by client";
            wb.Save();
        }

        var (applies, notApplicable, overrides) = ScopeWorkbook.ApplyToProfile(rs, scopePath, profilePath);
        Assert.Equal((2, 1, 1), (applies, notApplicable, overrides));
        var profile = ProjectProfile.Load(profilePath);
        Assert.Equal("Meters", profile.ResolveString("$profile.units.length")); // other values kept
        Assert.False(Applicability.For(rs.Rules[1], profile).Applies);           // 5D off
        Assert.Equal("Phasing required by client", Applicability.For(rs.Rules[2], profile).Reason);
    }
}
