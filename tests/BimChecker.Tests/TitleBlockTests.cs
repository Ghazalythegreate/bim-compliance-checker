using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Tests;

/// <summary>
/// Test version 9: the splash screen fixes (wording, title convention, plain texts, review folder) and the
/// Check title blocks tool (every drawing sheet against its own MIDP row).
/// </summary>
public class TitleBlockTests
{
    private const string Drawing = "P2426-1A2-ECB-DG-89605";

    private static string Midp()
    {
        var path = SplashScreenTests.Midp(Fixtures.TempDir());
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet("Documents");
        var h = ws.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        ws.Cell(1, h.Count + 1).Value = "Document Status Name";
        h["Document Status Name"] = h.Count + 1;
        void Set(string col, string v) => ws.Cell(4, h[col]).Value = v;
        Set("Number", Drawing);
        Set("Description", "SECTION 1A2_HSR RW_1A2 (CH 34+460 TO 34+812)_GENERAL ARRANGEMENT DRAWINGS - SECTIONS");
        Set("WBS 3 - Package", "A2_WAL_B01_004");
        Set("Current Design Stage", "DCP2");
        Set("Current Design Stage Name", "DETAIL DESIGN CONTROL POINT 2");
        Set("Document to be Issued Revision", "AA");
        Set("Document Status Name", "Issued for Review");
        wb.Save();
        return path;
    }

    /// <summary>A drawing file with one sheet layout, its title block as attributes (values from Ghazaly's sample sheet).</summary>
    private static ModelSnapshot Sheet(Action<Dictionary<string, string?>>? change = null)
    {
        var tb = new SnapshotElement { Id = "3B7", Kind = "TitleBlock", Category = "Title Blocks", Name = "JCB-HSR-A1" };
        var p = tb.Props;
        p["Container"] = "SHEET 01"; p["Layout"] = "SHEET 01"; p["BlockName"] = "JCB-HSR-A1";
        // The real attribute tags of JCB-HSR-TMP-DWG-A1 Title Block Attributes.dwg (held in reverse order, as in the block).
        p["SH_TITLE3"] = "GENERAL ARRANGEMENT DRAWINGS - SECTIONS";
        p["SH_TITLE2"] = "HSR RW_1A2 (CH 34+460 TO 34+812)";
        p["SH_TITLE1"] = "SECTION 1A2";
        p["DRAWINGNUMBER"] = Drawing + "-2";
        p["SHEETNUMBER"] = "1 OF 1"; p["DRAWINGSCALE"] = "AS SHOWN"; p["CUSTOM1"] = "A1";
        p["PURPOSEOFISSUE"] = "DETAIL DESIGN CONTROL POINT 2"; p["SH_SUITABILITY2"] = "ISSUED FOR REVIEW";
        p["NR1"] = "AA"; p["PACKAGENUMBER"] = "PKG. A2_WAL_B01_004";
        p["DRAWN"] = "A. MONTASER"; p["CHECKED"] = "K. ALSHAWAF"; p["APPROVED"] = "A. RIAZ";
        p["DRN_DT"] = "24/12/2025"; p["CHK_DT"] = "24/12/2025"; p["APRV_DT"] = "24/12/2025";
        for (int i = 0; i <= 8; i++)
        {
            p[$"REV{i}"] = i == 0 ? "AA" : ""; p[$"DAY{i}"] = i == 0 ? "24/12/2025" : ""; p[$"DESCR{i}"] = i == 0 ? "ISSUED FOR REVIEW" : "";
            p[$"DWR{i}"] = i == 0 ? "AMA" : ""; p[$"CHK{i}"] = i == 0 ? "HMD" : ""; p[$"APP{i}"] = i == 0 ? "AMR" : "";
        }
        change?.Invoke(p);
        var m = new ModelSnapshot { Platform = "civil3D", FileName = Drawing, FilePath = "C:/ACC/HSR/REVIEW/" + Drawing + ".dwg" };
        m.Document["SoftwareVersion"] = "2024";
        m.Collection("kinds.TitleBlock");
        m.Elements.Add(tb);
        return m;
    }

    private static Dictionary<string, RuleResult> Run(ModelSnapshot model, string tool)
    {
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var rules = RuleSetLoader.Load(RuleSetLoader.FindTool(dir, tool)!);
        var profile = ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json"));
        var report = new CheckRunner(rules, profile, new CheckOptions { Register = DocumentRegister.Load(Midp(), "Documents", "Number") }).Run(model);
        return report.Results.ToDictionary(r => r.Rule.Id);
    }

    [Fact]
    public void The_sample_sheet_passes_every_title_block_rule()
    {
        var results = Run(Sheet(), "titleblocks");
        Assert.Equal(13, results.Count);
        var notPass = results.Values.Where(r => r.Status != ResultStatus.Pass).Select(r => $"{r.Rule.Id} {r.Status}: {r.Message}").ToList();
        Assert.Empty(notPass);
    }

    /// <summary>The title block slide allows 45 characters on a title line (the tool used 40 up to test version 10.4).</summary>
    [Theory]
    [InlineData(41, ResultStatus.Pass)]
    [InlineData(45, ResultStatus.Pass)]
    [InlineData(46, ResultStatus.Fail)]
    public void A_title_line_may_hold_45_characters(int length, ResultStatus expected)
    {
        var results = Run(Sheet(p => p["SH_TITLE3"] = new string('A', length)), "titleblocks");
        Assert.Equal(expected, results["HSR-TB-03"].Status);
    }

    [Fact]
    public void Each_sheet_is_compared_with_its_own_MIDP_row()
    {
        var results = Run(Sheet(p =>
        {
            p["DRAWINGNUMBER"] = Drawing; // no stage ending
            p["SH_TITLE3"] = "GENERAL ARRANGEMENT DRAWINGS - SECTIONS AND DETAILS OF WALL";
            p["SHEETNUMBER"] = "1/1"; p["DRAWINGSCALE"] = "1-250"; p["CUSTOM1"] = "A3";
            p["SH_SUITABILITY2"] = "ISSUED FOR CONSTRUCTION"; p["PACKAGENUMBER"] = "PKG_A2_WAL_B01_005"; p["CHK_DT"] = "";
        }), "titleblocks");
        Assert.Equal(Drawing + "-2", results["HSR-TB-01"].Findings.Single().Suggested);
        Assert.Equal(ResultStatus.Fail, results["HSR-TB-02"].Status);
        Assert.Contains("longer than 45", results["HSR-TB-03"].Findings.Single().Problem);
        Assert.Equal(ResultStatus.Fail, results["HSR-TB-04"].Status);
        Assert.Equal(ResultStatus.Fail, results["HSR-TB-05"].Status);
        Assert.Equal(ResultStatus.Fail, results["HSR-TB-06"].Status);
        Assert.Equal("Issued for Review", results["HSR-TB-08"].Findings.Single().Suggested);
        Assert.Equal("A2_WAL_B01_004", results["HSR-TB-10"].Findings.Single().Suggested);
        Assert.Contains("title block", results["HSR-TB-08"].Message);
        Assert.Contains("CHK_DT", results["HSR-TB-13"].Findings.Single().Problem);
    }

    [Fact]
    public void A_sheet_not_in_the_MIDP_fails_and_the_splash_screen_is_not_a_title_block()
    {
        // A wrong number on a sheet of a drawing file named in the MIDP: compared with the file's row.
        var results = Run(Sheet(p => p["DRAWINGNUMBER"] = "P2426-1A2-ECB-DG-99999-2"), "titleblocks");
        Assert.Contains("the MIDP gives 'P2426-1A2-ECB-DG-89605-2'", results["HSR-TB-01"].Findings.Single().Problem);
        var unknown = Sheet(p => p["DRAWINGNUMBER"] = "P2426-1A2-ECB-DG-99999-2");
        unknown.FileName = "Sheets set 3";
        Assert.Contains("is not in the MIDP", Run(unknown, "titleblocks")["HSR-TB-01"].Findings.Single().Problem);

        var splash = Run(SplashScreenTests.Model(), "titleblocks");
        Assert.Equal(ResultStatus.NotChecked, splash["HSR-TB-01"].Status);
        Assert.Contains("is not *SPLASH*", splash["HSR-TB-01"].Message);
    }

    [Fact]
    public void Splash_messages_say_splash_screen_and_the_title_convention_and_folder_are_checked()
    {
        var results = Run(SplashScreenTests.Model(p =>
        {
            p["MODEL_TITLE"] = "ROAD ALIGNMENT 3D MODEL";
            p["REVISION"] = "AB";
        }), "splash");
        Assert.Contains("splash screen", results["HSR-SPLASH-10"].Message);
        Assert.DoesNotContain("title block", results["HSR-SPLASH-10"].Message);
        Assert.False(results.ContainsKey("HSR-SPLASH-16")); // the MIDP description is the only reference for the title
        Assert.Equal(ResultStatus.Fail, results["HSR-SPLASH-06"].Status);
        Assert.Equal(ResultStatus.Pass, results["HSR-SPLASH-17"].Status);

        var elsewhere = SplashScreenTests.Model();
        elsewhere.FilePath = "C:/Users/me/Desktop/" + elsewhere.FileName + ".dwg";
        var moved = Run(elsewhere, "splash")["HSR-SPLASH-17"];
        Assert.Equal(ResultStatus.NotChecked, moved.Status); // a local copy says nothing about the package
        elsewhere.FilePath = "C:/ACC/HSR/REVIEW/PKG_B1_SB1_HYW_009/" + elsewhere.FileName + ".dwg";
        var other = Run(elsewhere, "splash")["HSR-SPLASH-17"];
        Assert.Equal(ResultStatus.Review, other.Status);
        Assert.True(other.Findings.Single().ForReview);
        Assert.Null(other.Findings.Single().Suggested);
    }

    [Fact]
    public void Plain_texts_on_the_splash_layout_become_fields()
    {
        var fields = LooseText.Fields(
        [
            new TextItem("C3D VERSION", 100, 50, 2.5),
            new TextItem("2024", 130, 50.2, 2.5),
            new TextItem("PKG. B1_SB1_HYW_002", 5, 2, 2.5),
            new TextItem("REVISION", 100, 40, 2.5),
        ], ["REVISION"]);
        Assert.Equal("2024", fields["C3D VERSION"]);
        Assert.Equal("B1_SB1_HYW_002", fields["PKG"]);
        Assert.False(fields.ContainsKey("REVISION")); // already an attribute
        Assert.True(CheckRunner.SameField("PKG_A2_WAL_B01_004", "A2_WAL_B01_004"));
        Assert.False(CheckRunner.SameField("X1_A2_WAL_B01_004", "A2_WAL_B01_004"));
        // A WBS line above the MIDP title is allowed; a title cut short is not.
        Assert.True(CheckRunner.SameLines("SECTION 1A2 - HSR UNDERBRIDGES\nLIST OF DRAWINGS", "LIST OF DRAWINGS"));
        Assert.False(CheckRunner.SameLines("SECTION 1A2\nLIST OF", "LIST OF DRAWINGS"));
    }
}
