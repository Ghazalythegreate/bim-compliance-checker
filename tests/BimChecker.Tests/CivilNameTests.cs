using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Object names (HSR R2) in 9.8: every suggested name is complete, legal and used once.</summary>
public class CivilNameTests
{
    private static readonly string Folder = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");

    private static ModelSnapshot Model(string file, params (string Kind, string Name, string? Alignment)[] objects)
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = file };
        int i = 0;
        foreach (var (kind, name, al) in objects)
        {
            var e = new SnapshotElement { Id = (++i).ToString("X"), Kind = kind, Category = kind, Name = name, AlsoKinds = ["Civil3DObject"] };
            if (al is not null) e.Props["AlignmentName"] = al;
            m.Elements.Add(e);
        }
        return m;
    }

    private static RuleResult Check(ModelSnapshot m)
    {
        var rules = RuleSetLoader.Load(Path.Combine(Folder, "hsr-model.rules.json"));
        var runner = new CheckRunner(rules, ProjectProfile.Load(Path.Combine(Folder, "hsr.project-profile.json")));
        return runner.RunRule(rules.Rules.First(r => r.Id == "HSR-CHECKLIST-1.7.5-NAME"), m);
    }

    private static Dictionary<string, string?> Names(ModelSnapshot m) => Check(m).Findings.ToDictionary(f => f.ElementName!, f => f.Suggested);

    [Fact]
    public void Drainage_model_gets_full_names()
    {
        var m = Model("P2426-1A1-EBH-DD-55001",
            ("PipeNetwork", "JCB_DRA_N_PR_SW_1A1_001", null), ("Alignment", "JCB_DRA_AL_PR_1A1_004", null),
            ("Profile", "JCB_DRA_AL_PR_1A1_004IL", "JCB_DRA_AL_PR_1A1_004"), ("Profile", "JCB_DRA_AL_PR_1A1_004OGL", "JCB_DRA_AL_PR_1A1_004"),
            ("Profile", "JCB_DRA_AL_PR_1A1_004PGL", "JCB_DRA_AL_PR_1A1_004"), ("Profile", "HGL1", "JCB_DRA_AL_PR_1A1_004"),
            ("ProfileView", "CS-23 TO MH-02", "JCB_DRA_AL_PR_1A1_004"), ("Surface", "JCB_TRN_SU_PR_C_1A1_004_DUMMY", null), ("Surface", "Surface1", null),
            ("FeatureLine", "Feature 1", null), ("Site", "Site 1", null));
        var r = Check(m);
        var n = r.Findings.ToDictionary(f => f.ElementName!, f => f.Suggested);
        Assert.Equal("JCB_DRA_M_PR_SW_1A1_004", n["JCB_DRA_AL_PR_1A1_004"]);
        Assert.Equal("JCB_DRA_V_PR_SW_1A1_004", n["JCB_DRA_AL_PR_1A1_004IL"]);
        Assert.Equal("JCB_DRA_V_EX_EGL_1A1_004", n["JCB_DRA_AL_PR_1A1_004OGL"]);
        Assert.Equal("JCB_DRA_V_PR_FGL_1A1_004", n["JCB_DRA_AL_PR_1A1_004PGL"]);
        Assert.Equal("JCB_DRA_V_PR_SW_1A1_005", n["HGL1"]);
        Assert.Equal("JCB_DRA_PV_PR_SW_1A1_004", n["CS-23 TO MH-02"]);
        Assert.Equal("JCB_TRN_SU_PR_C_1A1_004", n["JCB_TRN_SU_PR_C_1A1_004_DUMMY"]);
        Assert.Equal("JCB_TRN_SU_PR_C_1A1_005", n["Surface1"]);
        Assert.Equal(8, n.Count); // feature lines and sites have no name in R2
        Assert.Contains("our proposal", r.Findings.First(f => f.ElementName == "JCB_DRA_AL_PR_1A1_004").Confirm);
        Assert.Null(r.Findings.First(f => f.ElementName!.EndsWith("DUMMY")).Confirm);
        // The full names pass when the team uses them.
        Assert.Equal(ResultStatus.Pass, Check(Model("P2426-1A1-EBH-DD-55001", n.Select(x => (m.Elements.First(e => e.Name == x.Key).Kind, x.Value!, (string?)null)).ToArray())).Status);
    }

    [Fact]
    public void Road_model_gets_full_names_and_keeps_its_road_codes()
    {
        var n = Names(Model("P2426-1B1-EHW-DD-08001",
            ("PipeNetwork", "JCB_UTI_N_PR_PW_1B1_001", null), ("Alignment", "JCB_TRN_AL_PR_R_1B1_014", null), ("Alignment", "JCB_TRN_V_PR_R_1B1_015", null),
            ("Alignment", "RAMP 2", null), ("Profile", "Layout (1)", "RAMP 2"), ("Corridor", "Corridor - (2)", null), ("Assembly", "SHOULDER ASSEMBLY", null),
            ("Surface", "Existing ground", null), ("Surface", "JCB_TRN_SU_PR_FGL_1A1_001", null), ("Alignment", "ABC_TRN_M_PR_R_1B1_002", null)));
        Assert.Equal("JCB_TRN_M_PR_R_1B1_014", n["JCB_TRN_AL_PR_R_1B1_014"]);
        Assert.Equal("JCB_TRN_M_PR_R_1B1_015", n["JCB_TRN_V_PR_R_1B1_015"]);
        Assert.Equal("JCB_TRN_M_PR_RMP_1B1_002", n["RAMP 2"]);
        Assert.Equal("JCB_TRN_V_PR_RMP_1B1_002", n["Layout (1)"]);
        Assert.Equal("JCB_TRN_C_PR_R_1B1_002", n["Corridor - (2)"]);
        Assert.Equal("JCB_TRN_AS_PR_S_1B1_001", n["SHOULDER ASSEMBLY"]);
        Assert.Equal("JCB_TRN_SU_EX_EGL_1B1_001", n["Existing ground"]);
        Assert.Equal("JCB_TRN_SU_PR_FGL_1B1_001", n["JCB_TRN_SU_PR_FGL_1A1_001"]); // the file is for 1B1
        Assert.Equal("JCB_TRN_M_PR_R_1B1_002", n["ABC_TRN_M_PR_R_1B1_002"]);
    }

    [Theory]
    [InlineData("JCB_UTI_N_PR_EL-33KV_1A1_002", "JCB_UTI_N_PR_EL-DIST_1A1_002")]
    [InlineData("JCB_UTI_N_PR_EL-132KV_1A1_002", "JCB_UTI_N_PR_EL-TRAN_1A1_002")]
    [InlineData("JCB_UTI_N_PR_TL_ETI_1A1-001", "JCB_UTI_N_PR_TL-ETI_1A1_001")]
    [InlineData("JCB_UTI_EN_PR_IR-RW_TRAN_1A1_001", "JCB_UTI_EN_PR_IR-TRAN_1A1_001")]
    [InlineData("JCB_UTI_PN_PR_IR-DMT_1A1_001", "JCB_UTI_N_PR_IR_1A1_001")]
    [InlineData("Network - (1)", "JCB_UTI_N_PR_PW_1A1_001")]
    public void Network_names(string now, string full) => Assert.Equal(full, Names(Model("P2426-1A1-EUT-DD-44001", ("PipeNetwork", now, null)))[now]);

    [Theory]
    [InlineData("Alignment", "JCB_TRN_M_PR_Rbt_1A1_001")] // as written in R2
    [InlineData("Alignment", "JCB_TRN_M_PR_Xl_1A1_001")]
    [InlineData("Surface", "JCB_TRN_SU_PR_STR-TOP_1A1_001")]
    [InlineData("PipeNetwork", "JCB_DRA_N_PR_SW_1A1_001")] // approved models use it
    public void Right_names_pass(string kind, string name) => Assert.Equal(ResultStatus.Pass, Check(Model("P2426-1A1-EHW-DD-08001", (kind, name, null))).Status);

    [Fact]
    public void Combination_R2_does_not_have_is_for_the_team()
    {
        var r = Check(Model("P2426-1A1-EHW-DD-08001", ("PipeNetwork", "JCB_TRN_N_PR_SW_1A1_001", null)));
        Assert.Equal(ResultStatus.Review, r.Status);
        Assert.True(r.Findings[0].ForReview);
    }

    [Fact]
    public void Profiles_with_their_alignment_name_added_are_for_the_team_and_never_get_one_name_twice()
    {
        const string al = "JCB_TRN_M_PR_R_1B1_203";
        var r = Check(Model("P2426-1B1-EHW-DD-08001", ("Alignment", al, null), ("Profile", "JCB_TRN_V_PR-" + al, al), ("Profile", "JCB_TRN_V_PR-" + al + " (2)", al), ("ProfileView", "JCB_TRN_PV_PR-" + al, al)));
        Assert.Equal(ResultStatus.Review, r.Status);
        Assert.Equal(["JCB_TRN_V_PR_R_1B1_203", "JCB_TRN_V_PR_R_1B1_204", "JCB_TRN_PV_PR_R_1B1_203"], r.Findings.Select(f => f.Suggested));
    }

    [Fact]
    public void Same_name_on_two_networks()
    {
        var r = Check(Model("P2426-1A1-EUT-DD-41001", ("PipeNetwork", "JCB_UTI_EN_PR_PW-TRAN_1A1_001", null), ("PressureNetwork", "JCB_UTI_EN_PR_PW-TRAN_1A1_001", null)));
        Assert.Equal("JCB_UTI_N_PR_PW-TRAN_1A1_001", Assert.Single(r.Findings).Suggested);
    }

    [Fact]
    public void No_suggestion_ever_has_a_blank()
    {
        string[] odd = ["", "?", "Alignment - (1)", "JCB", "JCB_TRN", "x_y_z", "JCB_TRN_ZZ_PR_ZZ_1A1_1", "1A1", "Pipe Run - (169) - Profile", "JCB_UTI_N_PR_EL-33kv_1A1", "محاذاة"];
        string[] kinds = ["Surface", "Alignment", "Profile", "ProfileView", "Assembly", "Corridor", "PipeNetwork", "PressureNetwork"];
        foreach (var file in new[] { "P2426-1A1-EUT-DD-1", "Drawing1", "" })
        {
            var r = Check(Model(file, kinds.SelectMany(k => odd.Select(o => (k, o, (string?)null))).ToArray()));
            Assert.Equal(kinds.Length * odd.Length, r.Findings.Count);
            Assert.All(r.Findings, f => Assert.Matches(@"^JCB_(TRN|UTI|DRA)_[A-Z-]+_(EX|PR)_[A-Za-z-]+_1[AB]\d_\d{3}$", f.Suggested));
            Assert.Equal(r.Findings.Count, r.Findings.Select(f => f.Suggested).Distinct().Count());
        }
    }
}
