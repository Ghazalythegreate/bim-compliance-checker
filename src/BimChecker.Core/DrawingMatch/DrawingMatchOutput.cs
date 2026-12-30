using System.Globalization;
using System.Text;
using BimChecker.Core.Registers;

namespace BimChecker.Core.DrawingMatch;

/// <summary>
/// How the differences between a sheet and its model are shared: a marked copy of the PDF (numbered clouds), an Excel
/// sheet with the same numbers, and a short text per sheet for ACC. The three always carry the same numbers.
/// </summary>
public static class DrawingMatchOutput
{
    public const string Part = "Drawing against model";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The line that says what was compared with what.</summary>
    public static string Heading(DrawingMatchReport r) =>
        $"Compared with model {r.Model}" + (r.ModelDate is { } d ? $", {r.ModelDateWord} {d.ToString("d MMM yyyy", Inv)}" : "") + ".";

    /// <summary>One plain line per result, for the list of the folder check (and for ACC).</summary>
    public static List<(string Text, bool Finding)> Lines(DrawingMatchReport r)
    {
        var list = new List<(string, bool)>();
        if (!r.WasCompared) { list.Add(($"Not compared with model {r.Model}: {r.Reason}", false)); return list; }
        foreach (var d in r.Differences) list.Add(($"Drawing against model {r.Model}, No. {d.Number} on the marked PDF{(d.Sure ? "" : " (team to confirm)")}: {d.Text}", true));
        if (r.Differences.Count == 0) list.Add(($"The drainage on the sheet is the same as model {r.Model}: nothing missing, nothing extra, and the printed values that were compared are the same.", false));
        return list;
    }

    /// <summary>The short text for ACC: the differences by number, then one line on what matches.</summary>
    public static string AccText(DrawingMatchReport r)
    {
        var sb = new StringBuilder();
        sb.Append(r.Sheet).Append(": drawing against model ").Append(r.Model).Append("\r\n");
        if (!r.WasCompared) return sb.Append("Not compared: ").Append(r.Reason).Append("\r\n").ToString();
        if (r.Differences.Count == 0) sb.Append("No differences: what is drawn is the same as the model, and the printed values that were compared are the same.\r\n");
        else
        {
            int sure = r.Differences.Count(d => d.Sure), ask = r.Differences.Count - sure;
            sb.Append($"{Count(r.Differences.Count, "difference")}, numbered as on the marked PDF ({sure} sure, {ask} for the team to confirm):\r\n");
            foreach (var d in r.Differences) sb.Append($"{d.Number}. {(d.Sure ? "" : "To confirm. ")}{d.Text}\r\n");
        }
        if (r.Differences.Count > 0) sb.Append("Everything else that was compared is the same as the model. The Excel file lists what was compared and what was not.\r\n");
        if (r.DateNote is not null) sb.Append(r.DateNote).Append("\r\n");
        return sb.ToString();
    }

    private static string Count(int n, string word) => n + " " + word + (n == 1 ? "" : "s");

    /// <summary>The Excel sheet: one row per difference with the number of its cloud, then what matched and what was left out.</summary>
    public static XlsxSheet Sheet(IEnumerable<DrawingMatchReport> reports)
    {
        var x = new XlsxSheet
        {
            Name = "Drawing against model", Title = "Drawings against their 3D models (layout plans)",
            Columns = [("Drawing", 30), ("No on the marked PDF", 12), ("Result", 18), ("What", 34), ("On the drawing", 44), ("In the model", 44), ("What was found and what to do", 100), ("Model", 30), ("Page", 6), ("X on the page (pt)", 12), ("Y on the page (pt)", 12), ("Easting", 13), ("Northing", 13), ("Team reply", 24)],
        };
        x.Notes.Add($"Checked {DateTime.Now:yyyy-MM-dd HH:mm} with {ToolVersion.Name}. The numbers are the ones of the clouds on the marked copy of each PDF. Solid pink cloud: the drawing and the model differ. Dashed orange cloud: a point for the team to confirm.");
        x.Notes.Add("X and Y are measured in PDF points (1/72 inch) from the top left corner of the page. Yellow: a point for the team to confirm.");
        foreach (var r in reports)
        {
            if (!r.WasCompared) { x.Add(r.Sheet, "", "Not compared", r.Status, "", "", r.Reason, r.Model, "", "", "", "", "", ""); continue; }
            foreach (var d in r.Differences)
            {
                x.Add(r.Sheet, d.Number, d.Sure ? "Differs" : "Team to confirm", d.Subject, d.OnDrawing, d.InModel, d.Text, r.Model, d.Page, d.X, d.Y, d.Easting, d.Northing, "");
                if (!d.Sure) x.Mark(2);
            }
            foreach (var t in r.Same) x.Add(r.Sheet, "", "Same", "", "", "", t, r.Model, "", "", "", "", "", "");
            foreach (var t in r.Left) x.Add(r.Sheet, "", "Not compared", "", "", "", t, r.Model, "", "", "", "", "", "");
            x.Add(r.Sheet, "", "How it was placed", "", "", "", $"The sheet was placed on the model from {r.Crosses} grid crosses with their printed E and N values: scale 1:{r.Scale.ToString("0", Inv)}, largest misfit {r.MaxError.ToString("0.000", Inv)} m. The drainage is drawn from the attached file {r.SourceFile}.", r.Model, "", "", "", "", "", "");
            if (r.DateNote is not null) x.Add(r.Sheet, "", "Dates", "", "", "", r.DateNote, r.Model, "", "", "", "", "", "");
        }
        return x;
    }

    /// <summary>The marks for the copy of the PDF: each cloud with a note box put where the sheet is emptiest near it.</summary>
    public static List<SheetMark> Marks(DrawingMatchReport r, SheetGeometry sheet, out (double X, double Y, double Width, List<string> Lines) legend)
    {
        const double width = 285, cell = 20;
        // How much is drawn where: the note boxes go where the sheet is emptiest.
        var busy = new Dictionary<(int, int), int>();
        foreach (var p in sheet.Paths)
        {
            var b = p.Box;
            var key = ((int)((b.X0 + b.X1) / 2 / cell), (int)((b.Y0 + b.Y1) / 2 / cell));
            busy[key] = (busy.TryGetValue(key, out var had) ? had : 0) + 1;
        }
        foreach (var t in sheet.Texts)
        {
            var key = ((int)(t.Middle.X / cell), (int)(t.Middle.Y / cell));
            busy[key] = (busy.TryGetValue(key, out var had) ? had : 0) + 20;
        }
        int Busy(double x0, double y0, double x1, double y1)
        {
            int n = 0;
            for (int i = (int)(x0 / cell); i <= (int)(x1 / cell); i++)
                for (int j = (int)(y0 / cell); j <= (int)(y1 / cell); j++) n += busy.TryGetValue((i, j), out var c) ? c : 0;
            return n;
        }
        double vx0 = r.View.Length == 4 ? r.View[0] : 0, vy0 = r.View.Length == 4 ? r.View[1] : 0, vx1 = r.View.Length == 4 ? r.View[2] : r.PageWidth, vy1 = r.View.Length == 4 ? r.View[3] : r.PageHeight;
        var taken = new List<(double X0, double Y0, double X1, double Y1)>();
        foreach (var d in r.Differences) taken.Add(Bounds(d.Outline, 10));
        bool Free(double x0, double y0, double x1, double y1) => x0 >= vx0 + 12 && y0 >= vy0 + 12 && x1 <= vx1 - 12 && y1 <= vy1 - 12 && !taken.Any(t => x0 < t.X1 && x1 > t.X0 && y0 < t.Y1 && y1 > t.Y0);

        var marks = new List<SheetMark>();
        foreach (var d in r.Differences)
        {
            var lines = new List<string>();
            lines.AddRange(MarkedPdf.Wrap(d.Subject, width - 30, bold: true));
            lines.AddRange(MarkedPdf.Wrap("Drawing: " + d.OnDrawing, width - 30));
            lines.AddRange(MarkedPdf.Wrap("Model: " + d.InModel, width - 30));
            if (d.Note is not null) lines.AddRange(MarkedPdf.Wrap(d.Note, width - 30));
            if (!d.Sure) lines.AddRange(MarkedPdf.Wrap("Team to confirm", width - 30));
            double h = MarkedPdf.NoteHeight(lines.Count);
            var b = Bounds(d.Outline, 0);
            (double X, double Y)? best = null; double score = double.MaxValue;
            foreach (double gap in new[] { 30.0, 70, 120, 180, 260 })
                foreach (var (x, y) in new[] { (b.X1 + gap, b.Y0), (b.X0 - gap - width, b.Y0), (b.X0, b.Y1 + gap), (b.X0, b.Y0 - gap - h), (b.X1 + gap, b.Y1 + gap * 0.5), (b.X1 + gap, b.Y0 - gap * 0.5 - h), (b.X0 - gap - width, b.Y1 + gap * 0.5), (b.X0 - gap - width, b.Y0 - gap * 0.5 - h) })
                {
                    if (!Free(x - 12, y - 2, x + width + 2, y + h + 2)) continue;
                    double sc = Busy(x, y, x + width, y + h) + gap * 0.5;
                    if (sc < score) { score = sc; best = (x, y); }
                }
            // Nowhere free near it: next to the cloud anyway, inside the page.
            var at = best ?? (Math.Min(Math.Max(b.X1 + 30, 12), r.PageWidth - width - 12), Math.Min(Math.Max(b.Y0, 12), r.PageHeight - h - 12));
            taken.Add((at.X - 12, at.Y - 2, at.X + width + 2, at.Y + h + 2));
            marks.Add(new SheetMark { Number = d.Number, Sure = d.Sure, Outline = d.Outline, NoteX = at.X, NoteY = at.Y, NoteWidth = width, NoteHeight = h, Lines = lines, Text = d.Text });
        }

        // The legend box: in the emptiest corner of the view.
        var head = new List<string> { "DRAWING AGAINST MODEL CHECK: " + r.Sheet, Heading(r) };
        if (r.Differences.Count == 0) head.Add("No differences found in what was compared.");
        double lw = Math.Max(520, head.Max(t => MarkedPdf.TextWidth(t, 11.5, true)) + 20), lh = 15 * head.Count + 36;
        (double X, double Y) corner = (vx0 + 20, vy0 + 20); double low = double.MaxValue;
        foreach (var (x, y) in new[] { (vx0 + 20, vy0 + 20), (vx1 - lw - 20, vy0 + 20), (vx0 + 20, vy1 - lh - 20), (vx1 - lw - 20, vy1 - lh - 20), ((vx0 + vx1 - lw) / 2, vy0 + 20), ((vx0 + vx1 - lw) / 2, vy1 - lh - 20) })
        {
            if (taken.Any(t => x < t.X1 && x + lw > t.X0 && y < t.Y1 && y + lh > t.Y0)) continue;
            int sc = Busy(x, y, x + lw, y + lh);
            if (sc < low) { low = sc; corner = (x, y); }
        }
        legend = (corner.X, corner.Y, lw, head);
        return marks;
    }

    private static (double X0, double Y0, double X1, double Y1) Bounds(double[] outline, double grow)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        for (int i = 0; i + 1 < outline.Length; i += 2) { x0 = Math.Min(x0, outline[i]); x1 = Math.Max(x1, outline[i]); y0 = Math.Min(y0, outline[i + 1]); y1 = Math.Max(y1, outline[i + 1]); }
        return (x0 - grow, y0 - grow, x1 + grow, y1 + grow);
    }
}
