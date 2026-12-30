using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Tests;

/// <summary>
/// The HSR splash screen check: splash screen fields against the MIDP Manager export, with the HSR rule pack and profile.
/// Values follow the example splash screen Ghazaly walked through (Section 1B1 road alignment model, DCP2, revision AA).
/// </summary>
public class SplashScreenTests
{
    private const string Number = "P2426-1B1-ECH-DD-08001";

    /// <summary>An export laid out like MIDP Manager's: a Documents sheet with the full header, and an options sheet.</summary>
    internal static string Midp(string dir, string stage = "DCP2", string stageName = "DETAIL DESIGN CONTROL POINT 2")
    {
        var path = Path.Combine(dir, "midp.xlsx");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Documents");
        string[] h = ["Number", "Description", "Sheet No", "Total Sheets", "Project", "Project Name", "WBS 1 - Section", "WBS 1 - Section Name",
            "Location", "Location Name", "WBS 2 - Asset & Location", "WBS 2 - Asset & Location Name", "WBS 3 - Package", "WBS 3 - Package Name",
            "Discipline", "Discipline Name", "Type", "Type Name", "Current Design Stage", "Current Design Stage Name",
            "Document to be Issued Revision", "Document to be Issued Revision Name"];
        for (int i = 0; i < h.Length; i++) ws.Cell(1, i + 1).Value = h[i];
        object[] row = [Number, "SECTION 1B1-ROADS AND HIGHWAYS_1B1- ROAD ALIGNMENT 3D MODEL", "", "", "P2426", "D&B Contract", "Section 1B1", "Section 1B1",
            "1B1", "Mainline", "08", "Roads and Highways_1B1", "B1_SB1_HYW_002", "HYW_Permanent Road Design",
            "ECH", "Highways / Road", "DD", "DD - 3D Model Maps", stage, stageName, "AA", "AA"];
        for (int i = 0; i < row.Length; i++) ws.Cell(2, i + 1).Value = row[i]?.ToString();
        ws.Cell(3, 1).Value = "P2426-1B1-ECH-DD-08005"; ws.Cell(3, 2).Value = "SECTION 1B1-ROADS AND HIGHWAYS_1B1- ROAD CORRIDOR 3D MODEL";
        ws.Cell(3, 21).Value = "AA";
        var opts = wb.AddWorksheet("AttributesOptions");
        opts.Cell(1, 1).Value = "Project"; opts.Cell(2, 1).Value = "Code";
        wb.SaveAs(path);
        return path;
    }

    /// <summary>A Civil 3D drawing whose SPLASH SCREEN layout holds the title block as attributes, revision table rows 1-10.</summary>
    internal static ModelSnapshot Model(Action<Dictionary<string, string?>>? change = null, string fileName = Number)
    {
        var tb = new SnapshotElement { Id = "2A1", Kind = "TitleBlock", Category = "Title Blocks", Name = "JCB-HSR-SPLASH" };
        var p = tb.Props;
        p["Container"] = "SPLASH SCREEN"; p["Layout"] = "SPLASH SCREEN"; p["BlockName"] = "JCB-HSR-SPLASH";
        p["MODEL_TITLE"] = "SECTION 1B1-ROADS AND HIGHWAYS_1B1-ROAD ALIGNMENT 3D MODEL";
        p["MODEL_NUMBER"] = Number + "-2";
        p["PROJECT_STAGE"] = "DETAIL DESIGN CONTROL POINT 2";
        p["DISCIPLINE"] = "HIGHWAYS / ROAD";
        p["C3D_VERSION"] = "2024";
        p["AUTHOR"] = "G.SINGH"; p["CHECKED_BY"] = "J. ROCES"; p["APPROVED_BY"] = "A. RIAZ"; p["DATE"] = "11-12-2026";
        p["REVISION"] = "AA";
        p["PACKAGE_NO"] = "PKG. B1_SB1_HYW_002";
        p["WBS1"] = "1B1"; // a one-off numbered field: not part of the revision table
        for (int i = 1; i <= 10; i++)
        {
            p[$"REV{i}"] = i == 1 ? "AA" : ""; p[$"DATE{i}"] = i == 1 ? "11/12/2026" : ""; p[$"DESCRIPTION{i}"] = i == 1 ? "ISSUED FOR REVIEW" : "";
            p[$"DRAW{i}"] = i == 1 ? "GLS" : ""; p[$"CHKD{i}"] = i == 1 ? "JRR" : ""; p[$"APPD{i}"] = i == 1 ? "AMR" : "";
        }
        change?.Invoke(p);
        var m = new ModelSnapshot { Platform = "civil3D", FileName = fileName, FilePath = @"C:\ACC\HSR\REVIEW\PKG_B1_SB1_HYW_002\" + fileName + ".dwg" };
        m.Document["FileName"] = fileName;
        m.Document["SoftwareVersion"] = "2024";
        m.Document["CurrentLayout"] = "SPLASH SCREEN";
        m.Add("layouts", "SPLASH SCREEN");
        m.Collection("kinds.TitleBlock");
        m.Elements.Add(tb);
        return m;
    }

    private static Dictionary<string, RuleResult> Run(ModelSnapshot model, string? midp = null, bool noRegister = false)
    {
        var dir = Path.Combine(RepoRoot(), "rulesets", "hsr");
        var rules = SplashScreenTests.HsrRules();
        rules = rules with { Rules = rules.Rules.Where(r => r.Id.StartsWith("HSR-SPLASH-")).ToList() };
        var profile = ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json"));
        var register = noRegister ? null : DocumentRegister.Load(midp ?? Midp(Fixtures.TempDir()), "Documents", "Number");
        var report = new CheckRunner(rules, profile, new CheckOptions { Register = register }).Run(model);
        return report.Results.ToDictionary(r => r.Rule.Id);
    }

    [Fact]
    public void The_example_splash_screen_passes_every_rule()
    {
        var results = Run(Model());
        var notPass = results.Values.Where(r => r.Status != ResultStatus.Pass && r.Status != ResultStatus.NotApplicable)
            .Select(r => $"{r.Rule.Id} {r.Status}: {r.Message}").ToList();
        Assert.Empty(notPass);
        Assert.Equal(ResultStatus.NotApplicable, results.GetValueOrDefault("HSR-SPLASH-03")?.Status ?? ResultStatus.NotApplicable); // Revit only: not run
        Assert.False(results.ContainsKey("HSR-SPLASH-14")); // Revit version: skipped on a Civil 3D drawing
    }

    [Fact]
    public void Wrong_values_fail_with_the_MIDP_value_as_the_fix()
    {
        var results = Run(Model(p =>
        {
            p["MODEL_NUMBER"] = Number; // no stage ending
            p["DISCIPLINE"] = "Highways";
            p["REVISION"] = "AB";
            p["C3D_VERSION"] = "2026";
            p["APPROVED_BY"] = "";
            p["APPD1"] = "";
        }));
        var number = results["HSR-SPLASH-05"];
        Assert.Equal(ResultStatus.Fail, number.Status);
        Assert.Equal(Number + "-2", Assert.Single(number.Findings).Suggested);
        Assert.Equal("Highways / Road", results["HSR-SPLASH-08"].Findings.Single().Suggested);
        Assert.Equal("AA", results["HSR-SPLASH-10"].Findings.Single().Suggested);
        var version = results["HSR-SPLASH-13"];
        Assert.Equal(ResultStatus.Fail, version.Status);
        Assert.Contains("allowed: 2024", version.Findings.Single().Problem);
        Assert.Contains("APPROVED_BY", results["HSR-SPLASH-15"].Findings.Single().Problem);
        Assert.Contains("APPD", results["HSR-SPLASH-12"].Findings.Single().Problem);
        Assert.Equal(ResultStatus.Pass, results["HSR-SPLASH-06"].Status); // title differs only in spaces
    }

    /// <summary>
    /// 10.6: when the splash screen and the MIDP give different stages, either may be wrong. The rows about the stage say
    /// so, like the warning at the top; they no longer only say "change the splash screen".
    /// </summary>
    [Fact]
    public void Stage_rows_say_that_either_the_splash_screen_or_the_MIDP_may_be_wrong()
    {
        var results = Run(Model(p => { p["MODEL_NUMBER"] = Number + "-3"; p["PROJECT_STAGE"] = "DETAIL DESIGN CONTROL POINT 3"; }), Midp(Fixtures.TempDir(), "DCP1", "DETAIL DESIGN CONTROL POINT 1"));
        foreach (var id in new[] { "HSR-SPLASH-05", "HSR-SPLASH-07" })
        {
            Assert.Equal(ResultStatus.Fail, results[id].Status);
            var f = Assert.Single(results[id].Findings);
            Assert.StartsWith("The splash screen and the MIDP do not give the same stage, and either one may be wrong. If the MIDP is right: change ", f.Action);
            Assert.EndsWith(" If the splash screen is right: correct the Current Design Stage in the MIDP.", f.Action);
        }
        Assert.Contains(Number + "-1", results["HSR-SPLASH-05"].Findings[0].Action);
        Assert.Contains("DETAIL DESIGN CONTROL POINT 1", results["HSR-SPLASH-07"].Findings[0].Action);
    }

    /// <summary>
    /// 10.6 (Ghazaly, 29 December): the splash screen must say exactly what the MIDP says. Only capital letters and extra
    /// spaces are ignored: "&amp;" against "and", or a missing dash, is a finding. The dash and other special characters
    /// are read from the MIDP as they are, from an Excel export and from a CSV export.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_title_with_dashes_and_special_characters_is_compared_exactly_through_xlsx_and_csv(bool xlsx)
    {
        const string title = "SECTION 1A1 - HYDROLOGY & DRAINAGE \u2013 STORMWATER (PHASE 1A) 3D MODEL, 50% / N\u00b0 2";
        string Register()
        {
            var dir = Fixtures.TempDir();
            var path = Midp(dir);
            if (xlsx)
            {
                using var wb = new XLWorkbook(path);
                wb.Worksheet("Documents").Cell(2, 2).Value = title;
                wb.Save();
                return path;
            }
            var csv = Path.Combine(dir, "midp.csv");
            File.WriteAllText(csv, "Number,Description,Discipline Name,Current Design Stage,Current Design Stage Name,Document to be Issued Revision,WBS 3 - Package\r\n" +
                $"{Number},\"{title}\",Highways / Road,DCP2,DETAIL DESIGN CONTROL POINT 2,AA,B1_SB1_HYW_002\r\n", new System.Text.UTF8Encoding(true));
            return csv;
        }
        RuleResult Title(string onSplash)
        {
            var dir = Path.Combine(RepoRoot(), "rulesets", "hsr");
            var rules = HsrRules();
            rules = rules with { Rules = rules.Rules.Where(r => r.Id == "HSR-SPLASH-06").ToList() };
            var register = DocumentRegister.Load(Register(), xlsx ? "Documents" : null, "Number");
            return new CheckRunner(rules, ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json")), new CheckOptions { Register = register }).Run(Model(p => p["MODEL_TITLE"] = onSplash)).Results.Single();
        }
        // The same text passes; capital letters and extra spaces do not matter.
        Assert.Equal(ResultStatus.Pass, Title(title).Status);
        Assert.Equal(ResultStatus.Pass, Title("Section 1A1  -  Hydrology & Drainage \u2013 Stormwater (Phase 1A) 3D Model, 50% / N\u00b0 2").Status);
        // "and" for "&", a missing dash, another kind of dash: each is a finding, and the MIDP value is shown with its characters.
        foreach (var wrong in new[] { title.Replace("&", "AND"), title.Replace(" - ", "  "), title.Replace("\u2013", "-"), title.Replace("\u00b0", "o") })
        {
            var r = Title(wrong);
            Assert.Equal(ResultStatus.Fail, r.Status);
            Assert.Contains(title, r.Findings[0].Suggested ?? r.Findings[0].ShouldBe ?? "");
        }
    }

    [Fact]
    public void Stage_ending_follows_the_MIDP_stage_and_unknown_stages_go_to_review()
    {
        var dir = Fixtures.TempDir();
        var dcp3 = Run(Model(p => { p["MODEL_NUMBER"] = Number + "-3"; p["PROJECT_STAGE"] = "DETAIL DESIGN CONTROL POINT 3"; }), Midp(dir, "DCP3", "DETAIL DESIGN CONTROL POINT 3"));
        Assert.Equal(ResultStatus.Pass, dcp3["HSR-SPLASH-05"].Status);
        Assert.Equal(ResultStatus.Pass, dcp3["HSR-SPLASH-07"].Status);

        var notStarted = Run(Model(), Midp(Fixtures.TempDir(), "NS", "NOT STARTED"));
        Assert.Equal(ResultStatus.Review, notStarted["HSR-SPLASH-05"].Status);
        Assert.Contains("NS", notStarted["HSR-SPLASH-05"].Message);
    }

    [Fact]
    public void Revision_table_latest_row_is_the_highest_revision()
    {
        var results = Run(Model(p => { p["REV2"] = "AB"; p["DATE2"] = "01/01/2027"; p["DESCRIPTION2"] = "ISSUED FOR REVIEW"; p["DRAW2"] = "GLS"; p["CHKD2"] = "JRR"; p["APPD2"] = "AMR"; }));
        var latest = results["HSR-SPLASH-11"];
        Assert.Equal(ResultStatus.Fail, latest.Status);
        Assert.Equal("AB", latest.Findings.Single().Found);
        Assert.Equal("AA", latest.Findings.Single().Suggested);

        var empty = Run(Model(p => { for (int i = 1; i <= 10; i++) p[$"REV{i}"] = ""; }));
        Assert.Equal(ResultStatus.Fail, empty["HSR-SPLASH-11"].Status);
    }

    [Fact]
    public void A_model_missing_from_the_MIDP_fails_and_no_MIDP_means_not_checked()
    {
        var missing = Run(Model(fileName: "P2426-1B1-ECH-DD-09999"));
        Assert.Equal(ResultStatus.Fail, missing["HSR-SPLASH-04"].Status);
        Assert.Equal(1, missing.Values.Count(r => r.Status == ResultStatus.Fail)); // one finding, not one per field
        Assert.Contains("not in the MIDP", missing["HSR-SPLASH-05"].Message);

        var local = Run(Model(fileName: Number + "_gsingh")); // a local copy still finds its row
        Assert.Equal(ResultStatus.Pass, local["HSR-SPLASH-04"].Status);

        var none = Run(Model(), noRegister: true);
        Assert.Equal(ResultStatus.NotChecked, none["HSR-SPLASH-05"].Status);
        Assert.Contains("MIDP", none["HSR-SPLASH-05"].Message);
        Assert.Equal(ResultStatus.Pass, none["HSR-SPLASH-13"].Status); // needs no MIDP
    }

    [Fact]
    public void Unknown_field_names_are_listed_so_the_profile_can_be_corrected()
    {
        var results = Run(Model(p => { p["MDL_NUM"] = p["MODEL_NUMBER"]; p.Remove("MODEL_NUMBER"); }));
        var r = results["HSR-SPLASH-05"];
        Assert.Equal(ResultStatus.NotChecked, r.Status);
        Assert.Contains("MDL_NUM", r.Message);
    }

    [Fact]
    public void No_splash_layout_fails_the_layout_rule()
    {
        var m = Model(p => p["Container"] = "Layout1");
        m.Collections["layouts"] = [new SnapshotItem { Name = "Layout1" }];
        m.Document["CurrentLayout"] = "Model";
        var results = Run(m);
        Assert.Equal(ResultStatus.Fail, results["HSR-SPLASH-01"].Status);
        Assert.Equal(ResultStatus.Review, results["HSR-SPLASH-02"].Status);
        Assert.Equal(ResultStatus.NotChecked, results["HSR-SPLASH-05"].Status);
    }

    [Fact]
    public void Register_reads_xlsx_and_round_trips_through_csv()
    {
        var reg = DocumentRegister.Load(Midp(Fixtures.TempDir()));
        Assert.Equal("Documents", reg.SheetName);
        Assert.Equal(2, reg.Rows.Count);
        Assert.Equal("B1_SB1_HYW_002", reg.Find(Number + ".dwg")!["WBS 3 - Package"]);
        var back = DocumentRegister.FromCsv(reg.ToCsv(), "x");
        Assert.Equal(reg.Rows[0]["Description"], back.Rows[0]["Description"]);
        Assert.Equal("D&B Contract", back.Rows[0]["Project Name"]);
    }

    [Fact]
    public void Hsr_rule_pack_is_valid_against_its_profile()
    {
        var dir = Path.Combine(RepoRoot(), "rulesets", "hsr");
        var issues = RuleSetLoader.Validate(SplashScreenTests.HsrRules(), ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json")));
        Assert.Empty(issues.Where(i => i.IsError && i.RuleId.StartsWith("HSR-SPLASH")).Select(i => i.RuleId + ": " + i.Message));
        Assert.DoesNotContain(issues, i => i.RuleId == "(profile)" && i.Message.Contains("splashScreen"));
    }

    /// <summary>All HSR tool rule sets (splash, title blocks, model, graphical, non-graphical) as one, for tests that pick rules by id.</summary>
    internal static RuleSet HsrRules()
    {
        var dir = Path.Combine(RepoRoot(), "rulesets", "hsr");
        var sets = Directory.GetFiles(dir, "hsr-*.rules.json").Where(f => !f.EndsWith("hsr-submission.rules.json")).OrderBy(f => f).Select(RuleSetLoader.Load).ToList();
        return sets[0] with { Tool = null, Rules = sets.SelectMany(r => r.Rules).ToList() };
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BimComplianceChecker.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}

internal static class SplashModel
{
    public static ModelSnapshot Make() => SplashScreenTests.Model();
    public static string Midp(string dir) => SplashScreenTests.Midp(dir);
}

public class ReviewCommentsTests
{
    [Fact]
    public void Failed_splash_fields_become_numbered_comments_with_markup_boxes()
    {
        var dir = Path.Combine(Root(), "rulesets", "hsr");
        var rules = SplashScreenTests.HsrRules();
        var profile = ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json"));
        var model = SplashModel.Make();
        var tb = model.Elements.Single(e => e.Kind == "TitleBlock");
        tb.Props["REVISION"] = "AB";
        tb.Props["AUTHOR"] = "";
        // Civil 3D gives the real position of each attribute.
        tb.FieldBoxes = new() { ["REVISION"] = new FieldBox { X = 0.9, Y = 0.83, W = 0.05, H = 0.02 } };
        var register = DocumentRegister.Load(SplashModel.Midp(Fixtures.TempDir()));
        var report = new CheckRunner(rules, profile, new CheckOptions { Register = register }).Run(model);

        var rc = ReviewComments.From(report, profile, "P2426-1B1-ECH-DD-08001", "MIDP");
        Assert.All(rc.Comments, c => Assert.StartsWith("HSR-SPLASH", c.RuleId)); // review.categories keeps the splash screen only
        var rev = rc.Comments.Single(c => c.Field == "REVISION");
        Assert.Equal("REVISION shows 'AB'; it should be 'AA' (as per MIDP).", rev.Text);
        Assert.False(rev.Markup!.Box.Approximate);
        Assert.Equal("AA", rev.Markup.Note);
        var author = rc.Comments.Single(c => c.Field == "AUTHOR");
        Assert.Equal("AUTHOR is not filled in.", author.Text);
        Assert.True(author.Markup!.Box.Approximate); // typical position from the profile
        Assert.Equal(Enumerable.Range(1, rc.Comments.Count), rc.Comments.Select(c => c.Number));

        var text = rc.ToText();
        Assert.Contains("1. ", text);
        Assert.Contains("P2426-1B1-ECH-DD-08001", text);
        var json = System.Text.Json.JsonDocument.Parse(rc.ToJson()).RootElement;
        Assert.Equal(ReviewComments.Schema, json.GetProperty("schema").GetString());
        Assert.Equal(rc.Comments.Count, json.GetProperty("comments").GetArrayLength());
        Assert.Contains("explicit OK", rc.AgentInstructions("x.json", "x.txt"));
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BimComplianceChecker.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
