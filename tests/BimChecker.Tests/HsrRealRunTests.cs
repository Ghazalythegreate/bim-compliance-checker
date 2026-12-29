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
        var rules = SplashScreenTests.HsrRules();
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
        Assert.Equal(new[] { "GN-ANNO-TTLB" }, bad);
        Assert.All(r.Findings, f => Assert.DoesNotContain("$profile", f.Problem));
    }

    [Fact]
    public void Layers_fail_only_on_discipline_status_or_structure_and_the_rest_is_not_listed()
    {
        var m = Model();
        void Use(string name, int count, bool purge) { var e = m.Elements.Single(x => x.Name == name); e.Props["ObjectCount"] = count.ToString(); e.Props["CanPurge"] = purge ? "true" : "false"; }
        void Add(string name, int count, string types) => m.Elements.Add(new SnapshotElement { Id = "L" + m.Elements.Count, Kind = "Layer", Name = name,
            Props = { ["Name"] = name, ["ObjectCount"] = count.ToString(), ["CanPurge"] = "false", ["ObjectTypes"] = types } });
        Use("A-DETL-THIN", 0, true);
        Use("GN-ANNO-TTLB", 12, false);
        Use("C-ROAD-AV3D", 0, false);
        Add("C-ROAD-ASPT", 14, "Subassembly:12;Line:2");
        Add("C-LITE-POLE-TYP14B", 29, "BlockReference:29");
        Add("C-LITE-POLE-TYP1-Q", 3, "BlockReference:3");
        Add("Z-Zz_60_50_30-P_CadSprElevSmooth", 4, "Line:4");
        var r = Run(m, "HSR-CHECKLIST-1.7.5")["HSR-CHECKLIST-1.7.5"];
        var f = r.Findings.ToDictionary(x => x.Found!);
        Assert.Equal(ResultStatus.Fail, r.Status);
        // Valid discipline, status and structure: right, whatever the minor group, and not mentioned at all.
        Assert.Equal(new[] { "C-LITE-POLE-TYP1-Q", "GN-ANNO-TTLB", "Z-Zz_60_50_30-P_CadSprElevSmooth" }, f.Keys.OrderBy(x => x, StringComparer.Ordinal));
        Assert.DoesNotContain("log", r.Message);

        // The fixed parts fail.
        Assert.False(f["GN-ANNO-TTLB"].ForReview);
        Assert.Contains("discipline designator", f["GN-ANNO-TTLB"].Problem);
        Assert.StartsWith("Rename it with a discipline designator from the guide", f["GN-ANNO-TTLB"].Suggested);
        Assert.False(f["C-LITE-POLE-TYP1-Q"].ForReview);
        Assert.Contains("status letter", f["C-LITE-POLE-TYP1-Q"].Problem);
        Assert.False(f["Z-Zz_60_50_30-P_CadSprElevSmooth"].ForReview);
        Assert.Contains("does not follow the layer naming structure", f["Z-Zz_60_50_30-P_CadSprElevSmooth"].Problem);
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
                e.Props["Uniclass_2015_Ss_Code"] = ss; e.Props["Uniclass_2015_Ss_Title"] = "Road spaces";
                e.Props["Uniclass_2015_Pr_Code"] = "Pr_25_93_45_18"; e.Props["Uniclass_2015_Pr_Title"] = "Concrete kerbs";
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
        // The surface is not asked for codes: this model holds a network, and a network model is submitted without surfaces (10.6).
        Assert.Equal(5, r.CheckedCount);
        Assert.Equal(new[] { manhole.Id, alignment.Id, unknown.Id }, r.Findings.Select(f => f.ElementId));
        Assert.DoesNotContain(r.Findings, x => x.ElementId == surface.Id);
        var f = r.Findings.ToDictionary(x => x.ElementId!);

        // Without a network in the model the surface stays and gets its codes from the LOIN Matrix.
        m.Elements.Remove(manhole);
        var alone = Run(m, Id)[Id].Findings.Single(x => x.ElementId == surface.Id);
        Assert.Equal("Ss_15_10 Groundworks and earthworks systems; Pr_80_51_85_66 Precise levels", alone.Suggested);
        Assert.Contains(alone.Explanation!, l => l.Contains("LOIN Matrix") && l.Contains("140"));
        Assert.Equal("Ss_50_70_80 Storm water gravity drainage systems; Pr_65_52_01_20 Concrete manhole base units", f[manhole.Id].Suggested);
        Assert.Contains(f[manhole.Id].Explanation!, l => l.Contains("network name"));

        // The LOIN Matrix row wins, but the reviewer is told what the team used on the other road alignments.
        Assert.StartsWith("Ss_30_14_05", f[alignment.Id].Suggested);
        Assert.Contains(f[alignment.Id].Explanation!, l => l.Contains("2 other alignments") && l.Contains("SL_80_35"));

        // Neither the name nor the file says what it is: no codes are guessed, the name comes first.
        Assert.StartsWith("Name the object with the naming convention first", f[unknown.Id].Suggested);
        // In a road model the codes follow the full new name the name check suggests, and the team confirms.
        m.FileName = "P2426-1B1-ECH-DD-08001";
        var road = Run(m, Id)[Id].Findings.Single(x => x.ElementId == unknown.Id);
        Assert.StartsWith("Ss_", road.Suggested);
        Assert.Contains("confirm the name first", road.Confirm);
    }

    [Fact]
    public void Uniclass_networks_are_not_checked_and_encasements_follow_the_service_inside()
    {
        const string Id = "HSR-CHECKLIST-1.6.2-C3D";
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        m.Document["CustomPropertiesRead"] = "true";
        m.Elements.Add(new SnapshotElement { Id = "1", Kind = "PipeNetwork", Name = "JCB_UTI_EN_PR_SL_1B1_001", Props = { ["Name"] = "JCB_UTI_EN_PR_SL_1B1_001" } });
        m.Elements.Add(new SnapshotElement { Id = "2", Kind = "Pipe", Name = "Pipe - (1)", Props = { ["Name"] = "Pipe - (1)", ["NetworkName"] = "JCB_UTI_EN_PR_SL_1B1_001" } });
        m.Elements.Add(new SnapshotElement { Id = "3", Kind = "Pipe", Name = "Pipe - (2)", Props = { ["Name"] = "Pipe - (2)", ["NetworkName"] = "JCB_UTI_N_PR_PW-TRAN_1B1_001" } });
        var r = Run(m, Id)[Id];
        Assert.Equal(2, r.CheckedCount);                       // the network itself is a container: not checked
        var f = r.Findings.ToDictionary(x => x.ElementId!);
        Assert.Equal("Ss_70_80_25_70 Roadway lighting systems; Pr_65_70_11_25 Duct banks", f["2"].Suggested);
        Assert.StartsWith("Ss_55_70_95 Water distribution network systems; Pr_65_52_07_36", f["3"].Suggested);
    }

    [Fact]
    public void Uniclass_codes_in_the_LOIN_are_accepted_and_others_are_listed_for_review()
    {
        const string Id = "HSR-CHECKLIST-1.6.2-C3D";
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "x" };
        m.Document["CustomPropertiesRead"] = "true";
        SnapshotElement Pipe(string id, string ss, string ssTitle, string pr, string prTitle) => new()
        {
            Id = id, Kind = "Pipe", Name = "Pipe " + id, Props =
            {
                ["Name"] = "Pipe " + id, ["NetworkName"] = "JCB_UTI_EN_PR_SL_1B1_001",
                ["Uniclass_2015_Ss_Code"] = ss, ["Uniclass_2015_Ss_Title"] = ssTitle, ["Uniclass_2015_Pr_Code"] = pr, ["Uniclass_2015_Pr_Title"] = prTitle,
            },
        };
        // The team's codes from Ghazaly's screenshot: valid, accepted.
        m.Elements.Add(Pipe("1", "Ss_70_80_25_70", "Roadway lighting systems", "Pr_65_70_11_25", "Duct banks"));
        // Another LOIN code than the suggestion: still accepted.
        m.Elements.Add(Pipe("2", "Ss_37_16_90_28", "External underground service duct systems", "Pr_65_70_11_30", "Flexible conduit"));
        var r = Run(m, Id)[Id];
        Assert.Equal(ResultStatus.Pass, r.Status);

        m.Elements.Add(Pipe("3", "Ss_70_80_25_99", "Roadway lighting systems", "Pr_65_70_11_25", "Ducts"));
        r = Run(m, Id)[Id];
        Assert.Equal(ResultStatus.Review, r.Status);
        var f = Assert.Single(r.Findings);
        Assert.True(f.ForReview);
        Assert.Contains("Ss_70_80_25_99 is not in", f.Problem);
        Assert.Contains("The Pr code Pr_65_70_11_25 is in the LOIN Matrix as \"Duct banks\"", f.Problem);
        Assert.Equal("Change Uniclass_2015_Ss_Code from \"Ss_70_80_25_99\" to \"Ss_70_80_25_70\". Change Uniclass_2015_Pr_Title from \"Ducts\" to \"Duct banks\".", f.Suggested); // only what is wrong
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
        var rules = SplashScreenTests.HsrRules();
        foreach (var rule in rules.Rules)
        {
            var text = RuleDescriber.Describe(rule) + " " + RuleDescriber.Describe(rule.Fix);
            Assert.False(text.Contains("$profile") || text.Contains("{") || text.Contains("^("), $"{rule.Id}: {text}");
        }
        var splash = rules.Rules.Single(r => r.Id == "HSR-SPLASH-05");
        Assert.StartsWith("Splash screen: the ", RuleDescriber.Describe(splash));
    }
}
