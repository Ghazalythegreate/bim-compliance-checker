using BimChecker.Core;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Tests;

/// <summary>The review summary for ACC: four parts, one example per kind of finding, everything else in the Excel.</summary>
public class AccSummaryTests
{
    private static CheckReport Run(string tool, ModelSnapshot m, string stage = "DCP2")
    {
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var rules = RuleSetLoader.Load(Path.Combine(dir, $"hsr-{tool}.rules.json"));
        return new CheckRunner(rules, ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json")), new CheckOptions
        {
            Register = DocumentRegister.Load(SplashScreenTests.Midp(Fixtures.TempDir(), stage, "DETAIL DESIGN CONTROL POINT " + stage[3]), "Documents", "Number"),
        }).Run(m);
    }

    private static ModelSnapshot Model()
    {
        var m = SplashScreenTests.Model(p => { p["REVISION"] = "01"; p["REV1"] = "01"; });
        m.Document["CustomPropertiesRead"] = "true";
        SnapshotElement E(string id, string kind, string name, params (string, string)[] props)
        {
            var e = new SnapshotElement { Id = id, Kind = kind, Category = kind, Name = name };
            if (kind is "Alignment" or "PipeNetwork") e.AlsoKinds = ["Civil3DObject"];
            e.Props["Name"] = name;
            foreach (var (k, v) in props) e.Props[k] = v;
            m.Elements.Add(e);
            return e;
        }
        E("N1", "PipeNetwork", "JCB_DRA_N_PR_SW_1B1_001");
        E("A1", "Alignment", "JCB_DRA_AL_PR_1B1_004", ("Uniclass_2015_Ss_Code", "Ss_50_70_80"), ("Uniclass_2015_Ss_Title", "Storm water gravity drainage systems"), ("Uniclass_2015_Pr_Code", "Pr_65_52"), ("Uniclass_2015_Pr_Title", "Pipe, tube and fitting products"));
        E("P1", "Pipe", "CO-58", ("NetworkName", "JCB_DRA_N_PR_SW_1B1_001"), ("Ifc_Entity", "PH"), ("Ifc_Enumeration", "PH"), ("Clash_Test_Code", "PH"),
            ("Uniclass_2015_Ss_Code", "Ss_50_70_80"), ("Uniclass_2015_Ss_Title", "Storm water gravity drainage systems"), ("Uniclass_2015_Pr_Code", "Pr_65_52"), ("Uniclass_2015_Pr_Title", "Pipe, tube and fitting products"));
        m.Collection("purgeable").Add(new SnapshotItem { Name = "Block '=A1+1' is not used.", ElementName = "=A1+1 \u0001<&>", Category = "Block" });
        return m;
    }

    [Fact]
    public void All_four_parts_are_always_there_and_the_title_block_never()
    {
        var none = AccSummary.From(new Dictionary<string, CheckReport?>(), "P2426-1B1-ECH-DD-08001.dwg").ToText();
        Assert.Equal("P2426-1B1-ECH-DD-08001, BIM review:\r\nSplash screen: not checked.\r\nModel: not checked.\r\nGraphical: not checked.\r\nNon-graphical: not checked.\r\n", none);

        var m = Model();
        var text = AccSummary.From(new Dictionary<string, CheckReport?> { ["splash"] = Run("splash", m), ["model"] = Run("model", m), ["nongraphical"] = Run("nongraphical", m) }, m.FileName).ToText();
        Assert.Contains("Splash screen: 2 values do not match the MIDP or the BEP, e.g. the revision is 01 and should be AA.", text);
        Assert.Contains("1 of 2 objects does not follow JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2, e.g. alignment JCB_DRA_AL_PR_1B1_004 should be JCB_DRA_M_PR_SW_1B1_004.", text);
        Assert.Contains("One unused item needs to be purged.", text);
        Assert.Contains("Graphical: not checked.", text);
        Assert.Contains("Non-graphical: no issues found on the 2 objects.", text);   // DCP2: PH is not required, so not said
        Assert.DoesNotContain("title block", text, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("The full list is in the attached Excel.\r\n", text);
    }

    [Fact]
    public void At_DCP3_the_placeholders_are_in_the_summary()
    {
        var m = Model();
        var text = AccSummary.From(new Dictionary<string, CheckReport?> { ["nongraphical"] = Run("nongraphical", m, "DCP3") }, m.FileName).ToText();
        Assert.Contains("IFC entity, IFC enumeration and clash test code are not filled in on the only object (value “PH”), e.g. pipe CO-58 in JCB_DRA_N_PR_SW_1B1_001.", text);
    }

    [Fact]
    public void The_Excel_opens_and_carries_the_version_and_every_finding()
    {
        var m = Model();
        var path = Path.Combine(Fixtures.TempDir(), "summary.xlsx");
        AccSummary.From(new Dictionary<string, CheckReport?> { ["splash"] = Run("splash", m), ["model"] = Run("model", m) }, m.FileName, "DCP2").SaveExcel(path);
        using var wb = new XLWorkbook(path);
        Assert.Contains("version " + ToolVersion.Number, wb.Worksheet("Summary").Cell(2, 1).GetString());
        Assert.Equal(["No", "Object", "Name now", "Rename to", "Why", "Question"], Enumerable.Range(1, 6).Select(c => wb.Worksheet("Object names").Cell(4, c).GetString()));
        Assert.Equal("JCB_DRA_M_PR_SW_1B1_004", wb.Worksheet("Object names").Cell(5, 4).GetString());
        Assert.StartsWith("The name doesn't follow the JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2.", wb.Worksheet("Object names").Cell(5, 5).GetString());
        Assert.Equal("=A1+1 <&>", wb.Worksheet("Unused items").Cell(5, 3).GetString()); // text, never a formula
        Assert.Equal("Object names", XlsxTable.SheetNames(path).First(n => n.StartsWith("Object")));
        Assert.DoesNotContain(wb.Worksheets, w => w.Name.Contains("itle"));
    }
}
