using System.Text.Json.Nodes;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;
using BimChecker.Pdf;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace BimChecker.Tests;

/// <summary>Test version 9.3: drawings issued as DWG and PDF, the six extra checks and the comment for ACC.</summary>
public class DrawingCheckTests
{
    private const string No = "P2426-ZIA-EUT-DG-49100";
    private static readonly string Dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
    private static ProjectProfile Profile => ProjectProfile.Load(Path.Combine(Dir, "hsr.project-profile.json"));

    private static DocumentRegister Midp(string rev = "AA") => DocumentRegister.FromCsv(
        "Number,Description,WBS 3 - Package,Document Status Name,Current Design Stage,Current Design Stage Name,Document to be Issued Revision\n" +
        $"{No},SECTION 1D-UTILITIES_STREET LIGHTING LAYOUT,1D_UTI_001,Issued for Review,DCP3,DETAIL DESIGN CONTROL POINT 3,{rev}\n" +
        "P2426-ZIA-EUT-DG-49101,SECTION 1D-UTILITIES_SECOND SHEET,1D_UTI_001,Issued for Review,DCP3,DETAIL DESIGN CONTROL POINT 3,AA\n" +
        "P2426-ZIA-EUT-DG-60000,OTHER PACKAGE,9Z_UTI_009,Issued for Review,DCP3,DETAIL DESIGN CONTROL POINT 3,AA\n" +
        "P2426-ZIA-EUT-ML-08051,A MODEL,1D_UTI_001,Issued for Review,DCP3,DETAIL DESIGN CONTROL POINT 3,AA\n", "midp.csv");

    private static readonly Dictionary<string, string> Good = new()
    {
        ["SH_TITLE1"] = "SECTION 1D-UTILITIES", ["SH_TITLE2"] = "STREET LIGHTING LAYOUT", ["SHEETNUMBER"] = "1 OF 1", ["DRAWINGSCALE"] = "1:1000", ["CUSTOM1"] = "A1",
        ["PURPOSEOFISSUE"] = "DETAIL DESIGN CONTROL POINT 3", ["SH_SUITABILITY"] = "ISSUED FOR REVIEW", ["DRAWINGNUMBER"] = No + "-3", ["NR1"] = "AA", ["PACKAGENUMBER"] = "PKG. 1D_UTI_001",
        ["DRAWN"] = "A. ONE", ["DRN_DT"] = "18/12/2026", ["CHECKED"] = "B. TWO", ["CHK_DT"] = "18/12/2026", ["APPROVED"] = "C. THREE", ["APRV_DT"] = "18/12/2026",
        ["REV0"] = "AA", ["DAY0"] = "18/12/2026", ["DESCR0"] = "ISSUED FOR REVIEW", ["DWR0"] = "AON", ["CHK0"] = "BTW", ["APP0"] = "CTH",
    };

    private static DrawingFile File(string name, bool pdf, Dictionary<string, string>? change = null, Action<DrawingFile>? more = null)
    {
        var tb = new SnapshotElement { Id = "1", Kind = "TitleBlock" };
        foreach (var kv in Good) tb.Props[kv.Key] = kv.Value;
        foreach (var kv in change ?? []) tb.Props[kv.Key] = kv.Value;
        tb.Props["Container"] = "SHEET";
        var f = new DrawingFile { Path = $"C:\\Issue\\{name}.{(pdf ? "pdf" : "dwg")}", IsPdf = pdf, Sheets = [new DrawingSheet { Name = "SHEET", TitleBlock = tb }] };
        more?.Invoke(f);
        return f;
    }

    private static DrawingCheckReport Run(DocumentRegister? midp, string[] off, params DrawingFile[] files) =>
        new DrawingCheck(RuleSetLoader.Load(RuleSetLoader.FindTool(Dir, "titleblocks")!), RuleSetLoader.Load(RuleSetLoader.FindTool(Dir, "model")!), Profile, midp, off).Run(files);

    private static DrawingResult One(DrawingCheckReport r) => r.Drawings.Single(d => d.Number == No);

    [Fact]
    public void A_correct_DWG_and_PDF_pair_has_no_findings()
    {
        var d = One(Run(Midp(), [], File(No, false, more: f => { f.Layers.Add(new SnapshotElement { Id = "9", Kind = "Layer", Name = "0" }); f.Sheets[0].Viewports.Add(new() { Area = 100, Scales = [1000] }); }), File(No, true)));
        Assert.Empty(d.Findings);
        Assert.Empty(d.Notes);
        Assert.Equal("OK", d.Status);
        Assert.Contains("no comments", d.Comment);
        Assert.Equal("DWG + PDF", d.Files);
    }

    [Fact]
    public void The_title_block_is_read_from_a_PDF_by_position()
    {
        foreach (var (scale, dx) in new[] { (1.0, 0.0), (0.97, 0.015) })
        {
            var path = Path.Combine(Fixtures.TempDir(), No + ".pdf");
            System.IO.File.WriteAllBytes(path, Pdf(Good, scale, dx));
            var sheet = PdfDrawingReader.Read(path, Profile).Sheets.Single();
            Assert.Null(sheet.Note);
            foreach (var kv in Good) Assert.Equal(kv.Value, sheet.TitleBlock!.Props[kv.Key]);
            Assert.Equal("", sheet.TitleBlock!.Props["REV1"]);
            Assert.Contains(sheet.StampPaths, p => p.Contains("30 WIP"));
            Assert.Contains(No + ".DWG", sheet.StampPaths);
        }
    }

    [Fact]
    public void A_PDF_that_is_not_a_drawing_or_not_a_PDF_says_so()
    {
        var dir = Fixtures.TempDir();
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        b.AddPage(600, 800).AddText("A letter about the project, with enough text to read.", 10, new(50, 700), font);
        System.IO.File.WriteAllBytes(Path.Combine(dir, "a.pdf"), b.Build());
        Assert.Contains("title block was not found", PdfDrawingReader.Read(Path.Combine(dir, "a.pdf"), Profile).Sheets.Single().Note);
        System.IO.File.WriteAllText(Path.Combine(dir, "b.pdf"), "not a pdf");
        Assert.Contains("could not be opened", PdfDrawingReader.Read(Path.Combine(dir, "b.pdf"), Profile).Error);
    }

    [Fact]
    public void A_difference_between_DWG_and_PDF_is_one_finding_that_says_which_is_right()
    {
        var d = One(Run(Midp("AB"), [], File(No, false, new() { ["NR1"] = "AB", ["REV1"] = "AB", ["DAY1"] = "20/12/2026", ["DESCR1"] = "X", ["DWR1"] = "A", ["CHK1"] = "B", ["APP1"] = "C" }), File(No, true)));
        var m = d.Findings.Single(f => f.Topic == DrawingTopic.Mismatch);
        Assert.Equal(("AB", "AA", "AB"), (m.Found, m.FoundInPdf, m.Expected));
        Assert.False(m.ForReview);
        Assert.Contains("The DWG is right, so please replot the PDF.", d.Comment);
        Assert.DoesNotContain(d.Findings, f => f.Topic == DrawingTopic.Revision && f.Label == "revision");
    }

    [Fact]
    public void Stage_wording_scale_and_xrefs_are_to_check_not_wrong_and_the_plot_stamp_is_not_checked()
    {
        var dwg = File(No, false, new() { ["PURPOSEOFISSUE"] = "DETAILED DESIGN CONTROL POINT 3" }, f =>
        {
            f.Sheets[0].Viewports.AddRange([new() { Area = 100, Scales = [500] }, new() { Area = 5, Scales = [1000] }]);
            f.Xrefs.AddRange([new() { Name = "BASE-01", Found = false }, new() { Name = "BASE-02", Found = true }]);
        });
        var pdf = File(No, true, new() { ["PURPOSEOFISSUE"] = "DETAILED DESIGN CONTROL POINT 3" }, f => f.Sheets[0].StampPaths.Add(@"C:\Users\somebody\DC\Project\30 WIP\Sheets"));
        var d = One(Run(Midp(), [], dwg, pdf));
        Assert.Equal(0, d.Wrong);
        // The plot stamp under the frame (a local path from a WIP folder here) is not a finding (Ghazaly, 2026-12-29).
        Assert.Equal(new[] { DrawingTopic.Stage, DrawingTopic.ViewportScale, DrawingTopic.Xrefs }, d.Findings.Select(f => f.Topic));
        Assert.DoesNotContain("plot stamp", d.Comment, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DrawingCheck.Extras, x => x.Name.Contains("stamp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("1:500", d.Comment);
        Assert.Contains("BASE-01", d.Comment);
        Assert.DoesNotContain("somebody", d.Comment + string.Concat(d.Findings.Select(f => f.Problem)));
        Assert.Contains("check", d.Comment);

        // Each extra switches off on its own.
        Assert.Equal(new[] { DrawingTopic.Stage }, One(Run(Midp(), ["scale", "xrefs"], dwg, pdf)).Findings.Select(f => f.Topic));
    }

    [Fact]
    public void A_wrong_control_point_fails()
    {
        var f = One(Run(Midp(), ["pairs"], File(No, true, new() { ["PURPOSEOFISSUE"] = "DETAIL DESIGN CONTROL POINT 2" }))).Findings.Single();
        Assert.Equal((DrawingTopic.Stage, false), (f.Topic, f.ForReview));
    }

    [Fact]
    public void Missing_pairs_names_and_register_rows_are_reported()
    {
        var r = Run(Midp(), [], File(No + "_final", false), File("P2426-ZIA-EUT-DG-77777", true, new() { ["DRAWINGNUMBER"] = "P2426-ZIA-EUT-DG-77777-3" }));
        var d = One(r);
        Assert.Contains(d.Findings, f => f.Topic == DrawingTopic.FileName && f.Expected == No);
        Assert.Contains(d.Findings, f => f.Topic == DrawingTopic.MissingFile && f.Label == "PDF");
        Assert.Contains(r.Drawings.Single(x => x.Number.EndsWith("77777")).Findings, f => f.Topic == DrawingTopic.NotInRegister);
        // Same package and document type only: not the other package, not the model.
        Assert.Equal("P2426-ZIA-EUT-DG-49101", r.Drawings.Single(x => x.OnlyInRegister).Number);

        var off = Run(Midp(), ["pairs", "filename", "register"], File(No + "_final", false));
        Assert.Empty(One(off).Findings);
        Assert.Single(off.Drawings);
    }

    [Fact]
    public void A_title_block_copied_from_another_drawing_is_compared_with_its_own_row()
    {
        var d = One(Run(Midp(), ["pairs"], File(No, true, new() { ["DRAWINGNUMBER"] = "P2426-ZIA-EUT-DG-49101-3", ["SH_TITLE2"] = "SECOND SHEET" })));
        Assert.Equal(No + "-3", d.Findings.Single(f => f.Topic == DrawingTopic.Number).Expected);
        Assert.Contains(d.Findings, f => f.Topic == DrawingTopic.Title);
    }

    [Fact]
    public void Layers_come_from_the_DWG_and_xref_files_are_skipped()
    {
        var dwg = File(No, false, more: f => { foreach (var n in new[] { "0", "WALL_X", "MY LAYER", "QQ-ROAD" }) f.Layers.Add(new SnapshotElement { Id = n, Kind = "Layer", Name = n }); });
        var r = Run(Midp(), [], dwg, File(No, true), new DrawingFile { Path = "C:\\Issue\\base plan.dwg" });
        var f = One(r).Findings.Single();
        Assert.Equal(DrawingTopic.Layers, f.Topic);
        Assert.Equal(3, f.Items!.Count);
        Assert.Contains("base plan.dwg", r.Skipped.Single());
        Assert.Contains("three", One(r).Comment, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Several_sheets_in_one_DWG_pair_with_their_own_PDFs()
    {
        var dwg = File("SHEET SET", false);
        var second = File("x", false, new() { ["DRAWINGNUMBER"] = "P2426-ZIA-EUT-DG-49101-3", ["SH_TITLE2"] = "SECOND SHEET" }).Sheets[0];
        dwg.Sheets.Add(second);
        var r = Run(Midp(), [], dwg, File(No, true), File("P2426-ZIA-EUT-DG-49101", true, new() { ["DRAWINGNUMBER"] = "P2426-ZIA-EUT-DG-49101-3", ["SH_TITLE2"] = "SECOND SHEET" }));
        Assert.Equal(2, r.Drawings.Count);
        Assert.All(r.Drawings, d => Assert.Empty(d.Findings));
    }

    [Fact]
    public void The_comment_reads_like_a_person_most_important_first()
    {
        var bad = new Dictionary<string, string> { ["NR1"] = "AC", ["REV0"] = "AC", ["SH_SUITABILITY"] = "ISSUED FOR CONSTRUCTION", ["CHECKED"] = "", ["CHK_DT"] = "", ["SH_TITLE2"] = "STREET LIGHTING LAYOUT WITH A VERY LONG SECOND LINE" };
        var c = One(Run(Midp(), [], File(No, false, bad), File(No, true, bad))).Comment;
        Assert.DoesNotContain("HSR-TB", c);
        Assert.DoesNotContain("NR1", c);
        Assert.DoesNotContain("SH_", c);
        Assert.True(c.IndexOf("AC", StringComparison.Ordinal) < c.IndexOf("checked by", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("title block and revision table", c);
        Assert.Contains("checked by name and checked date", c, StringComparison.OrdinalIgnoreCase);
        // The same drawing always gives the same text; the register is named once as the reason.
        Assert.Equal(c, One(Run(Midp(), [], File(No, false, bad), File(No, true, bad))).Comment);
        Assert.True(c.Length < 900, c);

        // Different drawings do not all open with the same words.
        var openings = Enumerable.Range(0, 12).Select(i => DrawingComment.Write(new DrawingResult { Number = "D-" + i, PdfPath = "x", Findings = [new() { Topic = DrawingTopic.Revision, Label = "revision", Found = "AA", Expected = "AB" }] }, "MIDP")).Distinct().Count();
        Assert.True(openings >= 3);
    }

    [Fact]
    public void Template_placeholders_are_never_a_revision_and_count_as_not_filled_in()
    {
        // The template's spare row, should it ever be visible: AA stays the latest revision.
        var row = new Dictionary<string, string> { ["REV5"] = "XX", ["DAY5"] = "DD/MM/YYYY", ["DESCR5"] = "ISSUED FOR REVIEW", ["DWR5"] = "XXX", ["CHK5"] = "XXX", ["APP5"] = "XXX" };
        foreach (var i in new[] { 1, 2, 3, 4 }) foreach (var c in new[] { "REV", "DAY", "DESCR", "DWR", "CHK", "APP" }) row[c + i] = "";
        Assert.Empty(One(Run(Midp(), ["pairs"], File(No, false, row))).Findings);

        // A blank cell in the real AA row is no longer hidden by it, and a visible XXX is not a name.
        row["CHK0"] = ""; row["DRAWN"] = "XXX";
        var d = One(Run(Midp(), ["pairs"], File(No, false, row)));
        Assert.Equal(new[] { (DrawingTopic.RevisionRow, "checked by"), (DrawingTopic.SignOff, "drawn by name") }, d.Findings.Select(f => (f.Topic, f.Label)));
        Assert.DoesNotContain("XX", d.Comment);
    }

    [Fact]
    public void Only_layers_with_elements_on_the_drawing_count()
    {
        var dwg = File(No, false, more: f =>
        {
            foreach (var (n, on) in new[] { ("0", "true"), ("BAD_USED", "true"), ("BAD_UNUSED", "false"), ("C-ROAD-MASS-VIEW-GRID-MAJR", "false") })
            {
                var e = new SnapshotElement { Id = n, Kind = "Layer", Name = n };
                e.Props["OnDrawing"] = on;
                f.Layers.Add(e);
            }
        });
        var d = One(Run(Midp(), ["pairs"], dwg));
        Assert.Equal(new[] { "BAD_USED" }, d.Findings.Single().Items);
        Assert.DoesNotContain("Civil", d.Comment + d.Findings.Single().Problem);
    }

    [Fact]
    public void Xrefs_are_looked_for_by_path_and_in_the_drawing_folder()
    {
        var dir = Fixtures.TempDir();
        Directory.CreateDirectory(Path.Combine(dir, "sheets")); Directory.CreateDirectory(Path.Combine(dir, "xref"));
        System.IO.File.WriteAllText(Path.Combine(dir, "xref", "a.dwg"), ""); System.IO.File.WriteAllText(Path.Combine(dir, "sheets", "b.dwg"), "");
        var sheet = Path.Combine(dir, "sheets", "s.dwg");
        Assert.True(DrawingXref.Exists(sheet, @"..\xref\a.dwg"));
        Assert.True(DrawingXref.Exists(sheet, @"D:\Old\b.dwg"));
        Assert.False(DrawingXref.Exists(sheet, @"..\xref\gone.dwg"));
        Assert.False(DrawingXref.Exists(sheet, ""));
    }

    [Fact]
    public void The_findings_file_is_plain_JSON()
    {
        var json = JsonNode.Parse(Run(Midp(), [], File(No, true)).ToJson())!;
        Assert.Equal("bimcheck.drawings/1", json["schema"]!.ToString());
        Assert.Equal("missingFile", json["drawings"]![0]!["findings"]![0]!["topic"]!.ToString());
    }

    /// <summary>A sheet like the real plots: labels and values at the places in the profile, optionally scaled and moved.</summary>
    private static byte[] Pdf(Dictionary<string, string> values, double scale, double dx)
    {
        const double W = 2384, H = 1684;
        var layout = (JsonObject)Profile.Get("$profile.titleBlock.pdf")!;
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        var page = b.AddPage(W, H);
        void Put(string text, double x, double y) { if (text.Length > 0) page.AddText(text, 8, new((x * scale + dx) * W, (1 - (y * scale + dx)) * H), font); }
        double N(JsonNode? n) => (double)n!;
        foreach (var kv in (JsonObject)layout["labels"]!) Put(kv.Key, N(kv.Value![0]), N(kv.Value![1]));
        foreach (var kv in (JsonObject)layout["boxes"]!)
        {
            var a = kv.Value!;
            if (kv.Key == "SH_TITLE*") { Put(values["SH_TITLE1"], 0.8641, 0.9002); Put(values["SH_TITLE2"], 0.8641, 0.9080); }
            else if (kv.Key.EndsWith("_DT")) { Put("DATE", N(a[0]) + 0.0015, N(a[3]) - 0.004); Put(values[kv.Key], N(a[0]) + 0.0147, N(a[3]) - 0.004); }
            else if (kv.Key == "PACKAGENUMBER") Put(values[kv.Key], 0.8925, 0.9893);
            else Put(values[kv.Key], N(a[0]) + 0.0018, (N(a[1]) + N(a[3])) / 2);
        }
        var t = (JsonObject)layout["revisionTable"]!;
        foreach (var kv in (JsonObject)t["columns"]!) Put(values[kv.Key + "0"], N(kv.Value![0]) + 0.002, 0.8975);
        Put(No + ".DWG", 0.032, 0.989);
        Put(@"C:\Users\somebody\DC\Project\30 WIP\Sheets", 0.032, 0.996);
        return b.Build();
    }
}
