using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>
/// Fixes from Ghazaly's first real Civil 3D 2024 run (P2426-1B1-ERN-DD-08051, test version 5):
/// layers from the HSR layer list, C3D object names with "_", the UTM84-40N code, the real splash block tags and
/// plain wording in the explanation box.
/// </summary>
public class HsrRealRunTests
{
    private static Dictionary<string, RuleResult> Run(ModelSnapshot model, params string[] ids)
    {
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var rules = RuleSetLoader.Load(Path.Combine(dir, "hsr-qa.rules.json"));
        rules = rules with { Rules = rules.Rules.Where(r => ids.Contains(r.Id)).ToList() };
        var profile = ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json"));
        var register = DocumentRegister.Load(SplashScreenTests.Midp(Fixtures.TempDir()), "Documents", "Number");
        var report = new CheckRunner(rules, profile, new CheckOptions { Register = register, IncludeProposed = true }).Run(model);
        return report.Results.ToDictionary(r => r.Rule.Id);
    }

    private static ModelSnapshot Model()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "P2426-1B1-ECH-DD-08001" };
        m.Document["FileName"] = m.FileName;
        m.Document["ModelKind"] = "3D";
        m.Document["CoordinateSystem"] = "UTM84-40N";
        m.Collection("kinds.TitleBlock");
        int id = 1;
        void Add(string kind, string name) => m.Elements.Add(new SnapshotElement { Id = (id++).ToString("X"), Kind = kind, Name = name, Props = { ["Name"] = name } });
        foreach (var l in new[] { "0", "Defpoints", "C-ANNO-TABL-PATT", "A-DETL-THIN", "c-road-prof-text", "G-PROF-GRID-MAJR", "GN-ANNO-TTLB", "C-ROAD-AV3D" }) Add("Layer", l);
        foreach (var n in new[] { "JCB_TRN_SU_EX_EGL_1B1_031", "JCB_TRN_M_PR_R_1B1_203", "JCB_UTI_N_PR_PW-TRAN_1B1_001", "JCB-TRN-SU-EX-EGL-1B1-031" }) Add("Civil3DObject", n);
        return m;
    }

    [Fact]
    public void Layers_in_the_HSR_layer_list_pass_and_others_are_named_plainly()
    {
        var r = Run(Model(), "HSR-CHECKLIST-1.7.5")["HSR-CHECKLIST-1.7.5"];
        Assert.Equal(ResultStatus.Fail, r.Status);
        var bad = r.Findings.Select(f => f.Found).ToList();
        Assert.Equal(new[] { "A-DETL-THIN", "GN-ANNO-TTLB", "C-ROAD-AV3D" }, bad);
        Assert.All(r.Findings, f => Assert.DoesNotContain("$profile", f.Problem));
        Assert.Contains("approved layer list", r.Findings[0].Problem);
    }

    [Fact]
    public void Layers_not_in_the_list_say_what_to_do()
    {
        var m = Model();
        void Use(string name, int count, bool purge) { var e = m.Elements.Single(x => x.Name == name); e.Props["ObjectCount"] = count.ToString(); e.Props["CanPurge"] = purge ? "true" : "false"; }
        Use("A-DETL-THIN", 0, true);
        Use("GN-ANNO-TTLB", 12, false);
        Use("C-ROAD-AV3D", 0, false);
        m.Elements.Add(new SnapshotElement { Id = "99", Kind = "Layer", Name = "C-ANNO-MTCH", Props = { ["Name"] = "C-ANNO-MTCH", ["ObjectCount"] = "3", ["CanPurge"] = "false", ["ObjectTypes"] = "MatchLine:3" } });
        m.Elements.Add(new SnapshotElement { Id = "98", Kind = "Layer", Name = "C-ROAD-ASPT", Props = { ["Name"] = "C-ROAD-ASPT", ["ObjectCount"] = "14", ["CanPurge"] = "false", ["ObjectTypes"] = "Subassembly:12;Line:2" } });
        m.Elements.Add(new SnapshotElement { Id = "97", Kind = "Layer", Name = "C-ROAD-QQQQ", Props = { ["Name"] = "C-ROAD-QQQQ", ["ObjectCount"] = "5", ["CanPurge"] = "false", ["ObjectTypes"] = "Line:5" } });
        var r = Run(m, "HSR-CHECKLIST-1.7.5")["HSR-CHECKLIST-1.7.5"];
        var aspt = r.Findings.Single(f => f.Found == "C-ROAD-ASPT");
        Assert.Equal("Move its 14 objects to C-ROAD-ASSM, then purge this layer.", aspt.Suggested);
        var text = string.Join("\n", aspt.Explanation!);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "aspt-explanation.txt"), text);
        Assert.Contains("ASPT = not a minor group 1 code in the guide", text);
        Assert.Contains("C = Civil (OK), ROAD = Roadways (OK)", text);
        Assert.Contains("Subassembly 12, Line 2", text);
        Assert.Contains("'Civil-Roadways-Assemblies and subassemblies'", text);
        Assert.Contains("Other options: C-ROAD-ASSM-", text);
        // Plain linework says nothing about the layer: no layer is named.
        Assert.StartsWith("Move its 5 objects to an approved layer (e.g. one of the C-ROAD layers)", r.Findings.Single(f => f.Found == "C-ROAD-QQQQ").Suggested);
        var fix = r.Findings.ToDictionary(f => f.Found!, f => f.Suggested);
        Assert.Equal("Purge this layer (nothing uses it).", fix["A-DETL-THIN"]);
        Assert.StartsWith("Move its 12 objects to an approved layer and purge", fix["GN-ANNO-TTLB"]);
        Assert.StartsWith("No objects, but a style or block uses it", fix["C-ROAD-AV3D"]);
        Assert.Equal("Move its 3 objects to C-ANNO-MATC, then purge this layer.", fix["C-ANNO-MTCH"]);
    }

    [Fact]
    public void Civil3D_object_names_use_underscores_as_in_R2()
    {
        var r = Run(Model(), "HSR-CHECKLIST-1.7.5-NAME")["HSR-CHECKLIST-1.7.5-NAME"];
        var f = Assert.Single(r.Findings);
        Assert.Equal("JCB-TRN-SU-EX-EGL-1B1-031", f.Found);
        Assert.Equal("JCB_TRN_SU_EX_EGL_1B1_031", f.Suggested);
    }

    [Fact]
    public void Uniclass_is_checked_on_alignments_and_physical_objects_and_suggested_from_the_LOIN_Matrix()
    {
        const string Id = "HSR-CHECKLIST-1.6.2-C3D";
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        m.Document["CustomPropertiesRead"] = "true";
        int id = 1;
        SnapshotElement Add(string kind, string name, string? ss = null, string? network = null)
        {
            var e = new SnapshotElement { Id = (id++).ToString("X"), Kind = kind, Name = name, Props = { ["Name"] = name } };
            if (network is not null) e.Props["NetworkName"] = network;
            if (ss is not null)
            {
                e.Props["Uniclass_2015_Ss_Code"] = ss; e.Props["Uniclass_2015_Ss_Title"] = "Team title";
                e.Props["Uniclass_2015_Pr_Code"] = "Pr_99"; e.Props["Uniclass_2015_Pr_Title"] = "Team product";
            }
            m.Elements.Add(e);
            return e;
        }
        Add("Alignment", "JCB_TRN_M_PR_R_1B1_201", "SL_80_35");
        Add("Alignment", "JCB_TRN_M_PR_R_1B1_202", "SL_80_35");
        Add("Profile", "JCB_TRN_V_PR_R_1B1_201");            // not checked: the codes sit on the alignment
        Add("ProfileView", "JCB_TRN_PV_PR_R_1B1_201");       // not checked
        Add("Site", "Site 1");                                // not checked
        var surface = Add("Surface", "JCB_TRN_SU_EX_EGL_1B1_031");
        var manhole = Add("Structure", "Structure - (4)", network: "JCB_DRA_N_PR_SW_1B1_001");
        var alignment = Add("Alignment", "JCB_TRN_M_PR_R_1B1_203");
        var unknown = Add("Alignment", "Rail alignment");

        var r = Run(m, Id)[Id];
        Assert.Equal(ResultStatus.Fail, r.Status);
        Assert.Equal(6, r.CheckedCount);
        Assert.Equal(new[] { surface.Id, manhole.Id, alignment.Id, unknown.Id }, r.Findings.Select(f => f.ElementId));
        var f = r.Findings.ToDictionary(x => x.ElementId!);

        Assert.Equal("Ss_15_10 Groundworks and earthworks systems; Pr_80_51_85_66 Precise levels", f[surface.Id].Suggested);
        Assert.Contains(f[surface.Id].Explanation!, l => l.Contains("LOIN Matrix") && l.Contains("140"));
        Assert.Equal("Ss_50_35_08_85 Surface water below-ground drainage pipeline systems; Pr_65_52_01_20 Concrete manhole base units", f[manhole.Id].Suggested);
        Assert.Contains(f[manhole.Id].Explanation!, l => l.Contains("network name"));

        // The LOIN Matrix row wins, but the reviewer is told what the team used on the other road alignments.
        Assert.StartsWith("Ss_30_14_05", f[alignment.Id].Suggested);
        Assert.Contains(f[alignment.Id].Explanation!, l => l.Contains("2 other alignments") && l.Contains("SL_80_35"));

        // A name that says nothing: no suggestion.
        Assert.Null(f[unknown.Id].Suggested);
        Assert.Contains(f[unknown.Id].Explanation!, l => l.StartsWith("No suggestion"));
    }

    [Fact]
    public void Uniclass_values_of_other_objects_are_suggested_when_the_LOIN_Matrix_has_no_row()
    {
        const string Id = "HSR-CHECKLIST-1.6.2-C3D";
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        m.Document["CustomPropertiesRead"] = "true";
        foreach (var (n, i) in new[] { "JCB_TRN_C_PR_BR_1B1_001", "JCB_TRN_C_PR_BR_1B1_002", "JCB_TRN_C_PR_BR_1B1_003" }.Select((n, i) => (n, i)))
        {
            var e = new SnapshotElement { Id = i.ToString(), Kind = "Corridor", Name = n, Props = { ["Name"] = n } };
            if (i < 2)
            {
                e.Props["Uniclass_2015_Ss_Code"] = "Ss_20_50_25"; e.Props["Uniclass_2015_Ss_Title"] = "Bridge deck systems";
                e.Props["Uniclass_2015_Pr_Code"] = "Pr_20_85_14_16"; e.Props["Uniclass_2015_Pr_Title"] = "Concrete solid slabs";
            }
            m.Elements.Add(e);
        }
        var f = Assert.Single(Run(m, Id)[Id].Findings);
        Assert.Equal("Ss_20_50_25 Bridge deck systems; Pr_20_85_14_16 Concrete solid slabs", f.Suggested);
        Assert.Contains(f.Explanation!, l => l.Contains("2 other corridors") && l.Contains("already filled in"));
    }

    [Fact]
    public void Profiles_named_with_their_alignment_are_for_the_team_to_decide()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        foreach (var (n, i) in new[] { "JCB_TRN_V_PR-JCB_TRN_M_PR_R_1B1_203", "JCB_TRN_PV_PR-JCB_TRN_M_PR_JN_1B1_205 (1)", "JCB_TRN_V_PR-JCB_TRN_FR_PR_R_1B1_201 (74)", "JCB_TRN_M_PR_R_1B1_203" }.Select((n, i) => (n, i)))
            m.Elements.Add(new SnapshotElement { Id = i.ToString(), Kind = "Civil3DObject", Name = n, Props = { ["Name"] = n } });
        var r = Run(m, "HSR-CHECKLIST-1.7.5-NAME")["HSR-CHECKLIST-1.7.5-NAME"];
        Assert.Equal(ResultStatus.Review, r.Status);
        Assert.All(r.Findings, f => Assert.True(f.ForReview));
        Assert.Equal(new[] { "JCB_TRN_V_PR_R_1B1_203", "JCB_TRN_PV_PR_JN_1B1_205", "JCB_TRN_V_PR_R_1B1_201" }, r.Findings.Select(f => f.Suggested));
        Assert.Contains("team", r.Findings[0].Problem);

        m.Elements.Add(new SnapshotElement { Id = "9", Kind = "Civil3DObject", Name = "Rail Embankment", Props = { ["Name"] = "Rail Embankment" } });
        r = Run(m, "HSR-CHECKLIST-1.7.5-NAME")["HSR-CHECKLIST-1.7.5-NAME"];
        Assert.Equal(ResultStatus.Fail, r.Status);
        Assert.Contains("3 names for the team", r.Message);
    }

    [Fact]
    public void UTM84_40N_is_the_project_coordinate_system()
    {
        var r = Run(Model(), "HSR-CHECKLIST-1.4.2")["HSR-CHECKLIST-1.4.2"];
        Assert.Equal(ResultStatus.Pass, r.Status);
        Assert.Contains("UTM84-40N (read from the code only", r.Message);
        Assert.Contains("datum WGS84 matches, projection UTM matches, zone 40 North matches", r.Message);
        Assert.Contains("P2426-AUH-GAM-PL-00004 rev AB", r.Message);
        Assert.Contains("Vertical datum NAAD", r.Message);

        // With the Civil 3D definition read, as in Drawing Settings > Units and Zone.
        var m = Model();
        m.Document["CoordinateSystemDescription"] = "UTM-WGS 1984 datum, Zone 40 North, Meter; Cent. Meridian 57d E";
        m.Document["CoordinateSystemDatum"] = "WGS84"; m.Document["CoordinateSystemProjection"] = "UTM";
        r = Run(m, "HSR-CHECKLIST-1.4.2")["HSR-CHECKLIST-1.4.2"];
        Assert.Equal(ResultStatus.Pass, r.Status);
        Assert.Contains("(UTM-WGS 1984 datum, Zone 40 North, Meter; Cent. Meridian 57d E)", r.Message);

        // Wrong zone and datum are named part by part.
        m.Document["CoordinateSystem"] = "UTM83-39N";
        m.Document.Remove("CoordinateSystemDescription"); m.Document.Remove("CoordinateSystemDatum"); m.Document.Remove("CoordinateSystemProjection");
        r = Run(m, "HSR-CHECKLIST-1.4.2")["HSR-CHECKLIST-1.4.2"];
        Assert.Equal(ResultStatus.Fail, r.Status);
        Assert.Equal("Coordinate system datum is NAD83, BEP says WGS84; zone is 39 North, BEP says 40 North.", r.Findings.Single().Problem);
        Assert.Equal("WGS84", CoordinateSystemParts.Parse("EPSG:32640").Datum);
        Assert.Equal(40, CoordinateSystemParts.Parse("WGS 84 / UTM zone 40N").Zone);
        Assert.Equal("40N", CheckRunner.Utm("UTM-WGS84 Zone 40 North (vertical datum NAAD)"));
        Assert.Equal("40N", CheckRunner.Utm("WGS 84 / UTM zone 40N"));
    }

    [Fact]
    public void The_real_splash_block_tags_are_read()
    {
        // Tags of the JCB HSR splash block as read from the real drawing; a second block sits on the same layout.
        var m = SplashModel.Make();
        var tb = m.Elements.Single(e => e.Kind == "TitleBlock");
        foreach (var k in tb.Props.Keys.Where(k => k.Contains("REV") || k.Contains("DATE") || k.Contains("DESCR") || k.Contains("DRAW") || k.Contains("CHKD") || k.Contains("APPD") || k is "AUTHOR" or "CHECKED_BY" or "APPROVED_BY").ToList())
            tb.Props.Remove(k);
        tb.Props["REVISION"] = "AA"; tb.Props["REV_DATE"] = "11/12/2026";
        for (int i = 0; i <= 8; i++)
        {
            tb.Props[$"REV{i}"] = i == 0 ? "AA" : ""; tb.Props[$"DAY{i}"] = i == 0 ? "11/12/2026" : ""; tb.Props[$"DESCR{i}"] = i == 0 ? "ISSUED FOR REVIEW" : "";
            tb.Props[$"DWR{i}"] = i == 0 ? "GLS" : ""; tb.Props[$"CHK{i}"] = i == 0 ? "JRR" : ""; tb.Props[$"APP{i}"] = i == 0 ? "" : "";
        }
        m.Elements.Add(new SnapshotElement { Id = "2B0", Kind = "TitleBlock", Name = "TTLB ATTRB-HS", Props = { ["Container"] = "SPLASH SCREEN", ["Layout"] = "SPLASH SCREEN", ["NOTE"] = "x" } });
        var r = Run(m, "HSR-SPLASH-11", "HSR-SPLASH-12", "HSR-SPLASH-15");
        Assert.Equal(ResultStatus.Pass, r["HSR-SPLASH-11"].Status);
        Assert.DoesNotContain("Not found", r["HSR-SPLASH-12"].Message);
        Assert.Equal("APP0", Assert.Single(r["HSR-SPLASH-12"].Findings).FixProperty);
        var who = r["HSR-SPLASH-15"];
        Assert.Equal(ResultStatus.Fail, who.Status);
        Assert.DoesNotContain("Not found", who.Message);
    }

    [Fact]
    public void Explanation_text_has_no_profile_references_or_templates()
    {
        var rules = RuleSetLoader.Load(Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr", "hsr-qa.rules.json"));
        foreach (var rule in rules.Rules)
        {
            var text = RuleDescriber.Describe(rule) + " " + RuleDescriber.Describe(rule.Fix);
            Assert.False(text.Contains("$profile") || text.Contains("{") || text.Contains("^("), $"{rule.Id}: {text}");
        }
        var splash = rules.Rules.Single(r => r.Id == "HSR-SPLASH-05");
        Assert.StartsWith("Splash screen: the ", RuleDescriber.Describe(splash));
    }
}
