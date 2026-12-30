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
    public void A_drawing_that_could_not_be_opened_is_red_with_the_reason_and_what_to_do()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        string why = DwgOpenAdvice.Message(false, "eFilerError", true);
        Check(run, midp, drawing: p => p.EndsWith(".dwg") ? new DrawingFile { Path = p, Error = why } : Read(p));
        var failed = Assert.Single(run.Files, f => f.State == ReviewFile.Failed);
        Assert.Equal(Sheet + ".dwg", failed.Name);
        Assert.Equal("The DWG could not be opened: the program could not read the file (eFilerError). It was tried without opening it on screen and by opening it read-only. " +
            "The file may be damaged, still syncing, or saved by a newer AutoCAD than this one. " +
            "What to do: open it yourself. If it opens, run AUDIT, save it and check the folder again. If it does not open, ask its author for a new copy.", failed.Error);
        // Its PDF was still checked, and the drawing's own lines say that the DWG was not.
        var d = run.Entries.Single(e => e.Drawing);
        Assert.Contains(d.Lines, l => l.Text.StartsWith("Please check the DWG"));
        // It is tried again the next time the folder is checked.
        var again = FolderReview.FindLast(runs, folder, midp)!;
        again.Continue(Files(folder));
        Assert.Contains(again.Files, f => f.Name == Sheet + ".dwg" && f.State == ReviewFile.Waiting);
    }

    [Fact]
    public void A_file_that_closed_the_program_is_tried_again_only_when_the_step_can_be_left_out()
    {
        var (folder, runs, midp) = Setup();
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp);
        // As on disk after the program closed while a model was read: its state is still "reading".
        run.Files.Single(f => f.Name == M1 + ".dwg").State = ReviewFile.Reading;
        run.Write();
        var after = FolderReview.Open(run.Folder)!;
        Assert.Equal(ReviewFile.Reading, after.Files.Single(f => f.Name == M1 + ".dwg").State);
        // The step is not known: the file is not opened again, and says why.
        after.Continue(Files(folder));
        var stuck = after.Files.Single(f => f.Name == M1 + ".dwg");
        Assert.Equal(ReviewFile.Failed, stuck.State);
        Assert.StartsWith("The program closed by itself while this file was being read", stuck.Error);
        // The step is known and will be left out: the file waits to be checked again.
        after.Continue(Files(folder), p => p.Contains(M1));
        Assert.Equal(ReviewFile.Waiting, after.Files.Single(f => f.Name == M1 + ".dwg").State);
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
        Assert.Contains("closed by itself while this file", again.Files.Single(f => f.State == ReviewFile.Failed).Error);
        Assert.Equal(1, again.Left);
        Check(again, midp);
        Assert.Single(again.Entries, e => e.Drawing);
    }

    [Fact]
    public void The_rules_of_one_client_are_never_used_for_another_without_saying_so()
    {
        var dir = Fixtures.TempDir();
        foreach (var f in Directory.GetFiles(Rules, "*.json")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        File.WriteAllText(Path.Combine(dir, "ksia-qa.rules.json"), "{\"id\":\"k\",\"name\":\"K\",\"version\":\"1\",\"rules\":[]}");
        File.WriteAllText(Path.Combine(dir, "ksia.project-profile.json"), "{\"project\":{\"code\":\"KSIA\"}}");

        var clients = ModelCheckSet.Clients(dir);
        Assert.Equal(["hsr", "ksia"], clients.Select(c => c.Word));
        Assert.True(clients[0].Usable);
        Assert.Contains("Etihad Rail", clients[0].Name);
        Assert.Contains("Check the open model", clients[1].Problem);

        // 10.9 ran the HSR rules here without a word. Now the other client is refused, with the reason.
        var refused = Assert.Throws<InvalidDataException>(() => ModelCheckSet.Load(dir, null, Path.Combine(dir, "ksia.project-profile.json")));
        Assert.Contains("KSIA", refused.Message);
        Assert.Contains("Check the open model", refused.Message);

        // No client named and only one can be used: that one, and the set says which.
        var set = ModelCheckSet.Load(dir, null);
        Assert.Equal("hsr", set.Client);
        Assert.NotNull(set.TitleBlocks);
        Assert.True(set.Profile.HasValue("$profile.register.name"));
        Assert.NotEmpty(set.ParameterNames());

        // Two clients that can both be used: never a guess.
        foreach (var f in Directory.GetFiles(Rules, "hsr*.json")) File.Copy(f, Path.Combine(dir, "abc" + Path.GetFileName(f).Substring(3)));
        Assert.Contains("Pick the client", Assert.Throws<InvalidDataException>(() => ModelCheckSet.Load(dir, null)).Message);
        Assert.Equal("abc", ModelCheckSet.Load(dir, null, "abc").Client);
        Assert.Equal("hsr", ModelCheckSet.Load(dir, null, "hsr").Client);

        // Only a client that cannot be used: the reason, not "no rule sets were found".
        var only = Fixtures.TempDir();
        File.Copy(Path.Combine(dir, "ksia-qa.rules.json"), Path.Combine(only, "ksia-qa.rules.json"));
        File.Copy(Path.Combine(dir, "ksia.project-profile.json"), Path.Combine(only, "ksia.project-profile.json"));
        Assert.Contains("Check the open model", Assert.Throws<InvalidDataException>(() => ModelCheckSet.Load(only, null)).Message);
    }

    // ---------------- exports (test version 10.1) ----------------

    private static ModelSnapshot ModelWithObjects(string path)
    {
        var m = Model(path);
        m.SavedAt = new DateTime(2026, 12, 22, 9, 45, 0);
        m.Objects =
        [
            new() { Handle = "A1", Class = "AECC_PIPE", Name = "CO-01", Layer = "C-STRM-PIPE", Min = [10, 20, 1.5], Max = [14, 28, 1.5], Slack = 0.5, Line = [10, 20, 14, 28],
                Values = new() { Start = [10, 20, 1.5], End = [14, 28, 1.5], Outer = 0.6, Inner = 0.5, PartSize = "500 mm Concrete Pipe" } },
            new() { Handle = "A2", Class = "AECC_STRUCTURE", Name = "MH-01", Layer = "C-STRM-STRC", Min = [14, 28, 0], Max = [14, 28, 3], Slack = 1,
                Values = new() { At = [14, 28], Rim = 3, Sump = 0, PartSize = "MH Type 2" } },
            new() { Handle = "A3", Class = "AECC_PIPE", Name = "CO-02", Layer = "C-STRM-PIPE", Min = [14, 28, 1.5], Max = [30, 28, 1.5], Slack = 0.5,
                Values = new() { Start = [14, 28, 1.5], End = [30, 28, 1.5], Outer = 0.6, Inner = 0.5, PartSize = "500 mm Concrete Pipe" } },
            new() { Handle = "L1", Class = "LAYER", Name = "C-STRM-PIPE" },
        ];
        return m;
    }

    private const string Manhole = "#30= IFCCARTESIANPOINT((14.,28.,0.));\n#33= IFCAXIS2PLACEMENT3D(#30,$,$);\n#34= IFCLOCALPLACEMENT($,#33);\n";

    private static ExportsTests.Nwc NwcOfTheModel(double rim = 3) => new ExportsTests.Nwc()
        .Pipe(0xA1, "CO-01", "C-STRM-PIPE", 10, 20, 1.5, 14, 28, 1.5, "600.000mm", "500.000mm", "500 mm Concrete Pipe")
        .Structure(0xA2, "MH-01", "C-STRM-STRC", 14, 28, rim, 0, "MH Type 2")
        .Pipe(0xA3, "CO-02", "C-STRM-PIPE", 14, 28, 1.5, 30, 28, 1.5, "600.000mm", "500.000mm", "500 mm Concrete Pipe");

    private static void WriteExports(string folder, string model, bool nwc = true)
    {
        // The IFC holds the first pipe and the manhole, and one object that is not in the model; the second pipe is missing.
        var body = Manhole + ExportsTests.Pipe(100, 0xA1, "#12", [10, 20, 1.5], [14, 28, 1.5], 0.3) + "\n" + ExportsTests.Box(200, 0xA2, "#34", -0.8, -0.8, -0.2, 0.8, 0.8, 3) + "\n" + ExportsTests.Box(300, 0xB9, "#12", 40, 40, 0, 42, 42, 2);
        File.WriteAllText(Path.Combine(folder, model + ".ifc"), ExportsTests.Ifc(body));
        if (!nwc) return;
        // The NWC holds all three, with the manhole's rim 250 mm higher than in the model, and a layer, which is no object.
        File.WriteAllBytes(Path.Combine(folder, model + ".nwc"), NwcOfTheModel(3.25).Object("", 0xFF1).File());
    }

    [Fact]
    public void A_model_is_compared_with_the_NWC_and_IFC_of_the_same_name()
    {
        var (folder, runs, midp) = Setup();
        var sub = Directory.CreateDirectory(Path.Combine(folder, "Exports")).FullName;
        WriteExports(sub, M1);
        var before = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length;
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp, ModelWithObjects);

        var e = run.Entries.Single(e => e.Name == M1);
        var lines = e.Lines.Where(l => l.Part == FolderReview.ExportsPart).Select(l => l.Text).ToList();
        Assert.Equal(5, lines.Count);
        Assert.Contains(lines, l => l.StartsWith("Structure MH-01 on layer C-STRM-STRC (id A2) is not the same in the NWC as in the model: its rim level is 3.000 in the model and 3.250 in the NWC. The rim level cannot be compared in the IFC"));
        Assert.Contains(lines, l => l.StartsWith("The IFC is version 2x3. The project asks for IFC 4.3 (P2426-AUH-GAM-PL-00004, revision AB, 7.2.3"));
        Assert.Contains(lines, l => l.StartsWith("The IFC was exported on 19 Dec 2026 15:59. The model was saved after that, on 22 Dec 2026 09:45. A save alone changes nothing, so this is only a hint"));
        Assert.Contains(lines, l => l.StartsWith("Pipe CO-02 on layer C-STRM-PIPE (id A3) is in the model but not in the IFC. The NWC holds it."));
        Assert.Contains(lines, l => l.StartsWith("3D shape, inside a box of 2 x 2 x 2 m around E 41.00, N 41.00 (id B9) is in the IFC but not in the model. The NWC does not hold it."));
        Assert.All(e.Lines.Where(l => l.Part == FolderReview.ExportsPart), l => Assert.False(l.Ticked));
        Assert.Contains(e.Notes, n => n == "Exports: NWC: checked on 2 pipes (both ends, levels, outer size, inner size, part size, name, layer); 1 structure (position, rim level, sump level, part size, name, layer).");
        Assert.Contains(e.Notes, n => n == "Exports: IFC: checked on 1 pipe (both ends, levels, outer size); 1 structure (position).");

        // The page with the plan and the Excel sheet are in the run's folder; nothing is written next to the files.
        Assert.Equal(M1 + " - exports.html", e.Picture);
        var page = File.ReadAllText(Path.Combine(run.Folder, e.Picture!));
        Assert.Contains("<svg", page);
        Assert.Contains("Pipe CO-02 on layer C-STRM-PIPE (id A3) is in the model but missing from the IFC.", page);
        Assert.Equal(before, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, e.Excel!));
        var sheet = book.Worksheet("Exports");
        Assert.Contains(sheet.CellsUsed().Select(c => c.GetString()), c => c == "Missing from the export");
        Assert.Contains(sheet.CellsUsed().Select(c => c.GetString()), c => c == "Not the same as the model");
        Assert.Contains(sheet.CellsUsed().Select(c => c.GetString()), c => c.Contains("rim 3.250"));

        // A ticked export line goes into the comment under its own part.
        e.Lines.First(l => l.Part == FolderReview.ExportsPart && l.Text.Contains("CO-02")).Ticked = true;
        Assert.StartsWith($"{M1}, BIM review:\r\nExports: Pipe CO-02 on layer C-STRM-PIPE (id A3) is in the model but not in the IFC.", e.Comment());

        // The other model has no exports in the folder: no line, one note, no picture.
        var other = run.Entries.Single(e => e.Name == M2);
        Assert.DoesNotContain(other.Lines, l => l.Part == FolderReview.ExportsPart);
        Assert.Contains(other.Notes, n => n.StartsWith("Exports: No NWC or IFC with this file name"));
        Assert.Null(other.Picture);
    }

    [Fact]
    public void One_export_without_the_other_and_exports_that_match()
    {
        var (folder, runs, midp) = Setup();
        WriteExports(folder, M1, nwc: false);
        // For the second model: an NWC and an IFC with exactly its objects.
        var body = Manhole + ExportsTests.Pipe(100, 0xA1, "#12", [10, 20, 1.5], [14, 28, 1.5], 0.3) + "\n" + ExportsTests.Box(200, 0xA2, "#34", -0.8, -0.8, -0.2, 0.8, 0.8, 3) + "\n" + ExportsTests.Pipe(300, 0xA3, "#12", [14, 28, 1.5], [30, 28, 1.5], 0.3);
        File.WriteAllText(Path.Combine(folder, M2 + ".ifc"), ExportsTests.Ifc(body, "IFC4X3_ADD2").Replace("2026-12-19T15:59:45", "2026-12-22T10:00:00"));
        File.WriteAllBytes(Path.Combine(folder, M2 + ".nwc"), NwcOfTheModel().File());
        var run = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run, midp, ModelWithObjects);

        var first = run.Entries.Single(e => e.Name == M1);
        Assert.Contains(first.Lines, l => l.Part == FolderReview.ExportsPart && l.Text == "No NWC with this file name was found in the folder, so only the IFC was compared.");
        var second = run.Entries.Single(e => e.Name == M2);
        var line = Assert.Single(second.Lines, l => l.Part == FolderReview.ExportsPart);
        Assert.False(line.Finding);
        Assert.Equal("The NWC and the IFC hold the same 3 objects as the model, nothing extra and nothing missing, and every value that was checked is the same. " +
            "NWC: checked on 2 pipes (both ends, levels, outer size, inner size, part size, name, layer); 1 structure (position, rim level, sump level, part size, name, layer). " +
            "IFC: checked on 2 pipes (both ends, levels, outer size); 1 structure (position).", line.Text);
        Assert.NotNull(second.Picture);

        // A model whose objects were not listed (Revit) is not compared, and says so.
        var run2 = FolderReview.Start(runs, folder, Files(folder), midp);
        Check(run2, midp);
        Assert.DoesNotContain(run2.Entries.SelectMany(e => e.Lines), l => l.Part == FolderReview.ExportsPart);
        Assert.Contains(run2.Entries.Single(e => e.Name == M1).Notes, n => n.StartsWith("Exports: The exports were not compared: the objects of this model could not be listed"));
    }
}
