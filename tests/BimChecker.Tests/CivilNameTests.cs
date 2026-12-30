using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Object names against JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2: the discipline fits the model, every suggested name is complete, legal and used once.</summary>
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

    private static RuleResult Check(ModelSnapshot m, DocumentRegister? register = null)
    {
        var rules = RuleSetLoader.Load(Path.Combine(Folder, "hsr-model.rules.json"));
        var runner = new CheckRunner(rules, ProjectProfile.Load(Path.Combine(Folder, "hsr.project-profile.json")), new CheckOptions { Register = register });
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
        // A network model is submitted without surfaces: both are to be removed, and no name is suggested for them.
        foreach (var surface in new[] { "JCB_TRN_SU_PR_C_1A1_004_DUMMY", "Surface1" })
        {
            var f = r.Findings.First(f => f.ElementName == surface);
            Assert.Null(f.Suggested);
            Assert.Null(f.Confirm);
            Assert.StartsWith("Remove this surface before submission. A network model is submitted without surfaces", f.Problem);
            Assert.DoesNotContain("BIM Manager", f.Problem);
            Assert.Equal("Remove this surface from the model before submission. It is not renamed.", f.Action);
        }
        Assert.Contains("2 of them are surfaces to remove before submission", r.Message);
        Assert.Equal(8, n.Count); // feature lines and sites have no name in the convention
        // The reason is one short line per wrong part; SW for drainage is agreed, so nothing is asked.
        var al = r.Findings.First(f => f.ElementName == "JCB_DRA_AL_PR_1A1_004");
        Assert.Null(al.Confirm);
        Assert.Equal("Rename to: JCB_DRA_M_PR_SW_1A1_004", al.Action);
        Assert.Equal(["JCB_DRA_AL_PR_1A1_004 (Alignment)", "Rename to: JCB_DRA_M_PR_SW_1A1_004",
            "Why: The name doesn't follow the JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2.",
            "- Use M for an alignment, not AL.", "- Add the function SW (from the network JCB_DRA_N_PR_SW_1A1_001 in this model)."], al.Explanation);
        // Ground levels are not in the convention for drainage profiles: said as a fact, not as what the convention says, and not as a question.
        var pgl = r.Findings.First(f => f.ElementName!.EndsWith("PGL"));
        Assert.Null(pgl.Confirm);
        Assert.Contains("- Use the function FGL in place of 'PGL' after the number. The ending PGL is read as finished ground level (FGL).", pgl.Explanation!);
        Assert.Contains("- JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2 does not list this code for this kind of object. It lists the same code for other kinds of object, so the same code is used here.", pgl.Explanation!);
        Assert.All(r.Findings, f => Assert.DoesNotContain("our proposal", string.Join(" ", f.Explanation ?? []) + f.Problem + f.Confirm + f.Action, StringComparison.OrdinalIgnoreCase));
        Assert.All(r.Findings, f => Assert.DoesNotContain("to be checked", string.Join(" ", f.Explanation ?? []) + f.Problem + f.Confirm + f.Action, StringComparison.OrdinalIgnoreCase));
        // The full names pass when the team uses them.
        Assert.Equal(ResultStatus.Pass, Check(Model("P2426-1A1-EBH-DD-55001", n.Where(x => x.Value is not null).Select(x => (m.Elements.First(e => e.Name == x.Key).Kind, x.Value!, (string?)null)).ToArray())).Status);
    }

    /// <summary>
    /// Ghazaly's example of 29 December 2026: an MV alignment. One clear name, the convention by its full name, one short
    /// line per wrong part, and one direct question for the only part the name cannot say (proposed or existing).
    /// </summary>
    [Fact]
    public void An_mv_alignment_gets_EL_DIST_with_a_short_reason_per_wrong_part()
    {
        var r = Check(Model("P2426-1B1-EUT-DD-44051", ("Alignment", "JCB-ELE-1B1-MV-ALMT-009", null),
            ("Profile", "JCB-ELE-1B1-MV-ALMT-009 - Profile", "JCB-ELE-1B1-MV-ALMT-009"), ("ProfileView", "JCB-ELE-1B1-MV-ALMT-009 PV", "JCB-ELE-1B1-MV-ALMT-009")));
        var f = r.Findings.First(x => x.ElementName == "JCB-ELE-1B1-MV-ALMT-009");
        Assert.Equal("JCB_UTI_M_PR_EL-DIST_1B1_009", f.Suggested);
        Assert.Equal(
        [
            "JCB-ELE-1B1-MV-ALMT-009 (Alignment)",
            "Rename to: JCB_UTI_M_PR_EL-DIST_1B1_009",
            "Why: The name doesn't follow the JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2.",
            "- Separate the parts with underscores, not hyphens.",
            "- Use UTI for utilities, not ELE (from the file name, EUT is 'Utilities' in the MIDP).",
            "- Use M for an alignment, not ALMT.",
            "- Add the status: PR for proposed, EX for existing.",
            "- Use EL-DIST for MV, the code of the convention for electrical distribution (ADDC); it has no code for MV or for a voltage.",
            "- Put the location 1B1 just before the number.",
            "Question: Are the objects of this model proposed or existing? The new names take them as proposed (PR). This is asked once, for the 3 names of this model that do not say it.",
        ], f.Explanation);
        Assert.Equal("Are the objects of this model proposed or existing? The new names take them as proposed (PR). This is asked once, for the 3 names of this model that do not say it.", f.Confirm);
        // The same question is not repeated on the profile and the profile view (10.6).
        Assert.All(r.Findings.Where(x => x != f), x => Assert.Null(x.Confirm));
        Assert.All(r.Findings.Where(x => x != f), x => Assert.DoesNotContain(x.Explanation!, l => l.StartsWith("Question:")));
        // Its profile and profile view follow it.
        Assert.Equal("JCB_UTI_V_PR_EL-DIST_1B1_009", r.Findings.First(x => x.ElementName!.EndsWith("Profile")).Suggested);
        Assert.Equal("JCB_UTI_PV_PR_EL-DIST_1B1_009", r.Findings.First(x => x.ElementName!.EndsWith("PV")).Suggested);
        // The agreed names pass.
        Assert.Equal(ResultStatus.Pass, Check(Model("P2426-1B1-EUT-DD-44051", ("Alignment", "JCB_UTI_M_PR_EL-DIST_1B1_009", null),
            ("Profile", "JCB_UTI_V_PR_EL-DIST_1B1_009", "JCB_UTI_M_PR_EL-DIST_1B1_009"), ("ProfileView", "JCB_UTI_PV_PR_EL-DIST_1B1_009", "JCB_UTI_M_PR_EL-DIST_1B1_009"))).Status);
    }

    /// <summary>
    /// Agreed (10.6): HV and 132 kV are EL-TRAN (transmission, TRANSCO), MV and 11 / 22 / 33 kV are EL-DIST (distribution,
    /// ADDC), and plain EL when nothing in the name shows which.
    /// </summary>
    [Theory]
    [InlineData("JCB-ELE-1B1-HV-ALMT-004", "JCB_UTI_M_PR_EL-TRAN_1B1_004", "- Use EL-TRAN for HV, the code of the convention for electrical transmission (TRANSCO); it has no code for HV or for a voltage.")]
    [InlineData("JCB-ELE-1B1-132KV-ALMT-004", "JCB_UTI_M_PR_EL-TRAN_1B1_004", "- Use EL-TRAN for 132KV, the code of the convention for electrical transmission (TRANSCO); it has no code for HV or for a voltage.")]
    [InlineData("JCB-ELE-1B1-22KV-ALMT-004", "JCB_UTI_M_PR_EL-DIST_1B1_004", "- Use EL-DIST for 22KV, the code of the convention for electrical distribution (ADDC); it has no code for MV or for a voltage.")]
    [InlineData("JCB-ELE-1B1-ALMT-004", "JCB_UTI_M_PR_EL_1B1_004", "- Use EL for ELE, the plain electrical code: nothing in the name shows whether it is transmission (EL-TRAN) or distribution (EL-DIST).")]
    public void Voltages_get_the_transmission_or_distribution_code_and_plain_EL_when_nothing_shows_which(string name, string suggested, string line)
    {
        var f = Check(Model("P2426-1B1-EUT-DD-44051", ("Alignment", name, null))).Findings.First(x => x.ElementName == name);
        Assert.Equal(suggested, f.Suggested);
        Assert.Contains(line, f.Explanation!);
        Assert.DoesNotContain(f.Explanation!, l => l.Contains("proposal") || l.Contains("read as"));
    }

    [Fact]
    public void A_code_the_convention_does_not_state_is_said_as_a_reading_and_a_status_in_the_name_is_not_asked()
    {
        var r = Check(Model("P2426-1B1-EUT-DD-44051", ("Alignment", "JCB_UTI_M_PR_EL-LV_1B1_003", null), ("Alignment", "jcb_uti_m_pr_el-dist_1b1_005", null),
            ("Alignment", "JCB_UTI_M_PR_EL-DIST_1A1_006", null), ("Alignment", "XYZ_UTI_M_EX_EL-DIST_1B1_007_OLD", null)));
        string Why(string name) => string.Join(" | ", r.Findings.First(x => x.ElementName == name).Explanation!.Skip(3));
        Assert.Equal("- Use EL-DIST for LV. JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2 has no voltage codes: low voltage is read as EL-DIST (distribution).", Why("JCB_UTI_M_PR_EL-LV_1B1_003"));
        Assert.Equal("- Write the name in capital letters.", Why("jcb_uti_m_pr_el-dist_1b1_005"));
        Assert.Equal("- Use the location 1B1, not 1A1 (the file name).", Why("JCB_UTI_M_PR_EL-DIST_1A1_006"));
        Assert.Equal("- Use JCB as the company code, not XYZ. | - Leave out the text after the number: 'OLD'.", Why("XYZ_UTI_M_EX_EL-DIST_1B1_007_OLD"));
        Assert.All(r.Findings, f => Assert.Null(f.Confirm));
    }

    [Fact]
    public void Road_model_gets_full_names_and_keeps_its_road_codes()
    {
        var n = Names(Model("P2426-1B1-ECH-DD-08001",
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
    [InlineData("Network - (1)", "JCB_UTI_N_PR_EL_1A1_001")] // 44 = power, never potable water
    public void Network_names(string now, string full) => Assert.Equal(full, Names(Model("P2426-1A1-EUT-DD-44001", ("PipeNetwork", now, null)))[now]);

    [Theory]
    [InlineData("Alignment", "JCB_TRN_M_PR_Rbt_1A1_001")] // as written in the convention
    [InlineData("Alignment", "JCB_TRN_M_PR_Xl_1A1_001")]
    [InlineData("Surface", "JCB_TRN_SU_PR_STR-TOP_1A1_001")]
    [InlineData("PipeNetwork", "JCB_DRA_N_PR_SW_1A1_001")] // approved models use it
    public void Right_names_pass(string kind, string name) => Assert.Equal(ResultStatus.Pass, Check(Model("P2426-1A1-ECH-DD-08001", (kind, name, null))).Status);

    [Fact]
    public void Combination_the_convention_does_not_have_is_for_the_team()
    {
        var r = Check(Model("P2426-1A1-ECH-DD-08001", ("PipeNetwork", "JCB_TRN_N_PR_SW_1A1_001", null)));
        Assert.Equal(ResultStatus.Review, r.Status);
        Assert.True(r.Findings[0].ForReview);
    }

    [Fact]
    public void Profiles_with_their_alignment_name_added_are_for_the_team_and_never_get_one_name_twice()
    {
        const string al = "JCB_TRN_M_PR_R_1B1_203";
        var r = Check(Model("P2426-1B1-ECH-DD-08001", ("Alignment", al, null), ("Profile", "JCB_TRN_V_PR-" + al, al), ("Profile", "JCB_TRN_V_PR-" + al + " (2)", al), ("ProfileView", "JCB_TRN_PV_PR-" + al, al)));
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
            // Complete, or no name at all with the reason for the team: never a guess, never a gap in the name.
            Assert.All(r.Findings, f => { if (f.Suggested is null) Assert.NotEmpty(f.Confirm!); else Assert.Matches(@"^JCB_(TRN|UTI|DRA)_[A-Z-]+_(EX|PR)_[A-Za-z-]+_1[AB]\d_\d{3}$", f.Suggested); });
            var full = r.Findings.Where(f => f.Suggested is not null).Select(f => f.Suggested).ToList();
            Assert.Equal(full.Count, full.Distinct().Count());
        }
    }

    // ---------------- which discipline (the fault of 9.8: TRN / R in a drainage model) ----------------

    private static Finding One(string file, string name, string kind = "Profile", DocumentRegister? register = null, params (string Kind, string Name, string? Alignment)[] others)
    {
        var m = Model(file, [(kind, name, others.FirstOrDefault(o => o.Kind == "Alignment").Name), .. others]);
        return Check(m, register).Findings.Single(f => f.ElementName == name);
    }

    [Theory]
    [InlineData("P2426-1A1-EBH-DD-55001")]
    [InlineData("Drawing1_1A1")]           // the file name says nothing: the name itself does
    [InlineData("P2426-1A1-ECH-DD-08001")] // also in a road model
    public void The_discipline_in_the_name_stays_without_any_network(string file)
    {
        Assert.Equal("JCB_DRA_V_PR_SW_1A1_001", One(file, "JCB-DRA-F-PR-FL-1A1-001").Suggested);
        Assert.Equal("JCB_DRA_M_PR_SW_1A1_001", One(file, "JCB_DRA_AL_PR_1A1_001", "Alignment").Suggested);
        Assert.Equal("JCB_DRA_PV_PR_SW_1A1_001", One(file, "JCB_DRA_PV_PR_FL_1A1_001", "ProfileView").Suggested);
        Assert.Equal("JCB_DRA_N_PR_SW_1A1_001", One(file, "JCB_DRA_N_PR_1A1_001", "PipeNetwork").Suggested);
        var corridor = One(file, "JCB_DRA_C_PR_FL_1A1_001", "Corridor");
        Assert.Null(corridor.Suggested);
        Assert.Contains("JCB_DRA_C_PR_CH_1A1_001, JCB_DRA_C_PR_TR_1A1_001, JCB_DRA_C_PR_DU_1A1_001", corridor.Confirm);
    }

    [Fact]
    public void A_road_named_alignment_does_not_change_a_drainage_profile_and_both_clues_are_shown()
    {
        var f = One("P2426-1A1-EBH-DD-55001", "JCB-DRA-F-PR-FL-1A1-001", others: [("Alignment", "JCB_TRN_M_PR_R_1A1_001", null)]);
        Assert.Equal("JCB_DRA_V_PR_SW_1A1_001", f.Suggested);
        Assert.Contains("JCB_TRN_M_PR_R_1A1_001 says TRN", f.Confirm);
    }

    [Fact]
    public void The_discipline_comes_from_the_MIDP_before_the_file_name()
    {
        static DocumentRegister Midp(string name) => DocumentRegister.FromCsv($"Number,Discipline Name\nP2426-1A1-ECH-DD-08001,{name}\n", "midp.csv");
        var f = One("P2426-1A1-ECH-DD-08001", "Alignment - (1)", "Alignment", Midp("Hydrology and Drainage Design"));
        Assert.Equal("JCB_DRA_M_PR_SW_1A1_001", f.Suggested);
        Assert.Contains("the MIDP (Discipline Name 'Hydrology and Drainage Design')", string.Join(" ", f.Explanation!));
        Assert.Contains("says TRN", f.Confirm);
        Assert.Equal("JCB_TRN_M_PR_R_1A1_001", One("P2426-1A1-ECH-DD-08001", "Alignment - (1)", "Alignment", Midp("Highways / Road")).Suggested);
        // Not in the MIDP, or a discipline that names no pipes or roads: the file name.
        Assert.Equal("JCB_TRN_M_PR_R_1A1_001", One("P2426-1A1-ECH-DD-08002", "Alignment - (1)", "Alignment", Midp("Utilities")).Suggested);
        Assert.Equal("JCB_TRN_M_PR_R_1A1_001", One("P2426-1A1-ECH-DD-08001", "Alignment - (1)", "Alignment", Midp("Access Control")).Suggested);
    }

    [Theory]
    [InlineData("P2426-1A2-EUT-DD-47001", "JCB_UTI_N_PR_1A2_001", "PipeNetwork", "JCB_UTI_N_PR_GS_1A2_001")]
    [InlineData("P2426-1A1-EUT-DD-41001", "JCB_UTI_V_PR_FL_1A1_001", "Profile", "JCB_UTI_V_PR_PW_1A1_001")]
    [InlineData("P2426-1A1-EUT-DD-41001", "Alignment - (1)", "Alignment", "JCB_UTI_M_PR_PW_1A1_001")]
    [InlineData("P2426-1A1-EUT-DD-48001", "Network - (1)", "PipeNetwork", null)]  // combined services: nothing says which
    [InlineData("Drawing1", "Alignment - (1)", "Alignment", null)]
    [InlineData("Drawing1", "Surface1", "Surface", null)]
    [InlineData("P2426-1A1-EBH-DD-55001", "RAMP 2", "Alignment", null)]           // the model says drainage, the name says ramp
    [InlineData("P2426-1A1-EUT-DD-41001", "Existing ground", "Surface", null)]    // the convention has no UTI surface
    public void Utility_models_and_models_that_say_nothing(string file, string name, string kind, string? full)
    {
        var f = One(file, name, kind);
        Assert.Equal(full, f.Suggested);
        if (full is null) Assert.NotEmpty(f.Confirm!);
    }

    [Fact]
    public void One_storm_network_does_not_make_a_road_model_drainage() =>
        Assert.Equal("JCB_TRN_M_PR_R_1A1_001", One("P2426-1A1-ECH-DD-08001", "Alignment - (1)", "Alignment", others: [("PipeNetwork", "JCB_UTI_N_PR_SW_1A1_001", null)]).Suggested);

    [Fact]
    public void The_convention_is_never_called_by_its_revision_alone()
    {
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
            Assert.DoesNotMatch(@"(?<![A-Za-z0-9_])R2(?![A-Za-z0-9])", File.ReadAllText(f));
    }

    /// <summary>Found on 44051 (10.5): a ground profile still named after its surface got a road name, JCB_TRN_V_EX_R_1B1_002.</summary>
    [Fact]
    public void A_surface_profile_named_after_its_surface_follows_its_alignment()
    {
        var m = Model("P2426-1B1-EUT-DD-44051",
            ("PressureNetwork", "JCB_UTI_N_PR_EL-TRAN_1B1_001", null), ("Alignment", "JCB-ELE-1B1-HV-ALMT-002", null),
            ("Profile", "JCB_TRN_SU_EX_EGL_1B1_031 Surface (2)", "JCB-ELE-1B1-HV-ALMT-002"));
        var f = Check(m).Findings.Single(x => x.ElementName == "JCB_TRN_SU_EX_EGL_1B1_031 Surface (2)");
        Assert.Equal("JCB_UTI_V_EX_EGL_1B1_002", f.Suggested);
        Assert.DoesNotContain("TRN", f.Problem.Replace("JCB_TRN_SU_EX_EGL_1B1_031", ""));
        Assert.DoesNotContain("do not agree", f.Problem + f.Confirm);
    }
}
