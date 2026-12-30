using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Drawings;

/// <summary>A piece of text on a PDF page (a whole value, or one letter when the PDF was written that way): fractions of the page from its top-left corner, Y on the base line.</summary>
public readonly struct PdfText
{
    public PdfText(string text, double x0, double x1, double y) { Text = text; X0 = x0; X1 = x1; Y = y; }
    public string Text { get; }
    public double X0 { get; }
    public double X1 { get; }
    public double Y { get; }
}

/// <summary>
/// Reads the title block off a PDF page by position: the profile (titleBlock.pdf) says where each box is on the sheet,
/// and the printed labels (DRAWING TITLE, SHEET No...) line the boxes up with this page, so margins, a scaled plot or a
/// page turned on its side do not matter. The fields get the names of the DWG attributes, so the same rules check both.
/// </summary>
public static class PdfTitleBlock
{
    private const double SameLine = 0.0022;

    public static SnapshotElement? Read(IReadOnlyList<PdfText> page, ProjectProfile profile, string sheetName, out string? note)
    {
        note = null;
        if (profile.Get("$profile.titleBlock.pdf") is not JsonObject layout || layout["labels"] is not JsonObject labels || layout["boxes"] is not JsonObject boxes)
        { note = "The project profile does not say where the title block boxes are on a PDF (titleBlock.pdf)."; return null; }
        if (page.Sum(t => t.Text.Trim().Length) < 20)
        { note = "This PDF has no readable text (it may be a scan, or plotted as lines)."; return null; }

        // The page as it is, then turned: the way round that shows the most labels wins.
        List<PdfText>? text = null; Fit? fit = null;
        for (int turn = 0; turn < 4; turn++)
        {
            var t = turn == 0 ? page.ToList() : page.Select(p => Turn(p, turn)).ToList();
            var f = Align(t, labels);
            if (f is not null && (fit is null || f.Found > fit.Found)) { text = t; fit = f; }
            if (fit is not null && fit.Found >= labels.Count - 2) break;
        }
        if (text is null || fit is null)
        { note = "The project title block was not found on this PDF page (its labels, such as DRAWING TITLE and SHEET No, are not where they should be)."; return null; }

        var e = new SnapshotElement { Id = "pdf:" + sheetName, Kind = "TitleBlock", Category = "Title Blocks", Name = "PDF title block", FieldBoxes = new(StringComparer.OrdinalIgnoreCase) };
        e.Props["Container"] = sheetName;
        var strip = layout["strip"]?.ToString();
        foreach (var kv in boxes)
        {
            if (kv.Value is not JsonArray a || a.Count < 4) continue;
            double x0 = N(a[0]), y0 = N(a[1]), x1 = N(a[2]), y1 = N(a[3]);
            var lines = Lines(text, fit, x0, y0, x1, y1);
            var box = fit.Box(x0, y0, x1, y1);
            if (kv.Key.EndsWith("*", StringComparison.Ordinal))
            {
                // One field per line, as the DWG has them (SH_TITLE1, SH_TITLE2...).
                var tag = kv.Key.TrimEnd('*');
                for (int i = 0; i < Math.Max(1, lines.Count); i++) { e.Props[tag + (i + 1)] = i < lines.Count ? lines[i] : ""; e.FieldBoxes[tag + (i + 1)] = box; }
                continue;
            }
            var value = string.Join(" ", lines);
            if (!string.IsNullOrEmpty(strip)) value = Regex.Replace(value, strip!, "", RegexOptions.IgnoreCase).Trim();
            e.Props[kv.Key] = value;
            e.FieldBoxes[kv.Key] = box;
        }
        if (layout["revisionTable"] is JsonObject table && table["columns"] is JsonObject columns)
        {
            double top = N(table["top"]), height = N(table["rowHeight"]);
            int rows = (int)N(table["rows"]);
            for (int r = 0; r < rows; r++)
                foreach (var c in columns)
                {
                    if (c.Value is not JsonArray span || span.Count < 2) continue;
                    double y0 = top + r * height;
                    e.Props[c.Key + r] = string.Join(" ", Lines(text, fit, N(span[0]), y0, N(span[1]), y0 + height));
                    e.FieldBoxes[c.Key + r] = fit.Box(N(span[0]), y0, N(span[1]), y0 + height);
                }
        }
        return e;
    }

    /// <summary>File paths printed on the page, such as the plot stamp ("C:\...\30 WIP\...") and a ".DWG" file name.</summary>
    public static List<string> StampPaths(IReadOnlyList<PdfText> page) =>
        AllLines(page).Select(l => Regex.Match(l, @"(?:(?<![A-Za-z])[A-Za-z]:\\|\\\\[A-Za-z0-9]).*|[A-Za-z0-9][^\\/:*?""<>|\s]*\.dwg\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => m.Value.Trim()).Distinct().ToList();

    // ---------------- position ----------------

    /// <summary>Moves profile positions to this page: x' = Ax * x + Bx, the same for y.</summary>
    private sealed class Fit
    {
        public double Ax = 1, Bx, Ay = 1, By;
        public int Found;
        public double X(double x) => Ax * x + Bx;
        public double Y(double y) => Ay * y + By;
        public FieldBox Box(double x0, double y0, double x1, double y1) => new()
        { X = Math.Round(X(x0), 4), Y = Math.Round(Y(y0), 4), W = Math.Round(X(x1) - X(x0), 4), H = Math.Round(Y(y1) - Y(y0), 4) };
    }

    /// <summary>Finds the labels on the page and fits the profile's positions to them; null when too few are there.</summary>
    private static Fit? Align(List<PdfText> text, JsonObject labels)
    {
        var lines = Group(text).Select(l => l.OrderBy(t => t.X0).Where(t => t.Text.Trim().Length > 0).ToList()).ToList();
        var pairs = new List<(double X, double Y, double Px, double Py)>();
        foreach (var kv in labels)
        {
            if (kv.Value is not JsonArray a || a.Count < 2) continue;
            var want = Key(kv.Key);
            double x = N(a[0]), y = N(a[1]);
            (double X, double Y)? best = null; double bestD = double.MaxValue;
            foreach (var line in lines)
            {
                var chars = new StringBuilder(); var at = new List<int>();
                for (int i = 0; i < line.Count; i++) foreach (var ch in Key(line[i].Text)) { chars.Append(ch); at.Add(i); }
                var s = chars.ToString();
                for (int i = s.IndexOf(want, StringComparison.Ordinal); i >= 0; i = s.IndexOf(want, i + 1, StringComparison.Ordinal))
                {
                    var p = line[at[i]];
                    var d = Math.Abs(p.X0 - x) + Math.Abs(p.Y - y);
                    if (d < bestD) { bestD = d; best = (p.X0, p.Y); }
                }
            }
            if (best is { } b && bestD < 0.25) pairs.Add((x, y, b.X, b.Y));
        }
        // A label can also be found in a note or a drawing title: keep the ones that agree with each other.
        if (pairs.Count == 0) return null;
        List<(double X, double Y, double Px, double Py)> kept = [];
        foreach (var p in pairs)
        {
            var near = pairs.Where(q => Math.Abs((q.Px - q.X) - (p.Px - p.X)) < 0.02 && Math.Abs((q.Py - q.Y) - (p.Py - p.Y)) < 0.02).ToList();
            if (near.Count > kept.Count) kept = near;
        }
        if (kept.Count < Math.Max(3, labels.Count / 2)) return null;
        var fit = new Fit { Found = kept.Count };
        (fit.Ax, fit.Bx) = LeastSquares(kept.Select(k => (k.X, k.Px)).ToList());
        (fit.Ay, fit.By) = LeastSquares(kept.Select(k => (k.Y, k.Py)).ToList());
        return fit;
    }

    private static (double A, double B) LeastSquares(List<(double X, double Y)> p)
    {
        double mx = p.Average(q => q.X), my = p.Average(q => q.Y);
        double sxx = p.Sum(q => (q.X - mx) * (q.X - mx)), sxy = p.Sum(q => (q.X - mx) * (q.Y - my));
        // Labels too close together only give the offset, not the size.
        var a = sxx > 0.0005 ? sxy / sxx : 1;
        if (a is < 0.8 or > 1.25) a = 1;
        return (a, my - a * mx);
    }

    /// <summary>The same letter with the page turned by quarter turns (text plotted sideways on a portrait page).</summary>
    private static PdfText Turn(PdfText p, int quarter)
    {
        // The start of the text stands for its place.
        double x = p.X0, y = p.Y, w = Math.Abs(p.X1 - p.X0);
        return quarter switch
        {
            1 => new PdfText(p.Text, y, y + w, 1 - x),
            2 => new PdfText(p.Text, 1 - x, 1 - x + w, 1 - y),
            _ => new PdfText(p.Text, 1 - y, 1 - y + w, x),
        };
    }

    // ---------------- text ----------------

    private static List<string> Lines(List<PdfText> text, Fit fit, double x0, double y0, double x1, double y1)
    {
        double l = fit.X(x0), r = fit.X(x1), t = fit.Y(y0), b = fit.Y(y1);
        return AllLines(text.Where(p => p.X0 >= l && p.X0 < r && p.Y > t && p.Y <= b).ToList());
    }

    private static List<string> AllLines(IReadOnlyList<PdfText> text) => Group(text).Select(Join).Where(s => s.Length > 0).ToList();

    /// <summary>Letters on the same base line, top to bottom.</summary>
    private static List<List<PdfText>> Group(IEnumerable<PdfText> text)
    {
        var lines = new List<List<PdfText>>();
        double y = double.MinValue;
        foreach (var p in text.OrderBy(p => p.Y))
        {
            if (lines.Count == 0 || p.Y - y > SameLine) { lines.Add([]); y = p.Y; }
            lines[lines.Count - 1].Add(p);
        }
        return lines;
    }

    private static string Join(List<PdfText> line)
    {
        var letters = line.Where(p => p.Text.Trim().Length > 0).OrderBy(p => p.X0).ToList();
        if (letters.Count == 0) return "";
        var widths = letters.Select(p => (p.X1 - p.X0) / Math.Max(1, p.Text.Length)).OrderBy(w => w).ToList();
        var typical = widths[widths.Count / 2];
        var sb = new StringBuilder(letters[0].Text);
        for (int i = 1; i < letters.Count; i++)
        {
            if (letters[i].X0 - letters[i - 1].X1 > typical * 0.35) sb.Append(' ');
            sb.Append(letters[i].Text);
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string Key(string s) => new string(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static double N(JsonNode? n) => n is null ? 0 : double.Parse(n.ToString(), System.Globalization.CultureInfo.InvariantCulture);
}
