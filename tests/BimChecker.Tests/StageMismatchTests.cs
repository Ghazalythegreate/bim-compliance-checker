using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;
using Xunit;

namespace BimChecker.Tests;

/// <summary>Version 10.5: the splash screen and the MIDP give different design stages (found on 44051: splash DCP3, MIDP DCP1).</summary>
public class StageMismatchTests
{
    private static string Rules(string f) => Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr", f);
    private static readonly ProjectProfile Profile = ProjectProfile.Load(Rules("hsr.project-profile.json"));
    private const string Name = "P2426-1B1-EUT-DD-44051", IfcRule = "HSR-CHECKLIST-1.6.2-IFC-C3D";

    private static CheckOptions Midp(params string[] stages) => new()
    {
        Register = DocumentRegister.FromCsv("Number,Current Design Stage\n" + string.Join("", stages.Select(s => $"{Name},{s}\n")), "midp.csv"),
    };

    private static ModelSnapshot Model(string? splashStage = null, string? splashNumber = null)
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = Name };
        m.Document["CustomPropertiesRead"] = "true";
        m.Elements.Add(new SnapshotElement
        {
            Id = "1", Kind = "PressurePipe", AlsoKinds = ["PressurePart"], Name = "Pipe 1", Props =
            {
                ["Name"] = "Pipe 1", ["NetworkName"] = "JCB_UTI_N_PR_PW_1B1_001", ["Ifc_Entity"] = "PH", ["Ifc_Enumeration"] = "PH", ["Clash_Test_Code"] = "PH",
                ["Uniclass_2015_Ss_Code"] = "Ss_55_70_95", ["Uniclass_2015_Ss_Title"] = "Water distribution network systems",
            },
        });
        if (splashStage is not null || splashNumber is not null)
        {
            var splash = new SnapshotElement { Id = "2", Kind = "TitleBlock", Name = "SPLASH SCREEN" };
            if (splashStage is not null) splash.Props["PROJECT STAGE"] = splashStage;
            if (splashNumber is not null) splash.Props["MODEL NUMBER"] = splashNumber;
            m.Elements.Add(splash);
        }
        return m;
    }

    private static CheckReport Run(ModelSnapshot m, CheckOptions o) => new CheckRunner(RuleSetLoader.Load(Rules("hsr-nongraphical.rules.json")), Profile, o).Run(m);

    [Fact]
    public void Splash_higher_than_the_MIDP_warns_and_runs_the_higher_stage()
    {
        var report = Run(Model("DETAIL DESIGN CONTROL POINT 3"), Midp("DCP1"));
        Assert.StartsWith("Splash screen says DCP3, MIDP says DCP1. The model was checked as DCP3, the higher stage", report.StageWarning);
        Assert.Equal("DCP3 (from the splash screen, its project stage; the MIDP says DCP1)", report.Stage);
        // The DCP3 check ran: it is not left out as "not required at DCP1".
        var ifc = report.Results.Single(r => r.Rule.Id == IfcRule);
        Assert.Equal(ResultStatus.Fail, ifc.Status);
        Assert.DoesNotContain(report.Results, r => r.Message.Contains("Not required at DCP1"));
    }

    [Fact]
    public void MIDP_higher_than_the_splash_warns_and_keeps_the_MIDP_stage()
    {
        var report = Run(Model("DETAIL DESIGN CONTROL POINT 1"), Midp("DCP3"));
        Assert.StartsWith("Splash screen says DCP1, MIDP says DCP3. The model was checked as DCP3", report.StageWarning);
        Assert.Equal(ResultStatus.Fail, report.Results.Single(r => r.Rule.Id == IfcRule).Status);
    }

    [Fact]
    public void Same_stage_or_a_silent_splash_gives_no_warning()
    {
        var same = Run(Model("DETAIL DESIGN CONTROL POINT 1"), Midp("DCP1"));
        Assert.Null(same.StageWarning);
        Assert.Equal("DCP1 (from MIDP, Current Design Stage)", same.Stage);
        Assert.Equal(ResultStatus.NotApplicable, same.Results.Single(r => r.Rule.Id == IfcRule).Status);

        var silent = Run(Model(), Midp("DCP2"));
        Assert.Null(silent.StageWarning);
        Assert.Equal("DCP2 (from MIDP, Current Design Stage)", silent.Stage);
    }

    [Fact]
    public void The_ending_of_the_model_number_on_the_splash_is_read_when_the_stage_field_says_nothing()
    {
        var info = ModelStage.Info(Model(splashNumber: Name + "-3"), Profile, Midp("DCP1"));
        Assert.Equal("DCP3", info.Code);
        Assert.Equal("DCP3", info.Splash);
        Assert.Contains("the ending of its model number " + Name + "-3", info.From);
        Assert.StartsWith("Splash screen says DCP3, MIDP says DCP1.", info.Warning);

        // A number that is not this model's, or without an ending, says nothing.
        Assert.Null(ModelStage.Info(Model(splashNumber: Name), Profile, Midp("DCP1")).Splash);
        Assert.Null(ModelStage.Info(Model(splashNumber: "P2426-1B1-EUT-DD-99999-3"), Profile, Midp("DCP1")).Splash);
    }

    [Fact]
    public void A_model_listed_several_times_in_the_MIDP_takes_the_highest_stage_and_says_so()
    {
        var o = Midp("DCP1", "DCP3", "DCP2");
        var report = Run(Model(), o);
        Assert.Equal("DCP3 (from MIDP, Current Design Stage)", report.Stage);
        Assert.Equal("The MIDP lists this model 3 times, with the stages DCP1, DCP2, DCP3. The row with the highest stage, DCP3, was used.", report.StageNote);
        Assert.Null(report.StageWarning);
        Assert.Equal(ResultStatus.Fail, report.Results.Single(r => r.Rule.Id == IfcRule).Status);
        // Every other check reads the same row.
        Assert.Equal("DCP3", o.Register!.Find(Name)!["Current Design Stage"]);
        Assert.Equal(3, o.Register.FindAll(Name + "_local").Count);
    }

    [Fact]
    public void The_warning_comes_first_in_the_summary_text_and_the_Excel()
    {
        var report = Run(Model("DETAIL DESIGN CONTROL POINT 3"), Midp("DCP1"));
        var s = AccSummary.From(new Dictionary<string, CheckReport?> { ["nongraphical"] = report }, Name + ".dwg");
        Assert.StartsWith("Splash screen says DCP3, MIDP says DCP1.", s.StageWarning);
        var lines = s.ToText().Split(["\r\n"], StringSplitOptions.None);
        Assert.StartsWith("Design stage: Splash screen says DCP3, MIDP says DCP1.", lines[1]);
        Assert.StartsWith("WARNING, design stage: Splash screen says DCP3, MIDP says DCP1.", s.Sheets()[0].Notes[0]);
    }

    /// <summary>Found on 44051 (10.5): its code is "." (No Datum, No Projection), and the result said "(not read)".</summary>
    [Theory]
    [InlineData(".")]
    [InlineData("")]
    public void No_coordinate_system_set_is_a_finding_in_plain_words(string code)
    {
        var m = Model();
        m.Document["CoordinateSystem"] = code;
        m.Document["ModelKind"] = "3D";
        var rules = RuleSetLoader.Load(Rules("hsr-model.rules.json"));
        var rule = rules.Rules.First(x => x.Check?.Property == "CoordinateSystem" && x.Check.Expected != "");
        var r = new CheckRunner(rules, Profile).RunRule(rule, m);
        Assert.Equal(ResultStatus.Fail, r.Status);
        var f = Assert.Single(r.Findings);
        Assert.StartsWith("No coordinate system is set in this model", f.Problem);
        Assert.DoesNotContain("not read", f.Problem + f.Suggested + r.Message);
        Assert.StartsWith("Set the zone to ", f.Suggested);
    }

    [Fact]
    public void A_coordinate_system_code_that_cannot_be_read_is_not_checked_not_a_finding()
    {
        var m = Model();
        m.Document["CoordinateSystem"] = "MY-LOCAL-GRID";
        m.Document["ModelKind"] = "3D";
        var rules = RuleSetLoader.Load(Rules("hsr-model.rules.json"));
        var r = new CheckRunner(rules, Profile).RunRule(rules.Rules.First(x => x.Check?.Property == "CoordinateSystem" && x.Check.Expected != ""), m);
        Assert.Equal(ResultStatus.NotChecked, r.Status);
        Assert.Contains("'MY-LOCAL-GRID'", r.Message);
        Assert.Empty(r.Findings);
    }
}
