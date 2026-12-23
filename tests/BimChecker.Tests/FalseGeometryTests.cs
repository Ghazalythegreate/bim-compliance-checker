using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Reference;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Test version 9.7: the false geometry checks and the true path of bent pipes, on made-up models (metres).</summary>
public class FalseGeometryTests
{
    private int _id;

    private RefPart Pipe(double[] a, double[] b, double size = 0.3, string net = "DEMO_PW_001", string kind = "PressurePipe", string? name = null, string layer = "C-WATR-PIPE") => new()
    {
        Id = $"{++_id}", Name = name ?? $"P{_id}", Kind = kind, Network = net, NetworkKind = kind == "Pipe" ? "gravity" : "pressure", Layer = layer,
        Start = a, End = b, OuterSize = size, Length = PipePath.Distance(a, b), Connected = [$"s{_id}", $"e{_id}"],
    };

    private RefPart Chamber(double[] at, double rim, double sump, double size = 2, string net = "DEMO_PW_001") => new()
    { Id = $"{++_id}", Name = $"C{_id}", Kind = "Structure", Network = net, NetworkKind = "gravity", Layer = "C-WATR-STRC", Location = at, Rim = rim, Sump = sump, OuterSize = size, Length = size, Shape = "Box", Connected = [$"c{_id}"] };

    private RefPart Duct(double[] a, double[] b, double size = 0.11, string layer = "C-LITE-DUCT") => Pipe(a, b, size, "DEMO_SL_001", "Pipe", layer: layer);

    private static RefBlock Pole(double x, double y) => new() { Id = $"pole{x},{y}", Name = "C-LITE-POLE-TYP1", Layer = "C-LITE-POLE-TYP1", Position = [x, y, 0] };

    private static ReferenceModel Model(IEnumerable<RefPart> parts, params RefBlock[] blocks)
    {
        var m = new ReferenceModel { FileName = "DEMO", Parts = parts.ToList(), Blocks = blocks.ToList() };
        foreach (var g in m.Parts.GroupBy(p => (p.Network, p.NetworkKind)))
            m.Networks.Add(new RefNetwork { Id = "n" + g.Key, Name = g.Key.Network, Kind = g.Key.NetworkKind, PartCount = g.Count() });
        return m;
    }

    private static ModelSnapshot Run(ReferenceModel m)
    {
        var s = new ModelSnapshot { Platform = "civil3D", FileName = m.FileName };
        FalseGeometry.Run(m, s, new Dictionary<string, double>(), 0.001);
        Assert.DoesNotContain(s.CollectionNotes.Values, n => n.Contains("error"));
        return s;
    }

    private static List<SnapshotItem> Of(ModelSnapshot s, string check) => s.Collections.TryGetValue(FalseGeometry.Prefix + check, out var l) ? l : [];

    [Theory]
    [InlineData(-3.0, 1)] // under the floor
    [InlineData(1.0, 1)]  // over the top
    [InlineData(-1.0, 0)] // through it
    public void A_pressure_pipe_must_go_through_its_chamber(double level, int expected)
    {
        var s = Run(Model([Chamber([0, 0, 0], 0, -2), Pipe([-10, 0, level], [10, 0, level])]));
        var hits = Of(s, FalseGeometry.MissesChamber);
        Assert.Equal(expected, hits.Count);
        Assert.All(hits, h => { Assert.Equal(FindingLevels.Issue, h.Level); Assert.NotNull(h.Picture); });
    }

    [Fact]
    public void Ducts_going_out_and_back_need_a_pole_and_are_not_judged_without_any_pole()
    {
        RefPart[] ducts = [Duct([0, 0, 0], [5, 5, 0]), Duct([5, 5, 0], [1, 5, 0]), Duct([20, 0, 0], [25, 5, 0]), Duct([25, 5, 0], [21, 5, 0])];
        var hit = Assert.Single(Of(Run(Model(ducts, Pole(25, 5))), FalseGeometry.MissingPole));
        Assert.Equal((ducts[0].Id, FindingLevels.Minor), (hit.Id, hit.Level));
        var none = Run(Model(ducts));
        Assert.False(none.Collections.ContainsKey(FalseGeometry.Prefix + FalseGeometry.MissingPole));
        Assert.Contains("no lighting poles", none.CollectionNotes[FalseGeometry.Prefix + FalseGeometry.MissingPole]);
    }

    [Fact]
    public void A_duct_end_with_nothing_near_is_minor_but_a_pole_or_another_duct_is_enough()
    {
        var alone = Duct([0, 0, 0], [30, 0, 0]);
        var s = Run(Model([alone, Duct([30, 0, 0], [60, 0, 0]), Duct([60.5, 1, 0], [90, 1, 0])], Pole(90, 1)));
        var hit = Assert.Single(Of(s, FalseGeometry.EndsInNothing));
        Assert.Equal(alone.Id, hit.Id);
        Assert.Contains("not in this model", hit.Name);
        Assert.Equal(FindingLevels.Minor, hit.Level);
    }

    [Fact]
    public void Facing_ends_with_a_step_need_a_fitting_and_can_be_ignored()
    {
        var a = Pipe([0, 0, 0], [10, 0, 0], 0.315); var b = Pipe([10, 0, 0.033], [20, 0, 0.033], 0.25);
        var hit = Assert.Single(Of(Run(Model([a, b])), FalseGeometry.NoFitting));
        Assert.Equal(FindingLevels.Ignore, hit.Level);
        Assert.Contains("reducer", hit.Name);
        var fitting = new RefPart { Id = "f", Name = "F", Kind = "PressureFitting", Network = a.Network, NetworkKind = "pressure", Location = [10, 0, 0], Connected = [a.Id, b.Id] };
        Assert.Empty(Of(Run(Model([a, b, fitting])), FalseGeometry.NoFitting));
    }

    [Fact]
    public void Crossing_pipes_clash_but_a_casing_a_branch_and_an_unknown_route_do_not()
    {
        var a = Pipe([0, 0, 0], [20, 0, 0]); var b = Pipe([10, -10, 0.1], [10, 10, 0.1]);
        var hit = Assert.Single(Of(Run(Model([a, b])), FalseGeometry.Clash));
        Assert.Equal([b.Id], hit.OtherIds!);
        Assert.Empty(Of(Run(Model([a, Pipe([0, 0, 0], [20, 0, 0], 0.6)])), FalseGeometry.Clash));
        Assert.Empty(Of(Run(Model([a, Pipe([10, 0, 0], [10, 10, 0])])), FalseGeometry.Clash));
        Assert.Empty(Of(Run(Model([a, Pipe([10, -10, 0.5], [10, 10, 0.5])])), FalseGeometry.Clash));
        b.Length += 0.5;
        var s = Run(Model([a, b]));
        Assert.Empty(Of(s, FalseGeometry.Clash));
        Assert.Contains("1 possible clash not judged", s.CollectionNotes[FalseGeometry.Prefix + FalseGeometry.Clash]);
    }

    [Fact]
    public void Another_system_is_found_by_code_and_layer_and_a_pressurised_storm_line_is_still_storm()
    {
        var storm = Enumerable.Range(0, 8).Select(i => Pipe([i * 10, 0, 0], [i * 10 + 10, 0, 0], net: "DEMO_SW_001", kind: "Pipe", layer: "C-STRM-PIPE")).ToList();
        var pumped = Pipe([0, 9, 0], [9, 9, 0], net: "DEMO_SW_002", layer: "C-STRM-PIPE");
        Assert.Empty(Of(Run(Model(storm.Append(pumped))), FalseGeometry.OtherSystem));
        var water = Pipe([0, 5, 0], [9, 5, 0]);
        Assert.Contains("potable water", Assert.Single(Of(Run(Model(storm.Append(water))), FalseGeometry.OtherSystem)).Name);
        var ducts = Enumerable.Range(0, 3).Select(i => Duct([i, 0, 0], [i, 9, 0], layer: "C-STRM-PIPE")).ToList();
        var hit = Assert.Single(Of(Run(Model(ducts)), FalseGeometry.OtherSystem));
        Assert.StartsWith("3 parts in network DEMO_SL_001 are on layer C-STRM-PIPE", hit.Name);
        Assert.Equal(2, hit.OtherIds!.Count);
    }

    [Fact]
    public void A_cable_leaving_its_duct_bank_is_found_only_when_its_route_is_known()
    {
        var bank = Duct([0, 0, 0], [40, 0, 0], 0.5); bank.Shape = "Rectangular"; bank.OuterHeight = 0.4;
        var cable = Duct([0, 0, 0], [40, 0, 0]);
        Assert.Empty(Of(Run(Model([bank, cable])), FalseGeometry.LeavesDuctBank));
        // Goes 0.8 m under the bank in the middle.
        var (points, length) = PipePath.Build(cable.Start!, cable.End!, 0,
            [new() { From = 0, To = 0.25 }, new() { From = 0.25, To = 0.5, FromLevel = 0, ToLevel = -0.8 }, new() { From = 0.5, To = 0.75, FromLevel = -0.8, ToLevel = 0 }, new() { From = 0.75, To = 1 }]);
        cable.Length = length;
        var unread = Run(Model([bank, cable]));
        Assert.Empty(Of(unread, FalseGeometry.LeavesDuctBank));
        Assert.True(PipePath.Accept(cable, points, length));
        Assert.Contains("runs outside the duct bank", Assert.Single(Of(Run(Model([bank, cable])), FalseGeometry.LeavesDuctBank)).Name);
    }

    [Fact]
    public void Loose_tiny_doubled_and_far_away_parts_are_found()
    {
        var run = Enumerable.Range(0, 10).Select(i => Pipe([i * 10, 0, 5], [i * 10 + 10, 0, 5])).ToList();
        var loose = Pipe([0, 20, 5], [8, 20, 5]); loose.Connected = [];
        var tiny = Pipe([0, 40, 5], [0.1, 40, 5]);
        var twice = Pipe([10, 0, 5], [20, 0, 5]);
        var s = Run(Model(run.Concat([loose, tiny, twice]), new RefBlock { Id = "far", Name = "ER", Position = [18000, 0, 0] }, new RefBlock { Id = "ok", Name = "SIGN", Position = [2500, 0, 5] }));
        Assert.Equal(loose.Id, Assert.Single(Of(s, FalseGeometry.LoosePart)).Id);
        Assert.Equal(tiny.Id, Assert.Single(Of(s, FalseGeometry.TinyPiece)).Id);
        Assert.Equal(twice.Id, Assert.Single(Of(s, FalseGeometry.Doubled)).Id);
        Assert.Equal("far", Assert.Single(Of(s, FalseGeometry.FarAway)).Id);
    }

    [Fact]
    public void A_bent_path_is_kept_only_when_its_length_agrees_with_the_recorded_length()
    {
        double[] a = [0, 0, 0], b = [10, 0, 0];
        double bulge = 1; // half circle
        var (points, length) = PipePath.Build(a, b, bulge, null);
        Assert.Equal(PipePath.PlanLength(a, b, bulge), length, 6);
        Assert.All(points, p => Assert.Equal(5, PipePath.Distance(p, [5, 0, 0]), 3)); // every point on the circle
        var p1 = new RefPart { Start = a, End = b, Length = length };
        Assert.False(PipePath.Known(p1));
        Assert.True(PipePath.Accept(p1, points, length));
        Assert.True(PipePath.Known(p1));
        Assert.False(PipePath.Accept(new RefPart { Start = a, End = b, Length = length + 0.1 }, points, length));

        var sag = PipePath.VerticalCurve(10, 0, 1, 50, sag: true);
        Assert.Equal((0, 1), (sag[0].FromLevel, sag[^1].ToLevel));
        Assert.True(sag[31].ToLevel < 0.5);
        Assert.True(PipePath.VerticalCurve(10, 0, 1, 50, sag: false)[31].ToLevel > 0.5);
        var chord = Math.Sqrt(101);
        Assert.Equal(100 * Math.Asin(chord / 100), PipePath.Build(a, [10, 0, 1], 0, sag).Length, 3);
    }

    [Fact]
    public void Levels_decide_the_result_and_a_justification_comes_back_next_time()
    {
        CheckReport Check()
        {
            _id = 0;
            var s = Run(Model([Duct([0, 0, 0], [30, 0, 0]), Duct([30, 0, 0], [30.1, 0, 0]), Chamber([0, 90, 0], 0, -2), Pipe([-9, 90, -3], [9, 90, -3])]));
            return new CheckRunner(BuiltInRules.Geometry(), new ProjectProfile(new JsonObject()), new CheckOptions()).Run(s, null);
        }
        var r = Check();
        RuleResult One(string id) => r.Results.Single(x => x.Rule.Id == id);
        Assert.Equal(ResultStatus.Fail, One("GEO-FG-01").Status);
        Assert.Equal(ResultStatus.Review, One("GEO-FG-03").Status);
        Assert.Equal("Can be ignored", FindingLevels.NameOf(One("GEO-FG-09").Findings.Single().Level));

        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var before = r.Score;
            var j = Justifications.Load(folder, "DEMO"); j.Apply(r);
            foreach (var f in One("GEO-FG-03").Findings) j.Set("GEO-FG-03", f, "Existing duct bank by others");
            Assert.True(r.Score > before);
            r = Check(); Justifications.Load(folder, "DEMO").Apply(r);
            Assert.All(One("GEO-FG-03").Findings, f => Assert.Equal("Existing duct bank by others", f.Justification));
            Assert.Contains("Existing duct bank by others", HtmlReport.Build(r));
            Assert.Contains("data:image/svg+xml", HtmlReport.Build(r));
            Assert.Contains("Existing duct bank by others", HtmlReport.Csv(r));
            Assert.Contains("Existing duct bank by others", ReportJson.Write(r));
        }
        finally { Directory.Delete(folder, true); }
    }
}
