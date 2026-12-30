using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Test version 10.8: no false title block findings, and a folder check that does not stop on a held file.</summary>
public class TitleBlockFieldTests
{
    private const string Path55119 = @"C:\Issue\P2426-1A1-EBH-DG-55119.dwg", Layout55119 = "P2426-1A1-EBH-DG-55119-2";

    private static (string, bool) Read(string code, string saved = "old", string layout = Layout55119)
    {
        var r = FieldText.Resolve(code, saved, layout, Path55119);
        return (r.Text, r.Sure);
    }

    // The codes, layout name and saved texts below are what the real file P2426-1A1-EBH-DG-55119.dwg holds.
    [Fact]
    public void The_layout_name_field_of_a_copied_sheet_gives_its_own_number() =>
        Assert.Equal((Layout55119, true), Read(FieldText.Expand(@"%<\_FldIdx 0>%", [@"\AcVar ctab \f ""%tc1"""]), "P2426-1A1-EBH-DG-55118-2"));

    [Fact]
    public void The_neighbour_sheet_sums_work_as_in_AutoCAD()
    {
        // Saved in the file while its layout was ...55118-2: 55119 for the next sheet and 55117 for the one before.
        const string next = @"%<\AcDiesel $(substr,$(getvar,ctab),1,20)$(+,$(substr,$(getvar,ctab),21),1)>%", before = @"%<\AcDiesel $(substr,$(getvar,ctab),1,20)$(-,$(substr,$(getvar,ctab),21),1)>%";
        Assert.Equal(("P2426-1A1-EBH-DG-55119", true), Read(next, layout: "P2426-1A1-EBH-DG-55118-2"));
        Assert.Equal(("P2426-1A1-EBH-DG-55117", true), Read(before, layout: "P2426-1A1-EBH-DG-55118-2"));
    }

    [Fact]
    public void Text_beside_the_field_and_file_name_fields_are_read()
    {
        Assert.Equal(("P2426-1B1-EUT-DG-42151-3", true), Read(@"%<\AcVar ctab>%-3", "P2426-1B1-EUT-DG-42160-3", "P2426-1B1-EUT-DG-42151"));
        Assert.Equal(("P2426-1A1-EBH-DG-55119-3", true), Read(@"%<\AcVar Filename \f ""%fn2"">%-3"));
        Assert.Equal(("P2426-1A1-EBH-DG-55119.DWG", true), Read(@"%<\AcVar Filename \f ""%tc1%fn6"">%"));
        Assert.Equal((@"C:\Issue", true), Read(@"%<\AcVar Filename \f ""%fn1"">%"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("plain text")]
    [InlineData(@"%<\AcSm Sheet.Number>%-3")]
    [InlineData(@"%<\AcVar Date \f ""d/M/yyyy"">%")]
    [InlineData(@"%<\AcVar ctab \f ""%bl2"">%")]
    [InlineData(@"%<\AcVar ctab>%-%<\AcVar Author>%")]
    [InlineData(@"%<\AcDiesel $(edtime,0,YYYY)>%")]
    [InlineData(@"%<\AcDiesel $(getvar,ctab>%")]
    [InlineData(@"%<\AcVar ctab")]
    public void A_field_it_does_not_know_keeps_the_saved_text_and_is_not_sure(string? code) => Assert.Equal(("old", false), Read(code!));

    [Fact]
    public void A_field_on_an_object_is_asked_for_by_its_place()
    {
        const string code = @"%<\AcVar ctab>% 1:%<\AcObjProp.16.2 Object(%<\_ObjId 12>%).Scale \f ""%lu2"">%";
        var r = FieldText.Resolve(code, "old", "L", Path55119, (i, c) => i == 1 && c.StartsWith(@"\AcObjProp") ? "500" : null);
        Assert.Equal(("L 1:500", true), (r.Text, r.Sure));
        Assert.False(FieldText.Resolve(code, "old", "L", Path55119, (_, _) => "####").Sure);
    }

    // ---------------- which title block ----------------

    private static SnapshotElement Block(string? number)
    {
        var e = new SnapshotElement { Kind = "TitleBlock" };
        e.Props[number is null ? "ESCALA" : "DRAWINGNUMBER"] = number ?? "1:1000";
        return e;
    }

    [Fact]
    public void With_several_title_blocks_the_sheets_own_is_taken()
    {
        const string sheet = "P2426-1B1-EUT-DG-42151";
        var other = Block("P2426-1B1-EUT-DG-42160-3"); var own = Block(sheet + "-3"); var third = Block("P2426-1B1-EUT-DG-42161-3");
        Assert.Same(own, TitleBlockPick.Choose([Block(null), other, own], "Layout1", sheet));
        Assert.Same(own, TitleBlockPick.Choose([other, own], sheet, "sheet set"));
        Assert.Null(own.Unsure);
        Assert.Null(TitleBlockPick.Choose([Block(null)], sheet, sheet));
        Assert.Null(TitleBlockPick.Choose([other], sheet, sheet)!.Unsure); // the only one there is
        Assert.NotNull(TitleBlockPick.Choose([other, third], sheet, sheet)!.Unsure);
    }

    // ---------------- the drawing check ----------------

    private const string No = "P2426-1B1-EUT-DG-42151";
    private static readonly string Dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");

    private static DrawingFile File_(bool pdf, Dictionary<string, string> change, Dictionary<string, string>? unsure = null)
    {
        var tb = new SnapshotElement { Id = "1", Kind = "TitleBlock", Unsure = unsure };
        foreach (var kv in new Dictionary<string, string>
        {
            ["Container"] = No, ["DRAWINGNUMBER"] = No + "-3", ["SH_TITLE1"] = "SECTION 1B1", ["SH_TITLE2"] = "NETWORK LAYOUT", ["SHEETNUMBER"] = "01 OF 39", ["DRAWINGSCALE"] = "1:1000", ["CUSTOM1"] = "A1",
            ["PURPOSEOFISSUE"] = "DETAIL DESIGN CONTROL POINT 3", ["NR1"] = "AA", ["PACKAGENUMBER"] = "PKG. B1_SB1_UTI_002",
            ["DRAWN"] = "A. ONE", ["DRN_DT"] = "18/12/2026", ["CHECKED"] = "B. TWO", ["CHK_DT"] = "18/12/2026", ["APPROVED"] = "C. THREE", ["APRV_DT"] = "18/12/2026",
            ["REV0"] = "AA", ["DAY0"] = "18/12/2026", ["DESCR0"] = "ISSUED FOR REVIEW", ["DWR0"] = "AON", ["CHK0"] = "BTW", ["APP0"] = "CTH",
        }) tb.Props[kv.Key] = kv.Value;
        // As the readers give it: the DWG has the two attributes, the PDF one box.
        if (pdf) tb.Props["SH_SUITABILITY"] = "ISSUED FOR REVIEW"; else { tb.Props["SH_SUITABILITY1"] = "ISSUED FOR REVIEW"; tb.Props["SH_SUITABILITY2"] = ""; }
        foreach (var kv in change) tb.Props[kv.Key] = kv.Value;
        return new DrawingFile { Path = $"C:\\Issue\\{No}.{(pdf ? "pdf" : "dwg")}", IsPdf = pdf, Sheets = [new DrawingSheet { Name = No, TitleBlock = tb }] };
    }

    private static DrawingResult Check(params DrawingFile[] files) =>
        new DrawingCheck(RuleSetLoader.Load(RuleSetLoader.FindTool(Dir, "titleblocks")!), null, ProjectProfile.Load(Path.Combine(Dir, "hsr.project-profile.json")), DocumentRegister.FromCsv(
            "Number,Description,WBS 3 - Package,Document Status Name,Current Design Stage,Current Design Stage Name,Document to be Issued Revision\n" +
            $"{No},SECTION 1B1_NETWORK LAYOUT,B1_SB1_UTI_002,Issued for Review,DCP3,DETAIL DESIGN CONTROL POINT 3,AA\n", "midp.csv"), ["register"]).Run(files).Drawings.Single();

    private static Dictionary<string, string> With(string tag, string value) => new() { [tag] = value };

    [Fact]
    public void Both_status_attributes_are_read()
    {
        Assert.Empty(Check(File_(false, []), File_(true, [])).Findings);
        Assert.Empty(Check(File_(false, new() { ["SH_SUITABILITY1"] = "", ["SH_SUITABILITY2"] = "ISSUED FOR REVIEW" }), File_(true, [])).Findings);
        Assert.Empty(Check(File_(false, new() { ["SH_SUITABILITY1"] = "ISSUED FOR", ["SH_SUITABILITY2"] = "REVIEW" }), File_(true, [])).Findings);
        // A really wrong or empty status is still found.
        var wrong = Check(File_(false, With("SH_SUITABILITY1", "ISSUED FOR CONSTRUCTION")), File_(true, With("SH_SUITABILITY", "ISSUED FOR CONSTRUCTION"))).Findings.Single();
        Assert.Equal((DrawingTopic.Status, false, "DWG and PDF"), (wrong.Topic, wrong.ForReview, wrong.Source));
        var empty = Check(File_(false, With("SH_SUITABILITY1", "")), File_(true, With("SH_SUITABILITY", ""))).Findings.Single();
        Assert.Equal((DrawingTopic.Status, false), (empty.Topic, empty.ForReview));
    }

    [Fact]
    public void An_old_field_value_against_a_right_PDF_is_to_check()
    {
        var unsure = With("DRAWINGNUMBER", "it is a field");
        var d = Check(File_(false, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3"), unsure), File_(true, []));
        var f = d.Findings.Single();
        Assert.Equal((DrawingTopic.Mismatch, true, 0), (f.Topic, f.ForReview, d.Wrong));
        Assert.Contains("it is a field", f.Problem);
        Assert.Contains("open DWG", d.Comment);
        // The same without a PDF.
        f = Check(File_(false, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3"), unsure)).Findings.Single(x => x.Topic == DrawingTopic.Number);
        Assert.True(f.ForReview);
        Assert.Contains("it is a field", f.Problem);
    }

    [Fact]
    public void What_is_proven_stays_to_fix()
    {
        // Typed text in the DWG against the MIDP.
        Assert.False(Check(File_(false, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3")), File_(true, [])).Findings.Single().ForReview);
        // The PDF itself is wrong, whatever the DWG says.
        var unsure = With("DRAWINGNUMBER", "it is a field");
        Assert.False(Check(File_(false, [], unsure), File_(true, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3"))).Findings.Single().ForReview);
        Assert.False(Check(File_(false, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3"), unsure), File_(true, With("DRAWINGNUMBER", "P2426-1B1-EUT-DG-42160-3"))).Findings.Single().ForReview);
        // No finding at all when a field that could not be updated agrees with the PDF and the MIDP.
        Assert.Empty(Check(File_(false, [], unsure), File_(true, [])).Findings);
    }

    [Fact]
    public void Empty_in_the_DWG_but_printed_on_the_PDF_is_to_check()
    {
        var f = Check(File_(false, With("SH_SUITABILITY1", "")), File_(true, [])).Findings.Single();
        Assert.Equal((DrawingTopic.Mismatch, true), (f.Topic, f.ForReview));
    }

    // ---------------- a file held by another program ----------------

    /// <summary>A folder with something in it, in the place of the file: it cannot be replaced until it is gone, like a file OneDrive holds.</summary>
    private static string Hold(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "x"), "");
        return path;
    }

    [Fact]
    public async Task A_file_held_for_a_moment_is_written_after_it_is_free()
    {
        var path = Hold(Path.Combine(Fixtures.TempDir(), "review.json"));
        var free = Task.Run(async () => { await Task.Delay(400); Directory.Delete(path, true); });
        Assert.Null(SafeFile.TryWrite(path, [65]));
        await free;
        Assert.Equal("A", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Null(SafeFile.TryWrite(path, [66]));
        Assert.Equal("B", File.ReadAllText(path));
    }

    [Fact]
    public void A_file_held_all_the_time_keeps_the_new_content_beside_it()
    {
        var path = Hold(Path.Combine(Fixtures.TempDir(), "review.json"));
        Assert.NotNull(SafeFile.TryWrite(path, [65], 0.2));
        Assert.Equal("A", SafeFile.Read(path, s => s));
        Directory.Delete(path, true);
        File.WriteAllText(path, "old");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal("A", SafeFile.Read(path, s => s));
        Assert.Equal("old", SafeFile.Read(path, s => s == "A" ? throw new FormatException("half a file") : s));
    }

    [Fact]
    public void The_folder_check_goes_on_when_its_files_are_held()
    {
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review")).FullName;
        var files = new[] { "P2426-1B1-EUT-DD-08051.dwg", "P2426-1B1-ECH-DD-08001.dwg" }.Select(n => Path.Combine(folder, n)).ToList();
        foreach (var f in files) File.WriteAllText(f, "x");
        var midp = SplashScreenTests.Midp(root);
        var run = FolderReview.Start(Path.Combine(root, "runs"), folder, files.Select(f => (f, false)), midp);
        Hold(Path.Combine(run.Folder, FolderReview.StateFile));
        Hold(Path.Combine(run.Folder, "P2426-1B1-EUT-DD-08051 - findings.xlsx"));
        var log = new List<string>();
        run.CheckAll(ModelCheckSet.Load(Dir, midp), (p, _) =>
        {
            var m = SplashScreenTests.Model(_ => { });
            m.FileName = Path.GetFileNameWithoutExtension(p);
            return m;
        }, _ => throw new InvalidOperationException(), () => false, (_, _, _, _) => { }, log: log.Add);
        Assert.All(run.Files, f => Assert.Equal((ReviewFile.Done, null), (f.State, f.Error)));
        Assert.Contains(log, l => l.Contains("review.json"));
        Assert.Contains(run.Entries, e => e.Excel == "P2426-1B1-EUT-DD-08051 - findings (2).xlsx");
        Assert.All(run.Entries, e => Assert.True(File.Exists(Path.Combine(run.Folder, e.Excel!))));
        Assert.All(FolderReview.Open(run.Folder)!.Files, f => Assert.Equal(ReviewFile.Done, f.State)); // from the copy beside it
    }

    [Fact]
    public void After_an_error_of_our_own_the_file_is_tried_again()
    {
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review")).FullName;
        var file = Path.Combine(folder, "P2426-1B1-EUT-DD-08051.dwg");
        File.WriteAllText(file, "x");
        var midp = SplashScreenTests.Midp(root);
        var run = FolderReview.Start(Path.Combine(root, "runs"), folder, [(file, false)], midp);
        Assert.ThrowsAny<Exception>(() => run.CheckAll(ModelCheckSet.Load(Dir, midp), (_, _) => throw new IOException("one"), _ => null!, () => false, (_, _, _, _) => { }, log: _ => throw new InvalidOperationException("two")));
        var again = FolderReview.Open(run.Folder)!;
        again.Continue([(file, false)]);
        Assert.Equal(ReviewFile.Waiting, again.Files.Single().State);
    }
}
