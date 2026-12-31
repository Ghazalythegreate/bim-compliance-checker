using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Review;

namespace BimChecker.Tests;

/// <summary>
/// Test version 10.10: the memory of the reviews (what became of the comments that were copied), the finding "not found
/// in the MIDP", the status of every sheet, and the one Excel for all files.
/// </summary>
public class CommentHistoryTests
{
    private const string M1 = "P2426-1B1-ECH-DD-08001", Sheet = "P2426-1B1-EUT-DG-49100";
    private static string Rules => Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");

    private static (string Folder, string Runs, string Midp) Setup(string name = "Review 12", string? root = null)
    {
        root ??= Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        foreach (var n in new[] { M1 + ".dwg", Sheet + ".dwg", Sheet + ".pdf" }) File.WriteAllText(Path.Combine(folder, n), n);
        return (folder, Path.Combine(root, "runs"), SplashScreenTests.Midp(root));
    }

    private static List<(string, bool)> Files(string folder)
    {
        var profile = ModelCheckSet.Load(Rules, null).Profile;
        return FolderReview.Find(folder, false, [".dwg", ".pdf"]).Select(f => (f, FolderReview.LooksLikeDrawing(f, profile))).ToList();
    }

    private static ModelSnapshot Model(string path, string revision = "01")
    {
        var m = SplashScreenTests.Model(p => { p["REVISION"] = revision; p["REV1"] = revision; });
        m.FileName = Path.GetFileNameWithoutExtension(path);
        return m;
    }

    /// <summary>A drawing whose number is in the MIDP or not, with a sign-off name filled in or not.</summary>
    private static DrawingFile Read(string path, string number = Sheet + "-3", string checkedBy = "")
    {
        var tb = new SnapshotElement { Id = "1", Kind = "TitleBlock" };
        tb.Props["Container"] = "S"; tb.Props["DRAWINGNUMBER"] = number; tb.Props["NR1"] = "AA"; tb.Props["CHECKED"] = checkedBy; tb.Props["DRAWINGSCALE"] = "";
        return new DrawingFile { Path = path, IsPdf = path.EndsWith(".pdf"), Sheets = [new DrawingSheet { Name = "S", TitleBlock = tb }] };
    }

    private static FolderReview Run(string runs, string folder, string? midp, Func<string, ModelSnapshot>? model = null, Func<string, DrawingFile>? drawing = null, List<string>? log = null)
    {
        var run = FolderReview.Start(runs, folder, Files(folder), midp, "hsr");
        run.CompareExports = false;
        run.CheckAll(ModelCheckSet.Load(Rules, midp, "hsr"), (p, tell) => (model ?? (x => Model(x)))(p), drawing ?? (p => Read(p)), () => false, (_, _, _, _) => { }, log: log is null ? null : log.Add);
        return run;
    }

    /// <summary>The person ticks every finding of every file and copies the comments.</summary>
    private static void CopyAll(FolderReview run, Func<ReviewLine, bool>? which = null)
    {
        foreach (var e in run.Entries)
        {
            foreach (var l in e.Lines) l.Ticked = l.Finding && (which?.Invoke(l) ?? true);
            if (e.Ticked > 0) e.MarkCopied(e.Comment());
        }
        run.Write();
    }

    private static void Older(FolderReview run, int days, string? version = null)
    {
        run.StartedAt = run.StartedAt.AddDays(-days);
        foreach (var e in run.Entries.Where(e => e.CopiedAt is not null)) e.CopiedAt = e.CopiedAt!.Value.AddDays(-days);
        if (version is not null) run.CheckerVersion = version;
        run.Write();
    }

    // ---------------- the finding "not found in the MIDP" ----------------

    [Fact]
    public void A_drawing_that_is_not_in_the_MIDP_says_so_first_with_the_number_and_the_file()
    {
        var (folder, runs, midp) = Setup();
        var run = Run(runs, folder, midp, drawing: p => Read(p, "P2426-1B1-EUT-DG-99999-3"));
        var d = run.Entries.Single(e => e.Drawing);
        var first = d.Lines.First(l => l.Finding);
        Assert.StartsWith("Drawing not found in the MIDP: ", first.Text);
        Assert.Contains("is not in " + Path.GetFileName(midp), first.Text);
        Assert.Contains("The title, status, stage, revision and package were not checked, because the drawing is not in the MIDP.", first.Text);
        // Nothing that needs the MIDP row is said as a finding of its own, and the note names what was left out.
        Assert.DoesNotContain(d.Lines, l => l.Text.Contains("doesn't match the MIDP"));
        Assert.Contains(d.Notes, n => n.StartsWith("Not checked, drawing is not in the MIDP: "));
        Assert.Equal("Drawing: not in the register", LineKeys.Of("Drawing", first.Text, out bool known));
        Assert.True(known);
        // The Excel says it in the same words.
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, d.Excel!));
        var cells = book.Worksheet("Drawings").RangeUsed()!.Rows().Select(r => string.Join("|", r.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(cells, t => t.Contains("Drawing not found in the MIDP: "));
        Assert.Contains(cells, t => t.Contains("Not checked, drawing is not in the MIDP: "));
    }

    [Fact]
    public void A_model_that_is_not_in_the_MIDP_says_so_in_the_same_words()
    {
        var (folder, runs, midp) = Setup();
        File.WriteAllText(Path.Combine(folder, "P2426-1B1-EUT-DD-99999.dwg"), "x");
        var run = Run(runs, folder, midp);
        var e = run.Entries.Single(x => x.Name.EndsWith("99999"));
        var line = e.Lines.First(l => l.Part == "Splash screen" && l.Finding);
        Assert.StartsWith("Model not found in the MIDP: ", line.Text);
        Assert.Contains("The splash screen values that come from it were not checked.", line.Text);
        Assert.Equal("Splash screen: not in the register", LineKeys.Of("Splash screen", line.Text));
    }

    // ---------------- the memory ----------------

    [Fact]
    public void Every_line_the_checker_writes_has_a_key_it_knows()
    {
        var (folder, runs, midp) = Setup();
        var run = Run(runs, folder, midp, p => Model(p, "07"), p => Read(p, "P2426-1B1-EUT-DG-99999-3"));
        var run2 = Run(runs, folder, midp);
        foreach (var l in run.Entries.Concat(run2.Entries).SelectMany(e => e.Lines).Where(l => l.Finding))
        {
            LineKeys.Of(l.Part, l.Text, out bool known);
            Assert.True(known, $"{l.Part}: {l.Text}");
        }
    }

    [Fact]
    public void A_document_that_comes_back_shows_what_became_of_each_copied_comment()
    {
        var (folder, runs, midp) = Setup();
        // First review: the sign-off name is empty and the model's revision is wrong. Everything is copied but one line.
        var first = Run(runs, folder, midp, p => Model(p, "07"));
        var d1 = first.Entries.Single(e => e.Drawing);
        var signOff = d1.Lines.Single(l => l.Text.Contains("not filled in yet in the title block") || l.Text.StartsWith("Please fill in"));
        var leftOut = d1.Lines.First(l => l.Finding && l != signOff);
        CopyAll(first, l => l != leftOut);
        Assert.All(first.Entries, e => Assert.Null(e.Earlier));
        Older(first, 10);

        // It comes back in another folder, under another revision ending: the name is filled in, the revision is still wrong.
        var (folder2, _, _) = Setup("Review 13", Path.GetDirectoryName(runs));
        var log = new List<string>();
        var second = Run(runs, folder2, midp, p => Model(p, "08"), p => Read(p, checkedBy: "AB"), log);

        var d2 = second.Entries.Single(e => e.Drawing);
        Assert.NotNull(d2.Earlier);
        Assert.Equal(first.CheckerVersion, d2.Earlier!.Version);
        Assert.Equal(Path.GetFileName(first.Folder), d2.Earlier.Run);
        var gone = d2.Earlier.Lines.Single(l => l.Text == signOff.Text);
        Assert.Equal(CommentHistory.Fixed, gone.Status);
        Assert.All(d2.Earlier.Lines.Where(l => l != gone), l => Assert.Equal(CommentHistory.Open, l.Status));
        // What was seen then and not copied is not followed: it is not "new" either.
        Assert.Equal(CommentHistory.NotSent, d2.Lines.Single(l => l.Text == leftOut.Text).Since);
        Assert.DoesNotContain(d2.Earlier.Lines, l => l.Text == leftOut.Text);
        Assert.All(d2.Lines.Where(l => l.Finding && l.Text != leftOut.Text), l => Assert.Equal(CommentHistory.Open, l.Since));

        var m2 = second.Entries.Single(e => !e.Drawing);
        // The revision finding reads differently now (08, not 07): changed, still wrong, with the earlier words kept.
        var changed = m2.Lines.Single(l => l.Since == CommentHistory.Changed);
        Assert.Equal("Splash screen", changed.Part);
        Assert.NotNull(changed.Before);
        Assert.NotEqual(changed.Text, changed.Before);
        Assert.Contains(log, t => t.StartsWith($"Comment history | {Sheet}") && t.Contains("1 fixed"));
        Assert.Contains("2 of 2 documents have copied comments from an earlier review", string.Join("\n", log));

        // The Excel for all files shows it, with the date and the version of the earlier review.
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(second.Folder, second.AllExcel!));
        var rows = book.Worksheet("Earlier comments").RangeUsed()!.Rows().Select(r => string.Join("|", r.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(rows, t => t.StartsWith($"{Sheet}|Drawing|{d2.Earlier.At:yyyy-MM-dd HH:mm}|{first.CheckerVersion}|Drawing|{signOff.Text}|Fixed"));
        Assert.Contains(rows, t => t.Contains("|Changed, still wrong|"));
        var files = book.Worksheet("Files").RangeUsed()!.Rows().Select(r => string.Join("|", r.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(files, t => t.StartsWith(Sheet + "|Drawing|DWG + PDF|Checked|") && t.Contains($"{d2.Earlier.At:yyyy-MM-dd}, version {first.CheckerVersion}") && t.Contains("1 fixed"));
    }

    [Fact]
    public void A_comment_whose_check_could_not_run_is_never_called_fixed()
    {
        var (folder, runs, midp) = Setup();
        var first = Run(runs, folder, midp, p => Model(p, "07"));
        CopyAll(first);
        Older(first, 5);
        // The same files again, this time without the MIDP: the comparisons with the MIDP cannot run.
        var second = Run(runs, folder, null, p => Model(p, "07"));
        var all = second.Entries.Where(e => e.Earlier is not null).SelectMany(e => e.Earlier!.Lines).ToList();
        Assert.NotEmpty(all);
        var could = all.Where(l => l.Status == CommentHistory.CouldNotCheck).ToList();
        Assert.NotEmpty(could);
        Assert.All(could, l => Assert.False(string.IsNullOrWhiteSpace(l.Note)));
        // The revision of the splash screen was compared with the MIDP: it is one of them, not "fixed".
        var m1 = first.Entries.Single(e => !e.Drawing);
        var revision = m1.Lines.First(l => l.Part == "Splash screen" && l.Finding);
        var now = second.Entries.Single(e => !e.Drawing).Earlier!.Lines.Single(l => l.Text == revision.Text);
        Assert.NotEqual(CommentHistory.Fixed, now.Status);
    }

    [Fact]
    public void Reviews_made_with_earlier_versions_are_used_and_a_corrected_rule_gives_withdrawn_not_fixed()
    {
        var (folder, runs, midp) = Setup();
        var first = Run(runs, folder, midp);
        var d = first.Entries.Single(e => e.Drawing);
        // As version 10.4 kept it: only the words, the ticks and the copied text. Two of its comments came from checks that were wrong then.
        d.Lines.Add(new ReviewLine { Part = "Drawing", Text = $"The drawing number is {Sheet}-2 in the DWG but {Sheet}-3 on the PDF." });
        d.Lines.Add(new ReviewLine { Part = "Drawing", Text = "This title line is too long (43 characters, the limit is 40): \"STORMWATER DRAINAGE LAYOUT PLAN SHEET 19 OF\". Please split or shorten it." });
        d.Lines.Add(new ReviewLine { Part = "Drawing", Text = "Please ask the team about the north arrow." });
        foreach (var l in d.Lines) { l.Ticked = l.Finding; l.Key = null; l.Rule = null; }
        d.Copied = d.Comment();
        d.CopiedAt = null;
        first.Client = null;
        Older(first, 20, "10.4");
        var json = File.ReadAllText(Path.Combine(first.Folder, FolderReview.StateFile));
        Assert.DoesNotContain("\"sent\": true", json);

        var second = Run(runs, folder, midp);
        var h = second.Entries.Single(e => e.Drawing).Earlier!;
        Assert.Equal("10.4", h.Version);
        Assert.Equal(first.StartedAt, h.At);
        var number = h.Lines.Single(l => l.Text.StartsWith("The drawing number is"));
        Assert.Equal(CommentHistory.Withdrawn, number.Status);
        Assert.StartsWith("Before version 10.8 the checker read the old saved text", number.Note);
        Assert.Equal(CommentHistory.Withdrawn, h.Lines.Single(l => l.Text.StartsWith("This title line is too long")).Status);
        // A comment in words the checker does not know, from another version: not found again, never "fixed".
        Assert.Equal(CommentHistory.NotFoundAgain, h.Lines.Single(l => l.Text.Contains("north arrow")).Status);
        // The others are still there.
        Assert.All(h.Lines.Where(l => l.Status is not (CommentHistory.Withdrawn or CommentHistory.NotFoundAgain)), l => Assert.Equal(CommentHistory.Open, l.Status));
        Assert.DoesNotContain(h.Lines, l => l.Status == CommentHistory.Fixed);
    }

    [Fact]
    public void The_latest_copied_review_is_the_one_compared_with_and_a_run_of_another_client_is_left_out()
    {
        var (folder, runs, midp) = Setup();
        var a = Run(runs, folder, midp, p => Model(p, "07"));
        CopyAll(a); Older(a, 30);
        var b = Run(runs, folder, midp, p => Model(p, "07"));
        CopyAll(b); Older(b, 10);
        var c = Run(runs, folder, midp, p => Model(p, "07"));       // checked, nothing copied
        Older(c, 5);
        var other = Run(runs, folder, midp, p => Model(p, "07"));
        CopyAll(other); other.Client = "ksia"; Older(other, 2);

        var now = Run(runs, folder, midp, p => Model(p, "07"));
        Assert.All(now.Entries, e => Assert.Equal(Path.GetFileName(b.Folder), e.Earlier!.Run));
    }

    [Fact]
    public void A_result_that_is_checked_again_in_the_same_run_keeps_its_copied_comment()
    {
        var (folder, runs, midp) = Setup();
        var run = Run(runs, folder, midp, p => Model(p, "07"));
        CopyAll(run);
        var sent = run.Entries.Single(e => !e.Drawing).Lines.Count(l => l.Sent);
        // The model changes on disk and the same run goes on: the model is checked again, with the revision corrected.
        File.SetLastWriteTimeUtc(Path.Combine(folder, M1 + ".dwg"), DateTime.UtcNow.AddHours(1));
        var again = FolderReview.FindLast(runs, folder, midp, "hsr")!;
        again.Continue(Files(folder));
        again.CompareExports = false;
        again.CheckAll(ModelCheckSet.Load(Rules, midp, "hsr"), (p, tell) => Model(p, "AA"), p => Read(p), () => false, (_, _, _, _) => { });
        var past = Assert.Single(again.Past);
        Assert.Equal(M1, past.Entry.Name);
        var e = again.Entries.Single(x => !x.Drawing);
        Assert.Equal(sent, e.Earlier!.Lines.Count);
        Assert.Contains(e.Earlier.Lines, l => l.Status == CommentHistory.Fixed && l.Part == "Splash screen");
    }

    /// <summary>
    /// Review folders written by the real versions 10.0 and 10.9 (made by running those versions of the code; BIMCHECK_OLDRUNS
    /// names the folder that holds "runs100" and "runs109"). The same model comes back with its revision corrected, the
    /// drawing unchanged.
    /// </summary>
    [Theory]
    [InlineData("runs100", "10.0")]
    [InlineData("runs109", "10.9")]
    public void A_review_folder_written_by_an_earlier_version_is_read_and_followed(string name, string version)
    {
        if (Environment.GetEnvironmentVariable("BIMCHECK_OLDRUNS") is not { Length: > 0 } old || !Directory.Exists(Path.Combine(old, name))) return;
        var (folder, runs, midp) = Setup();
        Directory.CreateDirectory(runs);
        foreach (var d in Directory.GetDirectories(Path.Combine(old, name)))
        {
            var to = Directory.CreateDirectory(Path.Combine(runs, Path.GetFileName(d))).FullName;
            foreach (var f in Directory.GetFiles(d)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        }
        var log = new List<string>();
        var run = Run(runs, folder, midp, p => Model(p, "AA"), log: log);
        var m = run.Entries.Single(e => !e.Drawing);
        Assert.Equal(version, m.Earlier!.Version);
        var splash = Assert.Single(m.Earlier.Lines);
        Assert.Equal("2 values do not match the MIDP or the BEP, e.g. the revision is 07 and should be AA.", splash.Text);
        Assert.Equal(CommentHistory.Fixed, splash.Status);
        var dr = run.Entries.Single(e => e.Drawing);
        Assert.Equal(version, dr.Earlier!.Version);
        Assert.NotEmpty(dr.Earlier.Lines);
        // The drawing did not change: nothing of it is fixed, withdrawn or lost.
        Assert.All(dr.Earlier.Lines, l => Assert.Contains(l.Status, new[] { CommentHistory.Open, CommentHistory.Changed }));
        // New since then: the finding "not found in the MIDP", which the older versions did not write in a folder check
        // (and the sign-off box, which this test's drawing has and the old run's drawing did not).
        Assert.Equal(["Drawing: not in the register", "Drawing: sign-off"], dr.Lines.Where(l => l.Since == CommentHistory.New).Select(l => l.Key));
        Assert.Equal(2, log.Count(t => t.StartsWith("Comment history | ") && t.Contains("version " + version)));
    }

    [Fact]
    public void Version_10_9_is_older_than_10_10()
    {
        Assert.True(CommentHistory.Older("10.9", "10.10"));
        Assert.False(CommentHistory.Older("10.10", "10.9"));
        Assert.False(CommentHistory.Older("10.8", "10.8"));
        Assert.True(CommentHistory.Older("9.9", "10.5"));
        Assert.Equal("P2426-1B1-EUT-DG-49100", CommentHistory.Number("P2426-1B1-EUT-DG-49100-3.pdf", ModelCheckSet.Load(Rules, null).Profile));
        Assert.True(CommentHistory.Older("10.10", "11.0"));
        Assert.Equal("11.0", ToolVersion.Number);
    }

    // ---------------- one Excel for all files ----------------

    [Fact]
    public void One_Excel_holds_every_file_with_its_findings_and_the_detail_sheets_put_together()
    {
        var (folder, runs, midp) = Setup();
        File.WriteAllText(Path.Combine(folder, "P2426-1B1-EUT-DD-08051.dwg"), "x");
        var run = Run(runs, folder, midp, p => p.Contains("EUT-DD") ? throw new InvalidOperationException("Damaged.") : Model(p, "07"));
        Assert.Equal(FolderReview.AllFilesExcel, run.AllExcel);
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, run.AllExcel!));
        var names = book.Worksheets.Select(w => w.Name).ToList();
        Assert.Equal(["Files", "Findings", "Earlier comments", "Not checked"], names.Take(4));
        List<string> Rows(string sheet) => book.Worksheet(sheet).RangeUsed()!.Rows().Select(r => string.Join("|", r.Cells().Select(c => c.GetString()))).ToList();
        var files = Rows("Files");
        Assert.Contains(files, t => t.StartsWith(M1 + "|Model|DWG|Checked|"));
        Assert.Contains(files, t => t.StartsWith(Sheet + "|Drawing|DWG + PDF|Checked|"));
        Assert.Contains(files, t => t.StartsWith("P2426-1B1-EUT-DD-08051.dwg|Model|DWG|Could not be checked|") && t.Contains("Damaged."));
        // Every comment line of every file.
        var findings = Rows("Findings");
        foreach (var e in run.Entries) foreach (var l in e.Lines) Assert.Contains(findings, t => t.StartsWith($"{e.Name}|{(e.Drawing ? "Drawing" : "Model")}|{l.Part}|{l.Text}|"));
        // The sheets of the Excel of each file, with the file in front.
        using var own = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, run.Entries.Single(e => !e.Drawing).Excel!));
        foreach (var w in own.Worksheets.Where(w => w.Visibility == ClosedXML.Excel.XLWorksheetVisibility.Visible))
            Assert.Contains(names, n => n == w.Name || w.Name.StartsWith(n));
        Assert.Contains(Rows("Summary"), t => t.StartsWith("File|"));
        Assert.Contains(Rows("Summary"), t => t.StartsWith(M1 + "|"));
        Assert.Contains(Rows("Drawings"), t => t.Contains(Sheet));

        // Ticking and copying shows after the Excel is written again.
        CopyAll(run);
        run.WriteAllFiles();
        using var book2 = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, run.AllExcel!));
        Assert.Contains(book2.Worksheet("Findings").RangeUsed()!.Rows().Select(r => string.Join("|", r.Cells().Select(c => c.GetString()))), t => t.EndsWith("|Yes|Yes"));
    }
}
