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
        var marks = DrawingMatchOutput.Marks(r, sheet, out var legend);
        Assert.Equal(r.Differences.Select(d => d.Number), marks.Select(m => m.Number));
        Assert.StartsWith("DRAWING AGAINST MODEL CHECK: P-1A1-EBH-DG-00100", legend.Lines[0]);
        // Note boxes do not lie on each other.
        for (int i = 0; i < marks.Count; i++)
            for (int j = i + 1; j < marks.Count; j++)
                Assert.False(marks[i].NoteX < marks[j].NoteX + marks[j].NoteWidth && marks[j].NoteX < marks[i].NoteX + marks[i].NoteWidth && marks[i].NoteY < marks[j].NoteY + marks[j].NoteHeight && marks[j].NoteY < marks[i].NoteY + marks[i].NoteHeight);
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

    private static List<SheetMark> TwoMarks() =>
    [
        new SheetMark { Number = 1, Sure = true, Outline = [100, 100, 200, 100, 200, 160, 100, 160], NoteX = 240, NoteY = 100, NoteWidth = 285, NoteHeight = MarkedPdf.NoteHeight(3), Lines = ["Tank: length", "Drawing: 125 m", "Model: 120 m"], Text = "The label gives 125 m (Ø); the model has 120 m." },
        new SheetMark { Number = 2, Sure = false, Outline = [600, 400, 700, 400, 700, 500, 600, 500], NoteX = 740, NoteY = 400, NoteWidth = 285, NoteHeight = MarkedPdf.NoteHeight(2), Lines = ["Pump station", "Team to confirm"], Text = "Team to confirm." },
    ];

    [Fact]
    public void The_marked_copy_keeps_the_sheet_as_it_is_and_adds_the_marks_as_comments()
    {
        var pdf = SmallPdf();
        var marked = MarkedPdf.Add(pdf, 1, TwoMarks(), (20, 20, 520, new List<string> { "DRAWING AGAINST MODEL CHECK: S", "Compared with model M." }));
        // The original file is the start of the copy, byte for byte: nothing of the sheet is redrawn.
        Assert.True(marked.AsSpan(0, pdf.Length).SequenceEqual(pdf));
        using var doc = UglyToad.PdfPig.PdfDocument.Open(marked);
        Assert.Equal(1, doc.NumberOfPages);
        var notes = doc.GetPage(1).ExperimentalAccess.GetAnnotations().ToList();
        Assert.Equal(1 + 2 * 3 + 1, notes.Count); // the one it had, cloud + line + note for each mark, the legend
        Assert.Contains(notes, a => a.Content == "kept");
        Assert.Contains(notes, a => a.Content == "1. The label gives 125 m (Ø); the model has 120 m." && a.Type.ToString() == "Polygon");
        Assert.Contains(notes, a => a.Type.ToString() == "FreeText" && a.Content!.StartsWith("DRAWING AGAINST MODEL CHECK"));

        // Marking the marked copy again replaces the marks: they do not pile up.
        var again = MarkedPdf.Add(marked, 1, TwoMarks().Take(1).ToList(), null);
        using var doc2 = UglyToad.PdfPig.PdfDocument.Open(again);
        Assert.Equal(1 + 3, doc2.GetPage(1).ExperimentalAccess.GetAnnotations().Count());
    }

    [Fact]
    public void A_pdf_that_cannot_take_marks_is_said_in_plain_words()
    {
        var dir = Fixtures.TempDir();
        var packed = Path.Combine(dir, "packed.pdf");
        System.IO.File.WriteAllText(packed, "%PDF-1.5\n1 0 obj\n<< /Type /XRef >>\nendobj\nstartxref\n9\n%%EOF\n");
        var why = MarkedPdf.Write(packed, Path.Combine(dir, "out.pdf"), 1, TwoMarks());
        Assert.Contains("packed form that the checker does not write yet", why);
        Assert.False(System.IO.File.Exists(Path.Combine(dir, "out.pdf")));
        Assert.StartsWith("The PDF could not be read", MarkedPdf.Write(Path.Combine(dir, "missing.pdf"), Path.Combine(dir, "out.pdf"), 1, TwoMarks()));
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
        run.CheckAll(checks, (p, tell) =>
        {
            var snapshot = SplashScreenTests.Model(_ => { });
            snapshot.FileName = Path.GetFileNameWithoutExtension(p);
            snapshot.SavedAt = new DateTime(2026, 12, 22, 18, 0, 0);
            snapshot.Reference = RealModel(dir);
            return snapshot;
        }, p => PdfDrawingReader.Read(p, checks.Profile), () => false, (_, _, _, _) => { });

        Assert.True(System.IO.File.Exists(Path.Combine(run.Folder, Real + " - model data.json")));
        var e119 = run.Entries.Single(e => e.Drawing && e.Paths.Any(p => p.Contains("55119")));
        var found = e119.Lines.Where(l => l.Part == DrawingMatchOutput.Part && l.Finding).ToList();
        Assert.Equal(3, found.Count);
        Assert.StartsWith("Drawing against model P2426-1A1-EBH-DD-55001, No. 1 on the marked PDF: SKY-PH1A-11_01", found[0].Text);
        Assert.StartsWith("Drawing against model P2426-1A1-EBH-DD-55001, No. 2 on the marked PDF (team to confirm): ", found[1].Text);
        Assert.Contains(e119.Notes, n => n.StartsWith("Drawing against model: The last revision of the sheet is dated 24/12/2026 and the model data was saved on 22/12/2026"));
        // The page and the point of each difference stay in the results of the run.
        var kept = Assert.Single(e119.Matches!);
        Assert.All(kept.Differences, d => { Assert.Equal(1, d.Page); Assert.True(d.X > 0 && d.Y > 0 && d.Outline.Length >= 6 && d.Easting > 246000); });
        var state = System.IO.File.ReadAllText(Path.Combine(run.Folder, FolderReview.StateFile));
        Assert.Contains("\"matches\"", state);
        Assert.Contains("\"outline\"", state);

        // The marked copy: the sheet untouched, three clouds with their notes and the legend added.
        Assert.NotNull(e119.Picture);
        var marked = System.IO.File.ReadAllBytes(Path.Combine(run.Folder, e119.Picture!));
        var original = System.IO.File.ReadAllBytes(Path.Combine(folder, "P2426-1A1-EBH-DG-55119.pdf"));
        Assert.True(marked.AsSpan(0, original.Length).SequenceEqual(original));
        using (var doc = UglyToad.PdfPig.PdfDocument.Open(marked))
        {
            var notes = doc.GetPage(1).ExperimentalAccess.GetAnnotations().ToList();
            Assert.Equal(3, notes.Count(a => a.Type.ToString() == "Polygon"));
            Assert.Contains(notes, a => a.Content is { } c && c.StartsWith("1. ") && c.Contains("SKY-PH1A-11_01"));
            Assert.Contains(notes, a => a.Content is { } c && c.StartsWith("DRAWING AGAINST MODEL CHECK: P2426-1A1-EBH-DG-55119"));
        }
        var e120 = run.Entries.Single(e => e.Drawing && e.Paths.Any(p => p.Contains("55120")));
        Assert.Single(e120.Lines, l => l.Part == DrawingMatchOutput.Part && l.Finding);

        // The Excel of the drawings has the sheet with the same numbers.
        using var book = new ClosedXML.Excel.XLWorkbook(Path.Combine(run.Folder, "Drawings - findings.xlsx"));
        var ws = book.Worksheet("Drawing against model");
        var texts = ws.RangeUsed()!.Rows().Select(row => string.Join("|", row.Cells().Select(c => c.GetString()))).ToList();
        Assert.Contains(texts, t => t.Contains("P2426-1A1-EBH-DG-55119|1|Differs|SKY-PH1A-11_01: length|length 125 m|length 120 m"));
        Assert.Equal(3, texts.Count(t => t.Contains("|Team to confirm|")));
        Assert.Contains(texts, t => t.Contains("placed on the model from 10 grid crosses"));

        // The comment for ACC is made of what is ticked, as for every other check.
        foreach (var l in found) l.Ticked = true;
        Assert.Contains("No. 1 on the marked PDF", e119.Comment());

        // A copy of what the run wrote, to look at (only when BIMCHECK_OUT names a folder).
        if (Environment.GetEnvironmentVariable("BIMCHECK_OUT") is { Length: > 0 } keep)
        {
            var to = Directory.CreateDirectory(Path.Combine(keep, "drawing against model")).FullName;
            foreach (var f in Directory.GetFiles(run.Folder).Where(f => f.EndsWith("marked.pdf") || f.EndsWith("Drawings - findings.xlsx"))) System.IO.File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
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
        Assert.Contains(e.Notes, n => n == "Drawing against model: not compared, because no 3D model was checked in this run. Tick the model together with its drawings.");
        Assert.DoesNotContain(e.Lines, l => l.Part == DrawingMatchOutput.Part);
    }
}
