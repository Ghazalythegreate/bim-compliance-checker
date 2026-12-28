using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Review;

namespace BimChecker.Tests;

/// <summary>Test version 10.0, "Check a folder": the run over the files of an ACC review and the comment per file from what is ticked.</summary>
public class FolderReviewTests
{
    private const string M1 = "P2426-1B1-EUT-DD-08051", M2 = "P2426-1B1-ECH-DD-08001", Sheet = "P2426-1B1-EUT-DG-49100";
    private static string Rules => Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");

    private static (string Folder, string Runs, string Midp) Setup()
    {
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review 12")).FullName;
        foreach (var n in new[] { M1 + ".dwg", M2 + ".dwg", Sheet + ".dwg", Sheet + ".pdf" }) File.WriteAllText(Path.Combine(folder, n), n);
        return (folder, Path.Combine(root, "runs"), SplashScreenTests.Midp(root));
    }

    private static List<(string, bool)> Files(string folder)
    {
        var profile = ModelCheckSet.Load(Rules, null).Profile;
        return FolderReview.Find(folder, false, [".dwg", ".pdf"]).Select(f => (f, FolderReview.LooksLikeDrawing(f, profile))).ToList();
    }

    private static ModelSnapshot Model(string path)
    {
        var m = SplashScreenTests.Model(p => { p["REVISION"] = "01"; p["REV1"] = "01"; });
        m.FileName = Path.GetFileNameWithoutExtension(path);
        m.ReadNotes.Add("A note on reading.");
        return m;
    }

    private static DrawingFile Read(string path)
    {
        var tb = new SnapshotElement { Id = "1", Kind = "TitleBlock" };
        tb.Props["Container"] = "S"; tb.Props["DRAWINGNUMBER"] = Sheet + "-3"; tb.Props["NR1"] = path.EndsWith(".pdf") ? "AB" : "AA"; tb.Props["DRAWINGSCALE"] = "";
        return new DrawingFile { Path = path, IsPdf = path.EndsWith(".pdf"), Sheets = [new DrawingSheet { Name = "S", TitleBlock = tb }] };
    }

    private static void Check(FolderReview run, string midp, Func<string, ModelSnapshot>? model = null, Func<bool>? stop = null, Func<string, DrawingFile>? drawing = null) =>
        run.CheckAll(ModelCheckSet.Load(Rules, midp), (p, tell) => { tell("Reading..."); return (model ?? Model)(p); }, drawing ?? Read, stop ?? (() => false), (_, _, _, _) => { });

    [Fact]
    public void Only_drawing_numbers_and_PDFs_are_taken_as_drawings()
    {
        var (folder, _, _) = Setup();
        Assert.Equal([M2 + ".dwg", M1 + ".dwg"], Files(folder).Where(f => !f.Item2).Select(f => Path.GetFileName(f.Item1)));
        Assert.Equal([Sheet + ".dwg", Sheet + ".pdf"], Files(folder).Where(f => f.Item2).Select(f => Path.GetFileName(f.Item1)));
    }

    [Fact]
    public void Every_file_is_checked_nothing_is_ticked_and_the_comment_holds_only_what_is_ticked()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp);
        Assert.All(run.Files, f => Assert.Equal(ReviewFile.Done, f.State));
        Assert.Equal(3, run.Entries.Count);                                      // two models, and one drawing with its DWG and PDF
        Assert.All(run.Entries, e => { Assert.Equal(0, e.Ticked); Assert.Equal("", e.Comment()); Assert.True(File.Exists(Path.Combine(run.Folder, e.Excel!))); });
        Assert.Equal(4, Directory.GetFiles(folder).Length);                      // nothing written next to the files

        var e = run.Entries.Single(e => e.Name == M1);
        Assert.Equal(["Splash screen", "Model", "Graphical", "Non-graphical"], e.Lines.Select(l => l.Part).Distinct());
        Assert.Contains("A note on reading.", e.Notes);
        var line = e.Lines.First(l => l.Part == "Splash screen" && l.Finding);
        line.Ticked = true;
        Assert.Equal($"{M1}, BIM review:\r\nSplash screen: {line.Text}", e.Comment());
        line.Edited = "Please correct the revision.";
        Assert.Equal($"{M1}, BIM review:\r\nSplash screen: Please correct the revision.", e.Comment());
        Assert.DoesNotContain("Excel", e.Comment());

        var d = run.Entries.Single(e => e.Drawing);
        Assert.Equal("DWG + PDF", d.FileKinds);
        Assert.True(d.Findings >= 2);
        d.Lines[0].Ticked = true;
        Assert.Equal(d.Lines[0].Text, d.Comment());
        d.Lines[1].Ticked = true;
        Assert.Equal($"- {d.Lines[0].Text}\r\n- {d.Lines[1].Text}", d.Comment());
        Assert.Contains(Sheet + ".dwg, " + Sheet + ".pdf\r\n- ", run.AllComments());
    }

    [Fact]
    public void No_issues_found_says_when_checks_could_not_run()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp);
        foreach (var e in run.Entries.Where(e => !e.Drawing))
            foreach (var l in e.Lines.Where(l => l.Text.StartsWith("No issues found")))
            {
                int skipped = e.Notes.Count(n => n.StartsWith(l.Part + ", "));
                Assert.Equal(skipped == 0 ? "No issues found." : $"No issues found, but {skipped} {(skipped == 1 ? "check" : "checks")} could not run.", l.Text);
            }
        Assert.Contains(run.Entries.SelectMany(e => e.Lines), l => l.Text.Contains("could not run"));
    }

    [Fact]
    public void A_bad_file_is_named_and_the_others_go_on()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp, p => p.Contains(M2) ? throw new InvalidOperationException("Damaged.") : Model(p));
        Assert.Equal("Damaged.", run.Files.Single(f => f.State == ReviewFile.Failed).Error);
        Assert.Equal(2, run.Entries.Count);
    }

    [Fact]
    public void Ticks_and_words_come_back_and_only_changed_files_are_checked_again()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp);
        foreach (var e in run.Entries) { e.Lines[0].Ticked = true; e.Lines[0].Edited = "Mine."; e.Copied = e.Comment(); }
        run.Write();

        File.SetLastWriteTimeUtc(Path.Combine(folder, M2 + ".dwg"), DateTime.UtcNow.AddHours(1));
        var again = FolderReview.FindLast(runs, folder, midp)!;
        again.Continue(Files(folder));
        Assert.Equal([M2 + ".dwg"], again.Files.Where(f => f.State == ReviewFile.Waiting).Select(f => f.Name));
        Check(again, midp, drawing: _ => throw new InvalidOperationException("Drawings did not change."));
        Assert.True(again.Entries.Single(e => e.Name == M1).IsCopied);
        Assert.True(again.Entries.Single(e => e.Drawing).IsCopied);
        Assert.Equal(0, again.Entries.Single(e => e.Name == M2).Ticked);
        again.Entries.Single(e => e.Name == M1).Lines[0].Edited = "Other.";
        Assert.False(again.Entries.Single(e => e.Name == M1).IsCopied);          // changed after it was copied

        Assert.Null(FolderReview.FindLast(runs, folder, null));                   // another MIDP: a new run
    }

    [Fact]
    public void Stop_keeps_what_is_done_and_the_rest_waits()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        int models = 0;
        Check(run, midp, p => { models++; return Model(p); }, () => models >= 2);
        Assert.True(run.Stopped);
        Assert.Single(run.Entries);
        Assert.Equal(3, run.Left);
        run.Continue(Files(folder));
        Check(run, midp);
        Assert.Equal(3, run.Entries.Count);
        Assert.Equal(0, run.Left);
    }

    [Fact]
    public void A_stop_between_two_drawings_checks_both_again()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        int read = 0;
        Check(run, midp, stop: () => read >= 1, drawing: p => { read++; return Read(p); });
        Assert.Equal(2, run.Files.Count(f => f.Drawing && f.State == ReviewFile.Waiting));
        Assert.DoesNotContain(run.Entries, e => e.Drawing);
    }

    [Fact]
    public void The_file_that_was_open_when_the_product_closed_is_not_opened_again()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp);
        // As on disk after a crash in the last drawing: it was being read, and the drawings were never checked.
        var last = run.Files.Last(f => f.Drawing);
        last.State = ReviewFile.Reading;
        run.DrawingsChecked = false;
        run.Entries.RemoveAll(e => e.Drawing);
        run.Write();
        var again = FolderReview.Open(run.Folder)!;
        again.Continue(Files(folder));
        Assert.Contains("closed while this file", again.Files.Single(f => f.State == ReviewFile.Failed).Error);
        Assert.Equal(1, again.Left);
        Check(again, midp);
        Assert.Single(again.Entries, e => e.Drawing);
    }

    [Fact]
    public void The_project_is_found_in_a_folder_with_two_projects()
    {
        var dir = Fixtures.TempDir();
        foreach (var f in Directory.GetFiles(Rules, "*.json")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        File.WriteAllText(Path.Combine(dir, "ksia-qa.rules.json"), "{\"id\":\"k\",\"name\":\"K\",\"version\":\"1\",\"rules\":[]}");
        File.WriteAllText(Path.Combine(dir, "ksia.project-profile.json"), "{}");
        var set = ModelCheckSet.Load(dir, null, Path.Combine(dir, "ksia.project-profile.json"));
        Assert.NotNull(set.TitleBlocks);
        Assert.True(set.Profile.HasValue("$profile.register.name"));
        Assert.NotEmpty(set.ParameterNames());
    }
}
