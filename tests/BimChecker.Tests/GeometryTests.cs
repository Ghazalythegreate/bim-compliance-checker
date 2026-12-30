using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using Xunit;

namespace BimChecker.Tests;

public class GeometryTests
{
    private static readonly IDictionary<string, double> Defaults = GeometryTolerances.From(null);

    // Metric drawing in metres: 0.001 units per mm.
    private static NetworkStructure MH(string id, double x, double sump = 95, double rim = 101) =>
        new() { Id = id, Name = id, Location = [x, 0, rim], Radius = 0.6, Sump = sump, Rim = rim };

    private static NetworkPipe Pipe(string id, string? from, string? to, double x0, double z0, double x1, double z1) =>
        new() { Id = id, Name = id, Start = [x0, 0, z0 + 0.15], End = [x1, 0, z1 + 0.15], InnerDiameter = 0.3, StartStructure = from, EndStructure = to, FlowsStartToEnd = true };

    private static ModelSnapshot Run(IList<NetworkPipe> pipes, IList<NetworkStructure> structures, IDictionary<string, double>? t = null)
    {
        var m = new ModelSnapshot { Platform = "civil3D" };
        PipeNetworkChecks.Run(pipes, structures, t ?? Defaults, 0.001, m);
        return m;
    }

    [Fact]
    public void A_clean_run_has_no_findings()
    {
        var s = new[] { MH("MH1", 0), MH("MH2", 50), MH("MH3", 100) };
        var p = new[] { Pipe("P1", "MH1", "MH2", 0, 99.0, 50, 98.5), Pipe("P2", "MH2", "MH3", 50, 98.5, 100, 98.0) };
        var m = Run(p, s);
        Assert.Empty(m.Collections["pipesTouchingUnattachedStructures"]);
        Assert.Empty(m.Collections["invertJumps"]);
        Assert.Empty(m.Collections["slopeJumps"]);
    }

    [Fact]
    public void A_pipe_end_at_a_structure_but_not_attached_is_reported_with_the_structure_to_connect_to()
    {
        var s = new[] { MH("MH1", 0), MH("MH2", 50) };
        var p = new[] { Pipe("P1", "MH1", null, 0, 99.0, 50.2, 98.5) };
        var item = Assert.Single(Run(p, s).Collections["pipesTouchingUnattachedStructures"]);
        Assert.Equal("P1", item.Id);
        Assert.Contains("Connect the end of P1 to MH2", item.Suggested);
    }

    [Fact]
    public void An_outgoing_pipe_higher_than_the_incoming_one_is_an_invert_jump()
    {
        var s = new[] { MH("MH1", 0), MH("MH2", 50), MH("MH3", 100) };
        var p = new[] { Pipe("P1", "MH1", "MH2", 0, 99.0, 50, 98.5), Pipe("P2", "MH2", "MH3", 50, 98.6, 100, 98.1) };
        var item = Assert.Single(Run(p, s).Collections["invertJumps"]);
        Assert.Equal("P2", item.Id);
        Assert.Contains("98.500 or lower", item.Suggested);
    }

    [Fact]
    public void Backfall_flat_pipe_and_slope_jump_are_listed()
    {
        var s = new[] { MH("MH1", 0), MH("MH2", 50), MH("MH3", 100), MH("MH4", 150) };
        var p = new[]
        {
            Pipe("P1", "MH1", "MH2", 0, 99.0, 50, 98.9),   // 0.2 %: flat
            Pipe("P2", "MH2", "MH3", 50, 98.9, 100, 96.9), // 4 %: jump from 0.2 %
            Pipe("P3", "MH3", "MH4", 100, 96.9, 150, 97.0), // rises: backfall
        };
        var items = Run(p, s).Collections["slopeJumps"];
        Assert.Contains(items, i => i.Id == "P1" && i.Name.StartsWith("Flat pipe"));
        Assert.Contains(items, i => i.Id == "P2" && i.Name.StartsWith("Slope changes"));
        Assert.Contains(items, i => i.Id == "P3" && i.Name.StartsWith("Backfall"));
    }

    [Fact]
    public void Tolerances_come_from_the_profile_when_set()
    {
        var profile = new ProjectProfile(JsonNode.Parse("""{ "geometry": { "invertDropMm": 200, "slopeJumpPercent": "TODO: from the BEP" } }""")!);
        var t = GeometryTolerances.From(profile);
        Assert.Equal(200, t["invertDropMm"]);
        Assert.Equal(2, t["slopeJumpPercent"]);
        var s = new[] { MH("MH1", 0), MH("MH2", 50), MH("MH3", 100) };
        var p = new[] { Pipe("P1", "MH1", "MH2", 0, 99.0, 50, 98.5), Pipe("P2", "MH2", "MH3", 50, 98.6, 100, 98.1) };
        Assert.Empty(Run(p, s, t).Collections["invertJumps"]);
    }

    [Fact]
    public void Built_in_geometry_rules_load_and_turn_collection_items_into_findings_with_fixes()
    {
        var geo = BuiltInRules.Geometry();
        Assert.Contains(geo.Rules, r => r.Id == "GEO-C3D-2" && r.Fix!.Snapshot);
        var client = new RuleSet { Name = "Client", Rules = [] };
        var merged = BuiltInRules.WithGeometry(client);
        Assert.Equal(geo.Rules.Count, merged.Rules.Count);

        var m = new ModelSnapshot { Platform = "civil3D" };
        PipeNetworkChecks.Run([Pipe("P1", "MH1", null, 0, 99.0, 50.2, 98.5)], [MH("MH1", 0), MH("MH2", 50)], Defaults, 0.001, m);
        var report = new CheckRunner(merged, new ProjectProfile(new JsonObject())).Run(m);
        var touching = report.Results.Single(r => r.Rule.Id == "GEO-C3D-2");
        Assert.Equal(ResultStatus.Fail, touching.Status);
        var f = Assert.Single(touching.Findings);
        Assert.Equal("P1", f.ElementId);
        Assert.Equal("Connect the end of P1 to MH2", f.Suggested);
        Assert.DoesNotContain(report.Results, r => r.Rule.Platform == Platform.Revit);
        Assert.True(report.SkippedOtherPlatform > 0);
    }

    [Fact]
    public void Snapshot_pictures_are_embedded_in_the_html_report()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        var report = new CheckReport { RuleSetName = "t", Model = m };
        var rule = BuiltInRules.Geometry().Rules.First(r => r.Id == "GEO-C3D-2");
        var res = new RuleResult { Rule = rule, Status = ResultStatus.Fail };
        res.Findings.Add(new Finding { ElementId = "1A", Problem = "p", Image = "data:image/png;base64,AAAA" });
        report.Results.Add(res);
        Assert.Contains("<img class=\"snap\"", HtmlReport.Build(report));
    }
}
