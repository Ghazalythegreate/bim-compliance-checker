using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;
using Xunit;

namespace BimChecker.Tests;

/// <summary>Version 9.8: information fields by design stage, Uniclass values and layer replacements.</summary>
public class StageAndLayerTests
{
    private static string Rules(string f) => Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr", f);
    private static readonly ProjectProfile Profile = ProjectProfile.Load(Rules("hsr.project-profile.json"));

    private static CheckReport Run(ModelSnapshot m, string tool, string? stage) => new CheckRunner(RuleSetLoader.Load(Rules($"hsr-{tool}.rules.json")), Profile, new CheckOptions
    {
        Register = stage is null ? null : DocumentRegister.FromCsv($"Number,Current Design Stage\nP2426-1A1-EUT-DD-1,{stage}\n", "midp.csv"),
    }).Run(m);

    private static ModelSnapshot Model(params SnapshotElement[] parts)
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "P2426-1A1-EUT-DD-1" };
        m.Document["CustomPropertiesRead"] = "true";
        m.Elements.AddRange(parts);
        return m;
    }

    private static SnapshotElement Pipe(string id, string network, string ifc = "PH", string? ss = "Ss_55_70_95", string? ssTitle = "Water distribution network systems") => new()
    {
        Id = id, Kind = "PressurePipe", AlsoKinds = ["PressurePart"], Name = "Pipe " + id, Props =
        {
            ["Name"] = "Pipe " + id, ["NetworkName"] = network, ["Ifc_Entity"] = ifc, ["Ifc_Enumeration"] = ifc, ["Clash_Test_Code"] = ifc,
            ["Uniclass_2015_Ss_Code"] = ss, ["Uniclass_2015_Ss_Title"] = ssTitle,
            ["Uniclass_2015_Pr_Code"] = "Pr_65_52_07_36", ["Uniclass_2015_Pr_Title"] = "High-density polyethylene (HDPE) below-ground drainage pressure pipes and fittings",
        },
    };

    private const string IfcRule = "HSR-CHECKLIST-1.6.2-IFC-C3D", Uniclass = "HSR-CHECKLIST-1.6.2-C3D", Cobie = "HSR-CHECKLIST-1.6.2-COBIE-C3D";
    private static RuleResult One(CheckReport r, string id) => r.Results.Single(x => x.Rule.Id == id);

    [Theory]
    [InlineData("DCP2", ResultStatus.NotApplicable, 0)]
    [InlineData("DCP3", ResultStatus.Fail, 1)]
    [InlineData("NS", ResultStatus.NotChecked, 0)]
    [InlineData(null, ResultStatus.NotChecked, 0)]
    public void Ifc_fields_are_only_highlighted_at_DCP3(string? stage, ResultStatus status, int findings)
    {
        var r = One(Run(Model(Pipe("1", "JCB_UTI_N_PR_PW_1A1_001")), "nongraphical", stage), IfcRule);
        Assert.Equal(status, r.Status);
        Assert.Equal(findings, r.Findings.Count);
        if (findings == 0) return;
        Assert.Contains("still \"PH\"", r.Findings[0].Problem);
        Assert.StartsWith("Ifc_Entity = IfcPipeSegment; Ifc_Enumeration = RIGIDSEGMENT", r.Findings[0].Suggested);
        Assert.NotNull(r.Findings[0].Confirm);
    }

    [Fact]
    public void Cobie_is_for_maintainable_assets_only()
    {
        var pipe = Pipe("1", "JCB_UTI_N_PR_PW_1A1_001");
        pipe.Props["COBie.Type.Name"] = "PH";
        Assert.Equal(ResultStatus.NotApplicable, One(Run(Model(pipe), "nongraphical", "DCP3"), Cobie).Status);
    }

    [Fact]
    public void Uniclass_only_the_wrong_field_is_corrected_and_odd_network_names_are_read()
    {
        var title = Pipe("1", "JCB_UTI_N_PR_PW_1A1_001", ssTitle: "Water systems");
        var r = One(Run(Model(title), "nongraphical", "DCP2"), Uniclass);
        var wrong = Assert.Single(r.Findings);
        Assert.Equal("Change Uniclass_2015_Ss_Title from \"Water systems\" to \"Water distribution network systems\".", wrong.Suggested);
        Assert.Equal("Uniclass_2015_Ss_Title = Water systems", wrong.Found); // not the values that are right
        Assert.Equal("issue", wrong.Level);

        foreach (var (network, code) in new[] { ("JCB_UTI_N_PR_IR-RW_TRAN_1A1_001", "Ss_55_70_42"), ("JCB_UTI_N_PR_TL_ETI_1A1_001", "Ss_75_10_21"), ("JCB_UTI_N_PR_EL-22KV_1A1_001", "Ss_70_30_50"), ("JCB_UTI_N_PR_EL_1A1_001", "Ss_70_30_45") })
        {
            var f = Assert.Single(One(Run(Model(Pipe("1", network, ss: "", ssTitle: "")), "nongraphical", "DCP2"), Uniclass).Findings);
            Assert.StartsWith(code, f.Suggested);
        }
    }

    [Theory]
    [InlineData("C-POWR-NDRC_DUCT-N", "C-POWR-ENCS-NDRC-N")]
    [InlineData("C-TELE-DUCT-ETS-6W-E", "C-TELE-DUCT-6W-E")]
    [InlineData("C-TELE-RD_CROSSING", "C-TELE-DUCT-PIPC-N")]
    [InlineData("C-SEWER-PIPE-0200-N", "C-SSWR-PIPE-0200-N")]
    [InlineData("Piperun", "C-SSWR-CNTR")]
    [InlineData("EL- PRO. STREET LIGHT 10M POLE 3D", "C-LITE-POLE-10M-N")]
    [InlineData("DUMMY 4 SUR BRK LINE", "delete its 5 objects")]
    [InlineData("TITLE BLOCK-ANNO-TTLB", null)]
    [InlineData("STR_GEO_HATCH", null)]
    [InlineData("C-ROAD-MASS-VIEW-GRID-MAJR", null)]
    public void Wrong_layers_get_a_full_new_name_and_template_layers_are_not_listed(string layer, string? fix)
    {
        SnapshotElement L(string n) => new() { Id = n, Kind = "Layer", Name = n, Props = { ["Name"] = n, ["ObjectCount"] = "5", ["CanPurge"] = "false", ["ObjectTypes"] = "Line:5" } };
        var r = One(Run(Model(L(layer), L("C-SEWER-FITT-0200-N")), "model", "DCP2"), "HSR-CHECKLIST-1.7.5");
        var f = r.Findings.SingleOrDefault(x => x.ElementId == layer);
        if (fix is null) Assert.Null(f); else Assert.Contains(fix, f!.Suggested);
    }

    [Fact]
    public void An_empty_layer_that_purge_keeps_says_what_holds_it()
    {
        var e = new SnapshotElement { Id = "G", Kind = "Layer", Name = "G in Ano", Props = { ["Name"] = "G in Ano", ["ObjectCount"] = "0", ["CanPurge"] = "false", ["HeldBy"] = "block 'North arrow'" } };
        var f = Assert.Single(One(Run(Model(e), "model", "DCP2"), "HSR-CHECKLIST-1.7.5").Findings);
        Assert.Contains("block 'North arrow'", f.Suggested);
    }

    [Theory]
    [InlineData("Concrete manholes base units", true)]
    [InlineData("Duct banks", false)]          // the title of another code
    [InlineData("Concrete chambers", false)]
    public void Uniclass_title_spelling_is_minor_and_only_the_wrong_value_is_shown(string title, bool spelling)
    {
        var p = Pipe("1", "JCB_DRA_N_PR_SW_1A1_001", ss: "Ss_50_70_80", ssTitle: "Storm water gravity drainage systems");
        (p.Props["Uniclass_2015_Pr_Code"], p.Props["Uniclass_2015_Pr_Title"]) = ("Pr_65_52_01_20", title);
        var r = One(Run(Model(p), "nongraphical", "DCP2"), Uniclass);
        var f = Assert.Single(r.Findings);
        Assert.Equal(spelling ? "minor" : "issue", f.Level);
        Assert.Equal($"Uniclass_2015_Pr_Title = {title}", f.Found);
        Assert.Equal($"Change Uniclass_2015_Pr_Title from \"{title}\" to \"Concrete manhole base units\".", f.Suggested);
        Assert.DoesNotContain("Ss_", f.Problem + f.Found + f.Suggested);
        if (spelling) Assert.Equal("Only the Pr title is spelled differently. The Pr code Pr_65_52_01_20 is right.", f.Problem);
    }
}
