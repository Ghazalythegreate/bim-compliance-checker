using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Test version 9.5: the points Ghazaly marked on the 9.3 run of 08051 and the double check of 9.4 (2026-12-22).</summary>
public class Version95Tests
{
    private static CheckReport Run(ModelSnapshot model, string tool, bool geometry = false, DocumentRegister? register = null)
    {
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var rules = RuleSetLoader.Load(RuleSetLoader.FindTool(dir, tool)!);
        if (geometry) rules = BuiltInRules.WithGeometry(rules);
        register ??= DocumentRegister.Load(SplashScreenTests.Midp(Fixtures.TempDir()), "Documents", "Number");
        return new CheckRunner(rules, ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json")), new CheckOptions { Register = register, IncludeProposed = true }).Run(model);
    }

    private static RuleResult One(CheckReport r, string id) => r.Results.Single(x => x.Rule.Id == id);

    [Theory]
    [InlineData("2024", ResultStatus.Pass)]
    [InlineData("2026", ResultStatus.Fail)]
    public void Without_a_version_on_the_splash_screen_the_running_Civil_3D_is_checked(string version, ResultStatus expected)
    {
        var m = SplashScreenTests.Model(p => p.Remove("C3D_VERSION"));
        m.Document["SoftwareVersion"] = version;
        var r = One(Run(m, "splash"), "HSR-SPLASH-13");
        Assert.Equal(expected, r.Status);
        Assert.Contains("Civil 3D " + version, r.Message);
    }

    [Fact]
    public void The_panel_shows_this_models_values_and_no_template_text()
    {
        var m = SplashScreenTests.Model(p => { p["DISCIPLINE"] = "Access Control"; p["APPROVED_BY"] = ""; p["MODEL_TITLE"] = "ROAD MODEL"; });
        var report = Run(m, "splash");
        var r = One(report, "HSR-SPLASH-08");
        var text = string.Join("\n", FindingText.Panel(r, r.Findings.Single()));
        Assert.Contains("On the splash screen: Access Control (DISCIPLINE)", text);
        Assert.Contains("Should be: Highways / Road (MIDP, Discipline Name for " + m.FileName + ")", text);
        Assert.Contains("What to do: Change DISCIPLINE on the splash screen to Highways / Road.", text);

        foreach (var x in report.Results)
            foreach (var f in x.Findings.Cast<Finding?>().Append(null))
            {
                var panel = string.Join("\n", FindingText.Panel(x, f));
                Assert.DoesNotContain("<", panel);
                Assert.DoesNotContain("{", panel);
                Assert.DoesNotContain("snapshot", panel, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("'Suggested fix' column", panel);
            }
    }

    [Fact]
    public void Default_names_get_a_full_name()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "P2426-1B1-ECH-DD-08051" };
        m.Elements.Add(new SnapshotElement { Id = "1", Kind = "Alignment", Name = "Alignment - (1)", AlsoKinds = ["Civil3DObject"], Props = { ["Name"] = "Alignment - (1)" } });
        var f = One(Run(m, "model"), "HSR-CHECKLIST-1.7.5-NAME").Findings.Single();
        Assert.Equal("JCB_TRN_M_PR_R_1B1_001", f.Suggested);
        Assert.Contains("default or free name", f.Problem);
    }

    [Fact]
    public void Open_ends_are_listed_for_wet_networks_only()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        void Pipe(string id, string network, string layer) => m.Elements.Add(new SnapshotElement { Id = id, Kind = "Pipe", Name = "Pipe - (" + id + ")",
            Props = { ["Name"] = "Pipe - (" + id + ")", ["NetworkName"] = network, ["Layer"] = layer, ["OpenEnds"] = "1" } });
        Pipe("1", "JCB_UTI_N_PR_SL_1B1_001", "0");
        Pipe("2", "JCB_UTI_N_PR_EL-DIST_1B1_001", "0");
        Pipe("3", "JCB_UTI_N_PR_TL_1B1_001", "0");
        Pipe("4", "Network - (1)", "C-LITE-DUCT-4W");
        Pipe("5", "JCB_DRA_N_PR_SW_1B1_001", "0");
        Pipe("6", "Network - (2)", "0"); // no clue: still checked
        foreach (var id in new[] { "1", "5" })
            m.Collection("pipesTouchingUnattachedStructures").Add(new SnapshotItem { Id = id, Name = "touching" });
        var report = Run(m, "graphical", geometry: true);
        var open = One(report, "GEO-C3D-1");
        Assert.Equal(new[] { "5", "6" }, open.Findings.Select(f => f.ElementId));
        Assert.Contains("4 parts of power, lighting and telecom", open.Message);
        Assert.Equal("5", One(report, "GEO-C3D-2").Findings.Single().ElementId);
    }

    /// <summary>10.6: 55001 listed CO-68 twice for one fact ("one end not connected" and "lies at MH-17 but is not attached"). Said once.</summary>
    [Fact]
    public void An_open_end_that_lies_at_a_structure_is_said_once()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        void Pipe(string id, string name, string ends) => m.Elements.Add(new SnapshotElement { Id = id, Kind = "Pipe", Name = name,
            Props = { ["Name"] = name, ["NetworkName"] = "JCB_DRA_N_PR_SW_1A1_001", ["Layer"] = "C-STRM-PIPE", ["OpenEnds"] = ends, ["OpenEndDetail"] = "No structure at the end." } });
        Pipe("A", "CO-68", "1");            // its open end lies at MH-17
        Pipe("B", "Pipe - (3498)", "1");    // its open end lies at nothing
        Pipe("C", "CO-70", "2");            // one end at MH-18, the other at nothing
        Pipe("D", "CO-22", "1");            // lies at a structure but is attached to another: the open end is another fact
        var touching = m.Collection("pipesTouchingUnattachedStructures");
        touching.Add(new SnapshotItem { Id = "A", ElementName = "CO-68", Name = "The end of CO-68 lies at structure MH-17 but is not attached to it." });
        touching.Add(new SnapshotItem { Id = "C", ElementName = "CO-70", Name = "The start of CO-70 lies at structure MH-18 but is not attached to it." });
        touching.Add(new SnapshotItem { Id = "D", ElementName = "CO-22", Name = "The end of CO-22 lies at structure T-1 but is attached to O-102." });
        var report = Run(m, "graphical", geometry: true);
        var open = One(report, "GEO-C3D-1").Findings;
        Assert.Equal(["B", "C", "D"], open.Select(f => f.ElementId));
        Assert.Equal("One end is not connected. No structure at the end.", open[0].Problem);
        Assert.Equal("One end is not connected.", open[1].Problem);
        Assert.Equal(["A", "C", "D"], One(report, "GEO-C3D-2").Findings.Select(f => f.ElementId));
    }

    [Fact]
    public void Long_titles_are_split_and_the_split_still_matches_the_register()
    {
        const string title = "INSTALLATION OF TL-5 CONCRETE BARRIER, EMERGENCY ACCESS GATES AND RELOCATION OF GANTRIES E-12 SHEET 2";
        var lines = CheckRunner.SplitTitle(title, 40, 3)!;
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.True(l.Length <= 40));
        Assert.True(CheckRunner.SameLines(string.Join("\n", lines), title));
        Assert.Equal(new[] { "SECTION 1A2", "HSR UNDERBRIDGES" }, CheckRunner.SplitTitle("SECTION 1A2_HSR UNDERBRIDGES", 40, 3));
        Assert.Null(CheckRunner.SplitTitle(title + " " + title, 40, 3));
    }

    [Fact]
    public void The_drawing_comment_gives_the_split_title_and_the_scale()
    {
        var d = new DrawingResult { Number = "D", DwgPath = "x" };
        d.Findings.Add(new DrawingFinding { Topic = DrawingTopic.TitleLength, Label = "title", Source = "DWG", Expected = "40", Items = ["long"], Split = ["LINE ONE", "LINE TWO"] });
        d.Findings.Add(new DrawingFinding { Topic = DrawingTopic.Scale, Label = "scale", Source = "DWG", Found = "1-250", Expected = "1:250" });
        var text = DrawingComment.Write(d, "MIDP");
        Assert.Contains("\"LINE ONE\" / \"LINE TWO\"", text);
        Assert.Contains("1:250", text);
    }
}
