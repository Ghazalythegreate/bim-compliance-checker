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
    public static List<(string Text, bool Finding)> Lines(DrawingMatchReport r, MarkPlan? plan = null)
    {
        // A difference with no free place near it is in the list of the marked PDF only.
        string End(DrawingDifference d) => plan?.Marks.FirstOrDefault(m => m.Number == d.Number) is { Placed: false } ? " (No mark on the sheet, there is no free place near it: see No. " + d.Number.ToString(Inv) + " in the list of the marked PDF.)" : "";
        var list = new List<(string, bool)>();
        if (!r.WasCompared) { list.Add(($"Not compared with model {r.Model}: {r.Reason}", false)); return list; }
        foreach (var d in r.Differences) list.Add(($"Drawing against model {r.Model}, No. {d.Number} on the marked PDF{(d.Sure ? "" : " (team to confirm)")}: {d.Text}{End(d)}", true));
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
        x.Notes.Add($"Checked {DateTime.Now:yyyy-MM-dd HH:mm} with {ToolVersion.Name}. The numbers are the ones of the number discs on the marked copy of each PDF, and of the list on its last pages. Items that are close together share one number. Pink: the drawing and the model differ. Orange, dashed: a point for the team to confirm.");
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

    /// <summary>
    /// The marks for the copy of the PDF, for all the models drawn on the sheet together. Gives every difference the
    /// number of its mark: differences that are close together share one number.
    /// </summary>
    public static MarkPlan Plan(string sheetName, IReadOnlyList<DrawingMatchReport> reports, SheetGeometry sheet)
    {
        var compared = reports.Where(r => r.WasCompared).ToList();
        var views = compared.Select(r => r.View).Where(v => v.Length == 4).ToList();
        double[] view = views.Count == 0 ? [] : [views.Min(v => v[0]), views.Min(v => v[1]), views.Max(v => v[2]), views.Max(v => v[3])];
        var plan = SheetMarks.Build(sheet, compared.SelectMany(r => r.Differences).ToList(), view, "Drawing against model: " + sheetName, string.Join(" ", compared.Select(Heading)));
        // The lists everywhere run in the order of the numbers.
        foreach (var r in compared) r.Differences = r.Differences.OrderBy(d => d.Number).ToList();
        return plan;
    }

    /// <summary>The sheet of the Excel with one row for every drawing: compared or not, and why not.</summary>
    public static XlsxSheet StatusSheet(IEnumerable<(string Drawing, string Files, string Status, string Why, string Models, int Sure, int ToConfirm, string Marked)> rows)
    {
        var x = new XlsxSheet
        {
            Name = "Against model - status", Title = "Drawing against model: the status of every sheet",
            Columns = [("Drawing", 32), ("Files", 12), ("Status", 22), ("Why, and what to do", 110), ("Compared with model", 34), ("Differences (sure)", 12), ("Team to confirm", 12), ("Marked PDF", 44)],
        };
        x.Notes.Add($"Checked {DateTime.Now:yyyy-MM-dd HH:mm} with {ToolVersion.Name}. One row for every drawing of the review. Yellow: the sheet was not compared with a model.");
        foreach (var r in rows)
        {
            x.Add(r.Drawing, r.Files, r.Status, r.Why, r.Models, r.Status == NotComparedWord ? "" : r.Sure, r.Status == NotComparedWord ? "" : r.ToConfirm, r.Marked);
            if (r.Status == NotComparedWord) x.Mark(2);
        }
        return x;
    }

    public const string NotComparedWord = "Not compared", SameWord = "Same as the model";

    private static (double X0, double Y0, double X1, double Y1) Bounds(double[] outline, double grow)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        for (int i = 0; i + 1 < outline.Length; i += 2) { x0 = Math.Min(x0, outline[i]); x1 = Math.Max(x1, outline[i]); y0 = Math.Min(y0, outline[i + 1]); y1 = Math.Max(y1, outline[i + 1]); }
        return (x0 - grow, y0 - grow, x1 + grow, y1 + grow);
    }
}
