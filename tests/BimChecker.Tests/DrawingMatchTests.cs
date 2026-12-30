using System.Text;
using BimChecker.Core.DrawingMatch;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Reference;
using BimChecker.Core.Review;
using BimChecker.Pdf;

namespace BimChecker.Tests;

/// <summary>
/// Test version 10.6, drawing against model for layout plans: the sheet (its PDF) is placed on the model from its printed
/// coordinate grid and compared both ways. The first tests build a small sheet by hand and always run. The tests on the
/// real sheets P2426-1A1-EBH-DG-55119 and 55120 need the client files, which are not in the repository: they run when
/// BIMCHECK_SAMPLES names the folder that holds them and pass without doing anything when it is not set.
/// </summary>
public class DrawingMatchTests
{
    private const string Model = "P-1A1-EBH-DD-00001", File = "P-1A1-EBH-DM-00001", Real = "P2426-1A1-EBH-DD-55001";
    private const double M = 0.0254 / 72 * 1000; // metres per point at 1:1000

    private static DrawingMatchSettings Settings() =>
        DrawingMatchSettings.From(ProjectProfile.Load(Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr", "hsr.project-profile.json")))!;

    private static (double X, double Y) At(double e, double n) => (100 + (e - 246000) / M, 900 - (n - 2714000) / M);

    private static SheetPath Path_(string layer, string colour, bool fill, params (double X, double Y)[] pts)
    {
        var c = SheetColour.Parse(colour);
        return new SheetPath { Layer = layer, R = c.R, G = c.G, B = c.B, Stroked = true, Filled = fill, X = pts.Select(p => p.X).ToArray(), Y = pts.Select(p => p.Y).ToArray() };
    }

    private static SheetText Text(string text, double x, double y, double size = 10) => new() { Text = text, X0 = x, Y0 = y, X1 = x + text.Length * size * 0.5, Y1 = y, Size = size };

    /// <summary>A sheet at 1:1000 with six grid crosses, two manholes, one 800 pipe between them and their labels.</summary>
    private static SheetGeometry Sheet(int crosses = 6, string scale = "1:1000")
    {
        var s = new SheetGeometry { Width = 1200, Height = 1000, HasLayers = true };
        int n = 0;
        foreach (var e in new[] { 246000.0, 246200, 246400 })
            foreach (var north in new[] { 2714000.0, 2714200 })
            {
                if (n++ >= crosses) break;
                var (x, y) = At(e, north);
                s.Paths.Add(Path_("P-EGE-DM-00002|Grid line", "#000000", false, (x, y), (x - 5, y), (x, y), (x, y + 5), (x, y), (x + 5, y), (x, y), (x, y - 5)));
                s.Texts.Add(Text($"E {e:0.000}", x + 3, y - 3));
                s.Texts.Add(Text($"N {north:0.000}", x + 3, y + 12));
            }
        foreach (var (e, north, name, cl, il) in new[] { (246050.0, 2714050.0, "MH-1", "5.000", "3.000"), (246150.0, 2714050.0, "MH-2", "5.200", "2.900") })
        {
            var (x, y) = At(e, north);
            s.Paths.Add(Path_(File + "|C-STRM-PIPE", "#00FF40", true, (x - 3, y - 3), (x + 3, y - 3), (x + 3, y + 3), (x - 3, y + 3), (x - 3, y - 3)));
            s.Texts.Add(Text(name, x - 20, y - 60)); s.Texts.Add(Text($"CL: {cl}m", x - 20, y - 48)); s.Texts.Add(Text($"IL: {il}m", x - 20, y - 36));
        }
        var (ax, ay) = At(246050, 2714050); var (bx, by) = At(246150, 2714050);
        s.Paths.Add(Path_(File + "|C-STRM-PIPE", "#DD3700", false, (ax, ay), (bx, by)));
        s.Texts.Add(Text("Ø 800", (ax + bx) / 2 - 20, ay + 30)); s.Texts.Add(Text("L : 100.00m", (ax + bx) / 2 - 20, ay + 42));
        s.Texts.Add(Text("SCALE " + scale, 600, 950));
        s.Layers = s.Paths.Select(p => p.Layer).Distinct().ToList();
        return s;
    }

    private static ReferenceModel Parts(Action<ReferenceModel>? change = null)
    {
        var m = new ReferenceModel { FileName = Model };
        m.Parts.Add(new RefPart { Id = "1", Kind = "Structure", Name = "MH-1", Location = [246050, 2714050, 5], Rim = 5, Sump = 3, InnerSize = 1.2 });
        m.Parts.Add(new RefPart { Id = "2", Kind = "Structure", Name = "MH-2", Location = [246150, 2714050, 5.2], Rim = 5.2, Sump = 2.9, InnerSize = 1.2 });
        m.Parts.Add(new RefPart { Id = "3", Kind = "Pipe", Name = "P-1", Start = [246050, 2714050, 3], End = [246150, 2714050, 2.9], InnerSize = 0.8, Length = 100.01 });
        change?.Invoke(m);
        return m;
    }

    private static DrawingMatchReport Compare(SheetGeometry s, ReferenceModel m, string model = Model) =>
        DrawingModelMatch.Compare(s, m, Settings(), new DrawingMatchOptions { Sheet = "P-1A1-EBH-DG-00100", Model = model });

    [Fact]
    public void A_sheet_that_shows_what_the_model_has_gives_no_difference()
    {
        var r = Compare(Sheet(), Parts());
        Assert.Equal(DrawingMatchReport.Compared, r.Status);
        Assert.Equal(6, r.Crosses);
        Assert.InRange(r.Scale, 999.9, 1000.1);
        Assert.True(r.MaxError < 0.001);
        Assert.Empty(r.Differences);
        Assert.Contains(r.Same, t => t.StartsWith("Structures: 2 of the model") && t.Contains("MH-1, MH-2"));
        Assert.Contains(r.Same, t => t.StartsWith("Pipes: 1 of the model") && t.Contains("P-1"));
        Assert.Contains(r.Same, t => t.StartsWith("Structure labels: 2"));
        Assert.Contains(r.Same, t => t.StartsWith("Pipe labels: 1"));
    }

    [Fact]
    public void A_manhole_that_is_somewhere_else_in_the_model_is_said_from_both_sides_with_its_place_on_the_sheet()
    {
        var r = Compare(Sheet(), Parts(m => m.Parts[1].Location = [246150.6, 2714050, 5.2]));
        var drawn = Assert.Single(r.Differences, d => d.Subject == "Manhole drawn, not in the model");
        Assert.True(drawn.Sure);
        Assert.Contains("the nearest one, MH-2, is 0.60 m away", drawn.Text);
        var (x, y) = At(246150, 2714050);
        Assert.Equal(1, drawn.Page);
        Assert.InRange(drawn.X, x - 1, x + 1);
        Assert.InRange(drawn.Y, y - 1, y + 1);
        Assert.InRange(drawn.Easting, 246149.9, 246150.1);
        Assert.Equal(8, drawn.Outline.Length);
        Assert.Single(r.Differences, d => d.Subject == "Structure MH-2: not drawn");
        Assert.Equal(Enumerable.Range(1, r.Differences.Count), r.Differences.Select(d => d.Number));
    }

    [Fact]
    public void A_shift_smaller_than_the_tolerance_is_not_a_difference()
    {
        Assert.Empty(Compare(Sheet(), Parts(m => m.Parts[1].Location = [246150.4, 2714050, 5.2])).Differences);
    }

    [Fact]
    public void A_pipe_only_in_the_model_and_a_pipe_line_only_on_the_drawing_are_both_found()
    {
        var more = Compare(Sheet(), Parts(m => m.Parts.Add(new RefPart { Id = "4", Kind = "Pipe", Name = "P-2", Start = [246050, 2714100, 3], End = [246150, 2714100, 3], InnerSize = 0.8 })));
        var d = Assert.Single(more.Differences);
        Assert.Equal("Pipe P-2: not drawn", d.Subject);
        Assert.Contains("the sheet draws no pipe line along it", d.Text);

        var less = Compare(Sheet(), Parts(m => m.Parts.RemoveAt(2)));
        d = Assert.Single(less.Differences, x => x.Subject == "Pipe line drawn, not in the model");
        Assert.Contains("A pipe line of about 99.8 m is drawn", d.Text);
    }

    [Fact]
    public void A_pipe_drawn_in_the_colour_of_another_diameter_is_a_point_to_confirm_and_its_label_is_a_difference()
    {
        var r = Compare(Sheet(), Parts(m => m.Parts[2].InnerSize = 1.0));
        var colour = Assert.Single(r.Differences, d => d.Subject == "Pipe P-1: diameter" && !d.Sure);
        Assert.Contains("legend colour of 800 mm pipes; the model has it with a diameter of 1000 mm", colour.Text);
        var label = Assert.Single(r.Differences, d => d.Subject == "Pipe P-1: diameter" && d.Sure);
        Assert.Equal("diameter 800 mm", label.OnDrawing);
        Assert.Equal("diameter 1000 mm", label.InModel);
    }

    [Fact]
    public void Printed_levels_and_lengths_are_compared_with_the_model_and_the_length_is_the_one_in_plan()
    {
        var r = Compare(Sheet(), Parts(m => { m.Parts[0].Rim = 5.01; m.Parts[2].End = [246150.5, 2714050, 2.9]; }));
        var level = Assert.Single(r.Differences, d => d.Subject == "MH-1: levels");
        Assert.Equal("CL 5.000", level.OnDrawing);
        Assert.Equal("rim 5.010", level.InModel);
        var length = Assert.Single(r.Differences, d => d.Subject == "Pipe P-1: length");
        Assert.Equal("length 100.00 m", length.OnDrawing);
        Assert.Equal("length 100.50 m in plan", length.InModel);
        // 4 mm is inside the tolerance of a printed level.
        Assert.Empty(Compare(Sheet(), Parts(m => m.Parts[0].Rim = 5.004)).Differences);
    }

    [Fact]
    public void A_sheet_that_cannot_be_placed_is_said_so_and_never_guessed()
    {
        var two = Compare(Sheet(crosses: 2), Parts());
        Assert.Equal(DrawingMatchReport.NotPlaced, two.Status);
        Assert.Contains("Only 2 grid crosses with readable E and N values were found on the sheet; at least 3 are needed", two.Reason);
        Assert.Empty(two.Differences);

        var none = Compare(Sheet(crosses: 0), Parts());
        Assert.Equal(DrawingMatchReport.NotPlaced, none.Status);
        Assert.StartsWith("No coordinate grid was found on the sheet", none.Reason);

        var scale = Compare(Sheet(scale: "1:500"), Parts());
        Assert.Equal(DrawingMatchReport.NotPlaced, scale.Status);
        Assert.Contains("The coordinate grid gives a scale of 1:1000, but the sheet prints 1:500", scale.Reason);

        // One cross with a wrong printed value: the grid no longer fits itself.
        var bad = Sheet();
        bad.Texts.First(t => t.Text == "E 246200.000").Text = "E 246201.000";
        var misfit = Compare(bad, Parts());
        Assert.Equal(DrawingMatchReport.NotPlaced, misfit.Status);
        Assert.Contains("do not fit their printed coordinates", misfit.Reason);
    }

    [Fact]
    public void A_pdf_without_layers_and_a_sheet_of_another_model_are_not_compared()
    {
        var plain = Sheet();
        plain.HasLayers = false;
        var r = Compare(plain, Parts());
        Assert.Equal(DrawingMatchReport.NotCompared, r.Status);
        Assert.Contains("plotted without layer information", r.Reason);

        var other = Compare(Sheet(), Parts(), "P-1A1-EBH-DD-00009");
        Assert.Equal(DrawingMatchReport.OtherModel, other.Status);
        Assert.Contains("the sheet has no layers of the file P-1A1-EBH-DM-00009", other.Reason);
    }

    [Fact]
    public void The_sheet_date_and_the_model_date_are_said_when_they_are_not_the_same_day()
    {
        var s = Sheet();
        s.Texts.Add(Text("DATE", 800, 950)); s.Texts.Add(Text("16/10/2026", 800, 962)); s.Texts.Add(Text("24/12/2026", 800, 974));
        var o = new DrawingMatchOptions { Sheet = "S", Model = Model, ModelDate = new DateTime(2026, 12, 22, 9, 0, 0) };
        var r = DrawingModelMatch.Compare(s, Parts(), Settings(), o);
        Assert.Equal("The last revision of the sheet is dated 24/12/2026 and the model data was saved on 22/12/2026: the model data is older than the sheet, so a difference can be a change that is not in this model data yet.", r.DateNote);
        o.ModelDate = new DateTime(2026, 12, 24, 18, 0, 0);
        Assert.Null(DrawingModelMatch.Compare(s, Parts(), Settings(), o).DateNote);
    }

    [Fact]
    public void The_three_outputs_carry_the_same_numbers()
    {
        var sheet = Sheet();
        var r = Compare(sheet, Parts(m => { m.Parts[1].Location = [246150.6, 2714050, 5.2]; m.Parts[0].Rim = 5.01; }));
        Assert.True(r.Differences.Count >= 3);
        var plan = DrawingMatchOutput.Plan("P-1A1-EBH-DG-00100", [r], sheet);
        // Every difference has the number of a mark, the numbers run from 1, and the lists are in that order.
        Assert.Equal(Enumerable.Range(1, plan.Marks.Count), plan.Marks.Select(m => m.Number));
        Assert.All(r.Differences, d => Assert.Contains(plan.Marks, m => m.Number == d.Number && m.Rows.Any(row => row.Text == d.Text)));
        Assert.Equal(r.Differences.Count, plan.Marks.Sum(m => m.Rows.Count));
        Assert.Equal(r.Differences.Select(d => d.Number).OrderBy(n => n), r.Differences.Select(d => d.Number));
        Assert.Equal("Drawing against model: P-1A1-EBH-DG-00100", plan.Title);
        // The check of the finished marks: none touches a letter of the sheet or another mark.
        Assert.Empty(plan.Problems);
        var x = DrawingMatchOutput.Sheet([r]);
        var rows = x.Rows.Where(row => row.Cells[1] is int).ToList();
        Assert.Equal(r.Differences.Select(d => (object)d.Number), rows.Select(row => row.Cells[1]!));
        Assert.Equal(r.Differences[0].X, rows[0].Cells[9]);
        var acc = DrawingMatchOutput.AccText(r);
        foreach (var d in r.Differences) Assert.Contains($"{d.Number}. {d.Text}", acc);
        Assert.Contains($"{r.Differences.Count} differences, numbered as on the marked PDF", acc);
        var lines = DrawingMatchOutput.Lines(r);
        Assert.Equal(r.Differences.Count, lines.Count(l => l.Finding));
        Assert.StartsWith("Drawing against model P-1A1-EBH-DD-00001, No. 1 on the marked PDF", lines[0].Text);
    }

    // ---------------- the marked copy ----------------

    /// <summary>A small PDF of one page, written by hand in the plain form AutoCAD writes.</summary>
    private static byte[] SmallPdf()
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var at = new List<int>();
        void Obj(string body) { at.Add(sb.Length); sb.Append($"{at.Count} 0 obj\n{body}\nendobj\n"); }
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 1200 1000] /Contents 4 0 R /Resources << >> /Annots [5 0 R] >>");
        const string content = "0 0 0 RG 100 100 m 500 500 l S";
        Obj($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        Obj("<< /Type /Annot /Subtype /Square /Rect [10 10 50 50] /Contents (kept) >>");
        int xref = sb.Length;
        sb.Append($"xref\n0 {at.Count + 1}\n0000000000 65535 f \n");
        foreach (var a in at) sb.Append(a.ToString("0000000000") + " 00000 n \n");
        sb.Append($"trailer\n<< /Size {at.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static MarkPlan TwoMarks(int count = 2)
    {
        var plan = new MarkPlan { Page = 1, Title = "Drawing against model: S", Sub = "Compared with model M." };
        plan.Marks.Add(new SheetMark
        {
            Number = 1, Sure = true, Style = SheetMark.CloudStyle, Bump = 3, Outline = [(100, 100), (200, 100), (200, 160), (100, 160)], Cloud = [(96, 96), (204, 96), (204, 164), (96, 164)],
            Disc = (240, 80), Tip = (207, 96), End = (230, 85),
            Rows = [new MarkRow { Sure = true, Item = "Tank: length", OnDrawing = "125 m", InModel = "120 m", Text = "The label gives 125 m (Ø); the model has 120 m." }, new MarkRow { Sure = false, Item = "Tank: levels", OnDrawing = "CL 2.800", InModel = "top 2.694", Text = "Team to confirm the levels." }],
        });
        if (count > 1) plan.Marks.Add(new SheetMark
        {
            Number = 2, Sure = false, Style = SheetMark.DotStyle, Outline = [(600, 400), (700, 400), (700, 500), (600, 500)], Disc = (740, 380), Tip = (700, 400), End = (729, 385),
            Rows = [new MarkRow { Sure = false, Item = "Pump station", OnDrawing = "drawn", InModel = "not in the model", Text = "Team to confirm." }],
        });
        if (count > 2) plan.Marks.Add(new SheetMark { Number = 3, Sure = true, Outline = [(900, 400), (950, 400), (950, 450), (900, 450)], Rows = [new MarkRow { Sure = true, Item = "Pipe P1", Text = "Not drawn." }] });
        plan.Key = (20, 20, 330, 40);
        plan.KeyLines = ["Pink = sure, orange dashed = team to confirm", "The list of the numbers is on the next page (click a number)"];
        return plan;
    }

    [Fact]
    public void The_marked_copy_keeps_the_sheet_as_it_is_and_adds_marks_on_the_plan_and_the_words_on_a_list_page()
    {
        var pdf = SmallPdf();
        var marked = MarkedPdf.Add(pdf, TwoMarks(3));
        // The original file is the start of the copy, byte for byte: nothing of the sheet is redrawn.
        Assert.True(marked.AsSpan(0, pdf.Length).SequenceEqual(pdf));
        using var doc = UglyToad.PdfPig.PdfDocument.Open(marked);
        Assert.Equal(2, doc.NumberOfPages);
        var notes = doc.GetPage(1).ExperimentalAccess.GetAnnotations().ToList();
        // The one it had; cloud, leader, disc and link for No. 1; leader, disc and link for No. 2 (a dot, no cloud); nothing for No. 3; the key.
        Assert.Equal(1 + 4 + 3 + 0 + 1, notes.Count);
        Assert.Contains(notes, a => a.Content == "kept");
        Assert.Single(notes, a => a.Type.ToString() == "Polygon");
        Assert.Contains(notes, a => a.Type.ToString() == "Circle" && a.Content == "1. The label gives 125 m (Ø); the model has 120 m.\n1. Team to confirm. Team to confirm the levels.");
        Assert.Equal(2, notes.Count(a => a.Type.ToString() == "Link"));
        // No sentence on the plan: the only text there is the key.
        Assert.Single(notes, a => a.Type.ToString() == "FreeText");

        // The list page: A3 landscape, every row with its words, the unplaced one says so, and a link back per placed number.
        var list = doc.GetPage(2);
        Assert.Equal(1191, list.Width, 0);
        Assert.Equal(842, list.Height, 0);
        var text = string.Join(" ", list.GetWords().Select(w => w.Text));
        Assert.Contains("Drawing against model: S", text);
        Assert.Contains("Compared with model M.", text);
        Assert.Contains("The label gives 125 m", text);
        Assert.Contains("Team to confirm the levels.", text);
        Assert.Contains("Not drawn. (No mark on the sheet: there is no free place near it.)", text);
        Assert.Equal(2, list.ExperimentalAccess.GetAnnotations().Count(a => a.Type.ToString() == "Link"));

        // Marking the marked copy again replaces the marks and the list page: they do not pile up.
        var again = MarkedPdf.Add(marked, TwoMarks(1));
        using var doc2 = UglyToad.PdfPig.PdfDocument.Open(again);
        Assert.Equal(2, doc2.NumberOfPages);
        Assert.Equal(1 + 4 + 1, doc2.GetPage(1).ExperimentalAccess.GetAnnotations().Count());
    }

    [Fact]
    public void A_long_list_runs_over_several_pages_and_the_key_says_how_many()
    {
        var plan = TwoMarks(1);
        for (int i = 2; i <= 60; i++)
            plan.Marks.Add(new SheetMark { Number = i, Sure = i % 2 == 0, Rows = [new MarkRow { Sure = i % 2 == 0, Item = "Pipe P" + i, OnDrawing = "length 42.61 m", InModel = "length 42.66 m", Text = "The label on the drawing gives a length of 42.61 m; the model has 42.66 m. Correct the label or the model so both say the same." }] });
        int pages = MarkedPdf.ListPageCount(plan);
        Assert.True(pages >= 2);
        using var doc = UglyToad.PdfPig.PdfDocument.Open(MarkedPdf.Add(SmallPdf(), plan));
        Assert.Equal(1 + pages, doc.NumberOfPages);
        var all = string.Join(" ", Enumerable.Range(2, pages).SelectMany(n => doc.GetPage(n).GetWords()).Select(w => w.Text));
        for (int i = 2; i <= 60; i++) Assert.Contains("P" + i + " ", all + " ");
        Assert.Contains($"(list, page {pages} of {pages})", all);
    }

    [Fact]
    public void A_mark_never_touches_a_letter_of_the_sheet_or_another_mark()
    {
        // A sheet full of labels: a 14 pt grid of words, with differences in the middle of them.
        var sheet = new SheetGeometry { Page = 1, Width = 1200, Height = 1000, HasLayers = true };
        var random = new Random(7);
        for (int i = 0; i < 900; i++)
        {
            double x = 40 + random.NextDouble() * 1080, y = 40 + random.NextDouble() * 900;
            sheet.Texts.Add(Text("MH-" + i, x, y));
        }
        var differences = new List<DrawingDifference>();
        for (int i = 0; i < 40; i++)
        {
            double x = 80 + random.NextDouble() * 1000, y = 80 + random.NextDouble() * 820;
            differences.Add(new DrawingDifference { Sure = i % 3 != 0, Subject = "Item " + i, Text = "Finding " + i + ".", X = x, Y = y, Outline = [x - 8, y - 8, x + 8, y - 8, x + 8, y + 8, x - 8, y + 8] });
        }
        var plan = SheetMarks.Build(sheet, differences, [], "T", "S");
        Assert.Empty(plan.Problems);
        Assert.Empty(SheetMarks.Check(plan, sheet));
        // Every difference has a number and a row in the list, placed or not.
        Assert.All(differences, d => Assert.True(d.Number > 0));
        Assert.Equal(40, plan.Marks.Sum(m => m.Rows.Count));
        // On a sheet this full most marks still find a place.
        Assert.True(plan.Marks.Count(m => m.Placed) >= plan.Marks.Count / 2, $"{plan.Marks.Count(m => m.Placed)} of {plan.Marks.Count} placed");

        // The check itself: a disc put on a word is found.
        var bad = new MarkPlan { Marks = { new SheetMark { Number = 1, Sure = true, Style = SheetMark.DotStyle, Outline = [(0, 0), (1, 0), (1, 1)], Disc = (sheet.Texts[0].Middle.X, sheet.Texts[0].Middle.Y), Tip = (5, 5), End = (6, 6) } } };
        Assert.Contains(SheetMarks.Check(bad, sheet), t => t.StartsWith("The disc of No. 1 touches a letter"));
    }

    [Fact]
    public void Differences_that_are_close_together_share_one_number()
    {
        var sheet = new SheetGeometry { Page = 1, Width = 1200, Height = 1000, HasLayers = true };
        DrawingDifference At(double x, double y, string text) => new() { Sure = true, Subject = text, Text = text, X = x, Y = y, Outline = [x - 10, y - 10, x + 10, y - 10, x + 10, y + 10, x - 10, y + 10] };
        var list = new List<DrawingDifference> { At(700, 500, "far"), At(300, 300, "a"), At(322, 300, "b"), At(300, 300, "c") };
        var plan = SheetMarks.Build(sheet, list, [], "T", "S");
        Assert.Equal(2, plan.Marks.Count);
        Assert.Equal([2, 1, 1, 1], list.Select(d => d.Number));
        Assert.Equal(3, plan.Marks[0].Rows.Count);
        Assert.All(plan.Marks, m => Assert.Equal(SheetMark.CloudStyle, m.Style));
    }

    [Fact]
    public void A_pdf_that_cannot_take_marks_is_said_in_plain_words()
    {
        var dir = Fixtures.TempDir();
        var packed = Path.Combine(dir, "packed.pdf");
        System.IO.File.WriteAllText(packed, "%PDF-1.5\n1 0 obj\n<< /Type /XRef >>\nendobj\nstartxref\n9\n%%EOF\n");
        var why = MarkedPdf.Write(packed, Path.Combine(dir, "out.pdf"), TwoMarks());
        Assert.Contains("packed form that the checker does not write yet", why);
        Assert.False(System.IO.File.Exists(Path.Combine(dir, "out.pdf")));
        Assert.StartsWith("The PDF could not be read", MarkedPdf.Write(Path.Combine(dir, "missing.pdf"), Path.Combine(dir, "out.pdf"), TwoMarks()));
    }

    // ---------------- the real sheets ----------------

    private static string? Samples()
    {
        var root = Environment.GetEnvironmentVariable("BIMCHECK_SAMPLES");
        var dir = root is null ? null : Path.Combine(root, "drawingmatch");
        return dir is not null && Directory.Exists(dir) ? dir : null;
    }

    private static ReferenceModel RealModel(string dir) => ReferenceModel.FromJson(System.IO.File.ReadAllText(Path.Combine(dir, Real + ".reference.json")));

    private static DrawingMatchReport RealCompare(string dir, string number, ReferenceModel model, Action<SheetGeometry>? change = null)
    {
        var sheet = PdfSheetReader.Read(Path.Combine(dir, $"P2426-1A1-EBH-DG-{number}.pdf"));
        change?.Invoke(sheet);
        return DrawingModelMatch.Compare(sheet, model, Settings(), new DrawingMatchOptions { Sheet = "P2426-1A1-EBH-DG-" + number, Model = Real, ModelDate = model.ReadAt, ModelDateWord = "collected" });
    }

    [Fact]
    public void Hsr_55119_and_55120_give_the_four_known_differences_and_no_others()
    {
        if (Samples() is not { } dir) return;
        var model = RealModel(dir);

        var a = RealCompare(dir, "55119", model);
        Assert.Equal(DrawingMatchReport.Compared, a.Status);
        Assert.Equal("P2426-1A1-EBH-DM-55001", a.SourceFile);
        Assert.Equal(10, a.Crosses);
        Assert.Equal(0.030, a.MaxError, 3);
        Assert.InRange(a.Scale, 999.5, 1000.5);
        Assert.Equal(3, a.Differences.Count);
        var length = Assert.Single(a.Differences, d => d.Sure);
        Assert.Equal("SKY-PH1A-11_01: the label on the drawing gives a length of 125 m; the model has 120 m. Correct the label or the model so both say the same.", length.Text);
        var levels = Assert.Single(a.Differences, d => d.Subject == "SKY-PH1A-11_01: levels and depth");
        Assert.False(levels.Sure);
        Assert.Equal("CL 2.800, IL 0.340, 2 m deep", levels.OnDrawing);
        Assert.Equal("top 2.694, bottom -0.006, 2.7 m high", levels.InModel);
        var pump = Assert.Single(a.Differences, d => d.Subject == "Pump station: not in the model");
        Assert.False(pump.Sure);
        Assert.Contains("(layer C-STRM-PS)", pump.Text);
        Assert.Contains("The sheet refers to drawing P2426-1A1-EAD-DG-12101 for it", pump.Text);
        Assert.Contains(a.Same, t => t.StartsWith("Structures: 6 ") && t.Contains("MH-18") && t.Contains("MH-20") && t.Contains("MH-21") && t.Contains("PRESSURE BREAK MH") && t.Contains("O-15"));
        Assert.Contains(a.Same, t => t.StartsWith("Symbols: each of the 5 "));
        Assert.Contains(a.Same, t => t.StartsWith("Pipes: 4 ") && t.Contains("CO-86, CO-87, Pipe - (3497), Pipe - (3498)"));
        Assert.Contains(a.Same, t => t.StartsWith("Channels: 1 ") && t.Contains("_015"));
        Assert.Contains(a.Same, t => t.StartsWith("Pipe labels: 3 "));
        Assert.Contains(a.Same, t => t.StartsWith("Channel sections: 14 printed invert levels") && t.Contains("largest difference 0.002 m"));
        Assert.Contains(a.Left, t => t.StartsWith("SKY-PH1A-11_01 is cut by the sheet edge"));
        Assert.StartsWith("The last revision of the sheet is dated 24/12/2026 and the model data was collected on 22/12/2026", a.DateNote);

        var b = RealCompare(dir, "55120", model);
        Assert.Equal(9, b.Crosses);
        Assert.Equal(0.025, b.MaxError, 3);
        var tank = Assert.Single(b.Differences);
        Assert.False(tank.Sure);
        Assert.Equal("MSU-PH1A-12_01: levels and depth", tank.Subject);
        Assert.Equal("CL 0.840, IL -1.660, 2 m deep", tank.OnDrawing);
        Assert.Equal("top 0.960, bottom -1.740, 2.7 m high", tank.InModel);
        Assert.Contains(b.Same, t => t.StartsWith("Structures: 5 ") && t.Contains("MH-01, MH-02, MH-03, O-102(12+715)"));
        Assert.Contains(b.Same, t => t.StartsWith("Pipes: 3 ") && t.Contains("CO-15, CO-21, CO-22"));
        Assert.Contains(b.Same, t => t.StartsWith("Channels: 7 ") && new[] { "_001", "_002", "_003", "_004", "_005", "_007", "_015" }.All(t.Contains));
        Assert.Contains(b.Same, t => t.StartsWith("Channel sections: 21 printed invert levels") && t.Contains("largest difference 0.004 m"));
        Assert.Contains(b.Left, t => t.Contains("JCB_DRA_AL_PR_1A1_014 runs along a pipe"));
    }

    [Fact]
    public void Hsr_planted_errors_are_found_on_the_real_sheets()
    {
        if (Samples() is not { } dir) return;
        RefPart Part(ReferenceModel m, string name) => m.Parts.Single(p => p.Name == name);

        // A manhole 0.6 m away from where it is drawn: said from both sides. 0.4 m: nothing.
        var m = RealModel(dir);
        Part(m, "MH-21").Location![0] += 0.6;
        var r = RealCompare(dir, "55119", m);
        Assert.Equal(5, r.Differences.Count);
        Assert.Single(r.Differences, d => d.Subject == "Manhole drawn, not in the model" && d.Text.Contains("MH-21, is 0."));
        Assert.Single(r.Differences, d => d.Subject == "Structure MH-21: not drawn");
        m = RealModel(dir);
        Part(m, "MH-21").Location![0] += 0.4;
        Assert.Equal(3, RealCompare(dir, "55119", m).Differences.Count);

        // A pipe that is not in the model any more, and one the sheet does not draw.
        m = RealModel(dir);
        m.Parts.Remove(Part(m, "CO-87"));
        r = RealCompare(dir, "55119", m);
        var line = Assert.Single(r.Differences, d => d.Subject == "Pipe line drawn, not in the model");
        Assert.Contains("A pipe line of about 5", line.Text);
        m = RealModel(dir);
        var mh = Part(m, "MH-20").Location!;
        m.Parts.Add(new RefPart { Id = "X", Kind = "Pipe", Name = "NEW-1", Start = [mh[0] + 20, mh[1], 0], End = [mh[0] + 60, mh[1], 0], InnerSize = 1 });
        r = RealCompare(dir, "55119", m);
        Assert.Single(r.Differences, d => d.Subject == "Pipe NEW-1: not drawn");
        Assert.Equal(4, r.Differences.Count);

        // A level 1 cm off, a pipe 5 cm longer, a diameter that is not the drawn one.
        m = RealModel(dir);
        Part(m, "MH-20").Rim += 0.01;
        Part(m, "CO-86").Start![1] -= 0.05;
        Part(m, "Pipe - (3497)").InnerSize = 0.9;
        r = RealCompare(dir, "55119", m);
        var rim = Assert.Single(r.Differences, d => d.Subject == "MH-20: levels");
        Assert.Equal("CL 4.100", rim.OnDrawing);
        Assert.Equal("rim 4.110", rim.InModel);
        Assert.Single(r.Differences, d => d.Subject == "Pipe CO-86: length" && d.OnDrawing == "length 42.61 m");
        Assert.Single(r.Differences, d => d.Subject == "Pipe Pipe - (3497): diameter" && d.Sure && d.OnDrawing == "diameter 800 mm" && d.InModel == "diameter 900 mm");
        Assert.Single(r.Differences, d => d.Subject == "Pipe Pipe - (3497): diameter" && !d.Sure);

        // The invert profile of the channel 2 cm higher: each of the 14 printed inverts differs.
        m = RealModel(dir);
        foreach (var p in m.Alignments.Single(a => a.Name.EndsWith("_015")).Profiles.Where(p => p.Name.Contains("inv") || p.Name.Contains("IL"))) foreach (var q in p.Points) q[1] += 0.02;
        r = RealCompare(dir, "55119", m);
        Assert.Equal(14, r.Differences.Count(d => d.Subject.StartsWith("Channel section CS-") && d.Sure));

        // A channel alignment that is not in the model, and one the sheet does not draw.
        m = RealModel(dir);
        m.Alignments.RemoveAll(a => a.Name.EndsWith("_005"));
        r = RealCompare(dir, "55120", m);
        Assert.Contains(r.Differences, d => d.Subject == "Channel drawn, not in the model");
        m = RealModel(dir);
        var copy = m.Alignments.Single(a => a.Name.EndsWith("_005"));
        m.Alignments.Add(new RefAlignment { Name = "NEW_AL", Points = copy.Points.Select(p => new[] { p[0], p[1], p[2] - 40 }).ToList(), Profiles = copy.Profiles });
        r = RealCompare(dir, "55120", m);
        Assert.Contains(r.Differences, d => d.Subject == "Channel NEW_AL: not drawn");
    }

    /// <summary>
    /// 120 random differences on each real sheet, three times: on labels and beside them. Whatever the sheet looks like,
    /// the check of the finished marks finds nothing, every difference keeps a number and a row in the list, and the
    /// marked PDFs are kept (BIMCHECK_OUT) for the pixel check that is run on them outside these tests.
    /// </summary>
    [Fact]
    public void Hsr_stress_marks_never_touch_a_letter_or_each_other()
    {
        if (Samples() is not { } dir) return;
        var keep = Environment.GetEnvironmentVariable("BIMCHECK_OUT") is { Length: > 0 } o ? Directory.CreateDirectory(Path.Combine(o, "stress")).FullName : null;
        var summary = new List<string>();
        foreach (var number in new[] { "55119", "55120" })
        {
            var source = Path.Combine(dir, $"P2426-1A1-EBH-DG-{number}.pdf");
            var sheet = PdfSheetReader.Read(source);
            var labels = sheet.Texts.Where(t => t.Size >= 5.2 && t.X0 > 110 && t.X0 < 2310 && t.Y0 > 270 && t.Y0 < 1420 && t.Text.Trim().Length > 3).ToList();
            for (int seed = 0; seed < 6; seed++)
            {
                var random = new Random(seed);
                double Gauss(double sd) => sd * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                var list = new List<DrawingDifference>();
                for (int i = 0; i < 40; i++)
                {
                    var t = labels[random.Next(labels.Count)];
                    var c = new SheetLabel { Lines = [t] }.Corners();
                    list.Add(new DrawingDifference { Sure = random.NextDouble() < 0.6, Subject = "Label " + t.Text.Trim(), OnDrawing = "x", InModel = "y", Text = "A difference on the label " + t.Text.Trim() + ".", X = t.Middle.X, Y = t.Middle.Y, Outline = c.SelectMany(q => new[] { q.X, q.Y }).ToArray() });
                }
                for (int i = 0; i < 80; i++)
                {
                    var t = labels[random.Next(labels.Count)];
                    double x = Math.Min(Math.Max(t.X0 + Gauss(60), 120), 2300), y = Math.Min(Math.Max(t.Y0 + Gauss(50), 280), 1410);
                    list.Add(new DrawingDifference { Sure = random.NextDouble() < 0.6, Subject = "Point " + i, OnDrawing = "x", InModel = "y", Text = "A difference at a point.", X = x, Y = y, Outline = [x - 5, y - 5, x + 5, y - 5, x + 5, y + 5, x - 5, y + 5] });
                }
                var plan = SheetMarks.Build(sheet, list, [100, 62, 2325, 1470], "Stress test " + number, "120 random differences, seed " + seed + ".");
                Assert.Empty(plan.Problems);
                Assert.Empty(SheetMarks.Check(plan, sheet));
                Assert.All(list, d => Assert.Contains(plan.Marks, m => m.Number == d.Number));
                Assert.Equal(120, plan.Marks.Sum(m => m.Rows.Count));
                int placed = plan.Marks.Count(m => m.Placed);
                Assert.True(placed >= plan.Marks.Count * 0.9, $"{placed} of {plan.Marks.Count} placed");
                // No leader longer than the search reaches.
                Assert.All(plan.Marks.Where(m => m.Placed), m => Assert.True(Math.Sqrt(Math.Pow(m.End.X - m.Tip.X, 2) + Math.Pow(m.End.Y - m.Tip.Y, 2)) < 340));
                summary.Add($"{number} seed {seed}: {plan.Marks.Count} numbers, {plan.Marks.Count(m => m.Style == SheetMark.CloudStyle)} with a cloud, {plan.Marks.Count(m => m.Style == SheetMark.DotStyle)} with a dot, {plan.Marks.Count - placed} in the list only, {plan.TakenOff.Count} taken off by the check, list pages {MarkedPdf.ListPageCount(plan)}");
                if (keep is not null) Assert.Null(MarkedPdf.Write(source, Path.Combine(keep, $"stress {number} seed {seed}.pdf"), plan));
            }
        }
        if (keep is not null) System.IO.File.WriteAllLines(Path.Combine(keep, "summary.txt"), summary);
    }

    [Fact]
    public void Hsr_sheets_that_cannot_be_compared_say_why()
    {
        if (Samples() is not { } dir) return;
        var model = RealModel(dir);
        Assert.Equal(DrawingMatchReport.NotCompared, RealCompare(dir, "55119", model, s => s.HasLayers = false).Status);
        // The grid layer switched off: nothing to place the sheet with.
        var r = RealCompare(dir, "55119", model, s => s.Paths.RemoveAll(p => p.Short == "Grid line"));
        Assert.Equal(DrawingMatchReport.NotPlaced, r.Status);
        Assert.StartsWith("No coordinate grid was found on the sheet", r.Reason);
        // A sheet that is not drawn from this model.
        var other = DrawingModelMatch.Compare(PdfSheetReader.Read(Path.Combine(dir, "P2426-1A1-EBH-DG-55119.pdf")), model, Settings(), new DrawingMatchOptions { Sheet = "S", Model = "P2426-1A1-EBH-DD-55002" });
        Assert.Equal(DrawingMatchReport.OtherModel, other.Status);
    }

    [Fact]
    public void Hsr_folder_check_compares_the_sheets_with_the_model_checked_in_the_same_run()
    {
        if (Samples() is not { } dir) return;
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review")).FullName;
        System.IO.File.WriteAllText(Path.Combine(folder, Real + ".dwg"), "model");
        foreach (var n in new[] { "55119", "55120" }) System.IO.File.Copy(Path.Combine(dir, $"P2426-1A1-EBH-DG-{n}.pdf"), Path.Combine(folder, $"P2426-1A1-EBH-DG-{n}.pdf"));
        var rules = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var checks = ModelCheckSet.Load(rules, SplashScreenTests.Midp(root));
        var files = FolderReview.Find(folder, false, [".dwg", ".pdf"]).Select(f => (f, FolderReview.LooksLikeDrawing(f, checks.Profile))).ToList();
        Assert.Equal(2, files.Count(f => f.Item2));
        var run = FolderReview.Start(Path.Combine(root, "runs"), folder, files, null);
        run.CompareExports = false;
        var logs = new List<string>();
        run.CheckAll(checks, (p, tell) =>
        {
            var snapshot = SplashScreenTests.Model(_ => { });
            snapshot.FileName = Path.GetFileNameWithoutExtension(p);
            snapshot.SavedAt = new DateTime(2026, 12, 22, 18, 0, 0);
            snapshot.Reference = RealModel(dir);
            return snapshot;
        }, p => PdfDrawingReader.Read(p, checks.Profile), () => false, (_, _, _, _) => { }, log: logs.Add);

        Assert.True(System.IO.File.Exists(Path.Combine(run.Folder, Real + " - model data.json")));
        var e119 = run.Entries.Single(e => e.Drawing && e.Paths.Any(p => p.Contains("55119")));
        var found = e119.Lines.Where(l => l.Part == DrawingMatchOutput.Part && l.Finding).ToList();
        Assert.Equal(3, found.Count);
        Assert.Single(found, l => System.Text.RegularExpressions.Regex.IsMatch(l.Text, @"^Drawing against model P2426-1A1-EBH-DD-55001, No\. \d+ on the marked PDF: SKY-PH1A-11_01: the label on the drawing gives a length of 125 m"));
        Assert.Equal(2, found.Count(l => System.Text.RegularExpressions.Regex.IsMatch(l.Text, @"^Drawing against model P2426-1A1-EBH-DD-55001, No\. \d+ on the marked PDF \(team to confirm\): ")));
        // The status of every sheet, in the list and in the log.
        Assert.Equal("3 differences", e119.Match);
        Assert.StartsWith("1 sure, 2 for the team to confirm.", e119.MatchWhy);
        Assert.Contains(logs, t => t.StartsWith("Folder check, drawing against model, P2426-1A1-EBH-DG-55119: 3 differences."));
        Assert.Contains(logs, t => t.StartsWith("Folder check, drawing against model, P2426-1A1-EBH-DG-55120: 1 difference."));
        // The marks were looked at once more after they were placed: nothing touches a letter or another mark, and none was taken off.
        Assert.Equal(2, logs.Count(t => t.Contains("marked PDF of") && t.EndsWith("Check of the marks: none touches a letter of the sheet or another mark.")));
        Assert.DoesNotContain(logs, t => t.Contains("taken off the sheet"));
        Assert.DoesNotContain(logs, t => t.Contains("marked PDF of") && !t.Contains(" 0 in the list only."));
        Assert.Contains(e119.Notes, n => n.StartsWith("Drawing against model: The last revision of the sheet is dated 24/12/2026 and the model data was saved on 22/12/2026"));
        // The page and the point of each difference stay in the results of the run.
        var kept = Assert.Single(e119.Matches!);
        Assert.All(kept.Differences, d => { Assert.Equal(1, d.Page); Assert.True(d.X > 0 && d.Y > 0 && d.Outline.Length >= 6 && d.Easting > 246000); });
        var state = System.IO.File.ReadAllText(Path.Combine(run.Folder, FolderReview.StateFile));
        Assert.Contains("\"matches\"", state);
        Assert.Contains("\"outline\"", state);

        // The marked copy: the sheet untouched, on the plan only clouds and number discs, the words on a list page at the end.
        Assert.NotNull(e119.Picture);
        var marked = System.IO.File.ReadAllBytes(Path.Combine(run.Folder, e119.Picture!));
        var original = System.IO.File.ReadAllBytes(Path.Combine(folder, "P2426-1A1-EBH-DG-55119.pdf"));
        Assert.True(marked.AsSpan(0, original.Length).SequenceEqual(original));
        using (var doc = UglyToad.PdfPig.PdfDocument.Open(marked))
        {
            Assert.Equal(2, doc.NumberOfPages);
            var notes = doc.GetPage(1).ExperimentalAccess.GetAnnotations().ToList();
            int numbers = kept.Differences.Select(d => d.Number).Distinct().Count();
            Assert.Equal(numbers, notes.Count(a => a.Type.ToString() == "Circle"));
            Assert.Equal(numbers, notes.Count(a => a.Type.ToString() == "Link"));
            Assert.Contains(notes, a => a.Type.ToString() == "Circle" && a.Content is { } c && c.Contains("SKY-PH1A-11_01"));
            Assert.DoesNotContain(notes, a => a.Content is { } c && c.StartsWith("DRAWING AGAINST MODEL CHECK"));
            var list = string.Join(" ", doc.GetPage(2).GetWords().Select(w => w.Text));
            Assert.Contains("Drawing against model: P2426-1A1-EBH-DG-55119", list);
            Assert.Contains("Compared with model P2426-1A1-EBH-DD-55001, saved 22 Dec 2026.", list);
            Assert.Contains("the label on the drawing gives a length of 125 m; the model has 120", list);
            Assert.Contains("Team to confirm", list);
        }
        var e120 = run.Entries.Single(e => e.Drawing && e.Paths.Any(p => p.Contains("55120")));
        Assert.Single(e120.Lines, l => l.Part == DrawingMatchOutput.Part && l.Finding);

        // The Excel of the drawings has the sheet with the same numbers.
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, "Drawings - findings.xlsx"));
        var ws = book.Worksheet("Drawing against model");
        var texts = ws.RangeUsed()!.Rows().Select(row => string.Join("|", row.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(texts, t => System.Text.RegularExpressions.Regex.IsMatch(t, @"P2426-1A1-EBH-DG-55119\|\d+\|Differs\|SKY-PH1A-11_01: length\|length 125 m\|length 120 m"));
        var status = book.Worksheet("Against model - status").RangeUsed()!.Rows().Select(row => string.Join("|", row.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(status, t => t.StartsWith("P2426-1A1-EBH-DG-55119|PDF|3 differences|1 sure, 2 for the team to confirm.|P2426-1A1-EBH-DD-55001|1|2|P2426-1A1-EBH-DG-55119 - marked.pdf"));
        Assert.Contains(status, t => t.StartsWith("P2426-1A1-EBH-DG-55120|PDF|1 difference|"));
        Assert.Equal(3, texts.Count(t => t.Contains("|Team to confirm|")));
        Assert.Contains(texts, t => t.Contains("placed on the model from 10 grid crosses"));

        // The comment for ACC is made of what is ticked, as for every other check.
        foreach (var l in found) l.Ticked = true;
        Assert.Contains(" on the marked PDF", e119.Comment());

        // A copy of what the run wrote, to look at (only when BIMCHECK_OUT names a folder).
        if (Environment.GetEnvironmentVariable("BIMCHECK_OUT") is { Length: > 0 } keep)
        {
            var to = Directory.CreateDirectory(Path.Combine(keep, "drawing against model")).FullName;
            foreach (var f in Directory.GetFiles(run.Folder).Where(f => f.EndsWith("marked.pdf") || f.EndsWith(".xlsx"))) System.IO.File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            System.IO.File.WriteAllLines(Path.Combine(to, "log.txt"), logs);
            foreach (var e in new[] { e119, e120 })
            {
                foreach (var l in e.Lines.Where(l => l.Part == DrawingMatchOutput.Part)) l.Ticked = true;
                System.IO.File.WriteAllText(Path.Combine(to, e.Name + " - text for ACC.txt"), e.Comment());
            }
        }
    }

    [Fact]
    public void A_drawing_checked_without_its_model_says_that_the_model_is_needed()
    {
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review")).FullName;
        const string sheet = "P2426-1B1-EUT-DG-49100";
        System.IO.File.WriteAllBytes(Path.Combine(folder, sheet + ".pdf"), SmallPdf());
        var rules = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var checks = ModelCheckSet.Load(rules, SplashScreenTests.Midp(root));
        var run = FolderReview.Start(Path.Combine(root, "runs"), folder, [(Path.Combine(folder, sheet + ".pdf"), true)], null);
        run.CheckAll(checks, (p, tell) => throw new InvalidOperationException(), p => PdfDrawingReader.Read(p, checks.Profile), () => false, (_, _, _, _) => { });
        var e = Assert.Single(run.Entries);
        Assert.Contains(e.Notes, n => n == "Drawing against model: not compared. No 3D model was checked in this run. Tick the model together with its drawings and check again.");
        // The status of the sheet says the same, in the window and in the Excel.
        Assert.Equal("Not compared", e.Match);
        Assert.StartsWith("No 3D model was checked in this run.", e.MatchWhy);
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, "Drawings - findings.xlsx"));
        var rows = book.Worksheet("Against model - status").RangeUsed()!.Rows().Select(row => string.Join("|", row.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(rows, t => t.StartsWith(sheet + "|PDF|Not compared|No 3D model was checked in this run."));
        Assert.DoesNotContain(e.Lines, l => l.Part == DrawingMatchOutput.Part);
    }
}
