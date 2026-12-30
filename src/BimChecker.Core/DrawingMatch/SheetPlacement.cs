using System.Globalization;
using System.Text.RegularExpressions;

namespace BimChecker.Core.DrawingMatch;

/// <summary>
/// Where a sheet lies on the ground, worked out from its printed coordinate grid: each grid cross with its "E ..." and
/// "N ..." texts. A sheet that cannot be placed this way is reported as not placed. It is never guessed.
/// </summary>
public sealed class SheetPlacement
{
    public bool Placed;
    /// <summary>Why the sheet could not be placed, in plain words.</summary>
    public string? Reason;
    public int Crosses;
    /// <summary>The largest distance, in metres, between a grid cross and where the fit puts it.</summary>
    public double MaxError;
    /// <summary>The 1000 of 1:1000.</summary>
    public double Scale;
    public List<int> PrintedScales = [];
    /// <summary>Metres per page point.</summary>
    public double MetresPerPoint;

    private double _ar, _ai, _br, _bi, _e0, _n0;

    /// <summary>Ground coordinates to page points (y down).</summary>
    public (double X, double Y) ToSheet(double e, double n)
    {
        double zr = e - _e0, zi = -(n - _n0);
        return (_ar * zr - _ai * zi + _br, _ar * zi + _ai * zr + _bi);
    }

    /// <summary>Page points (y down) to ground coordinates.</summary>
    public (double E, double N) ToGround(double x, double y)
    {
        double wr = x - _br, wi = y - _bi, d = _ar * _ar + _ai * _ai;
        double zr = (wr * _ar + wi * _ai) / d, zi = (wi * _ar - wr * _ai) / d;
        return (zr + _e0, _n0 - zi);
    }

    public static SheetPlacement Fit(SheetGeometry sheet, DrawingMatchSettings settings)
    {
        var p = new SheetPlacement();
        foreach (var t in sheet.Texts)
            foreach (Match m in Regex.Matches(t.Text, @"\b1\s*:\s*(\d{2,5})\b"))
                if (int.TryParse(m.Groups[1].Value, out var s) && !p.PrintedScales.Contains(s)) p.PrintedScales.Add(s);

        // A grid cross is drawn as one path that returns to its centre after each arm.
        var centres = new List<(double X, double Y)>();
        foreach (var q in sheet.Paths)
        {
            if (!q.Stroked || q.Count < 6 || !q.Short.Equals(settings.GridLayer, StringComparison.OrdinalIgnoreCase)) continue;
            bool cross = true;
            for (int i = 2; i < q.Count && cross; i += 2) cross = Math.Abs(q.X[i] - q.X[0]) < 0.05 && Math.Abs(q.Y[i] - q.Y[0]) < 0.05;
            if (cross && !centres.Any(c => Math.Abs(c.X - q.X[0]) < 0.5 && Math.Abs(c.Y - q.Y[0]) < 0.5)) centres.Add((q.X[0], q.Y[0]));
        }
        var east = Values(sheet, @"^E\s*(\d{5,7}(?:\.\d+)?)$");
        var north = Values(sheet, @"^N\s*(\d{6,8}(?:\.\d+)?)$");
        var points = new List<(double X, double Y, double E, double N)>();
        foreach (var c in centres)
        {
            var e = Nearest(east, c);
            var n = Nearest(north, c);
            if (e is not null && n is not null) points.Add((c.X, c.Y, e.Value, n.Value));
        }
        p.Crosses = points.Count;
        if (points.Count < 3)
        {
            p.Reason = centres.Count == 0
                ? $"No coordinate grid was found on the sheet (layer \"{settings.GridLayer}\"), so the sheet could not be placed on the model."
                : $"Only {points.Count} grid {(points.Count == 1 ? "cross" : "crosses")} with readable E and N values {(points.Count == 1 ? "was" : "were")} found on the sheet; at least 3 are needed to place it on the model.";
            return p;
        }

        // Least squares: sheet point = a * (E - iN) + b, with complex a (scale and turn) and b (shift).
        p._e0 = points.Average(q => q.E); p._n0 = points.Average(q => q.N);
        double mx = points.Average(q => q.X), my = points.Average(q => q.Y);
        double sr = 0, si = 0, sz = 0;
        foreach (var q in points)
        {
            double zr = q.E - p._e0, zi = -(q.N - p._n0), wr = q.X - mx, wi = q.Y - my;
            sr += zr * wr + zi * wi; si += zr * wi - zi * wr; sz += zr * zr + zi * zi;
        }
        if (sz < 1e-9) { p.Reason = "The grid crosses of the sheet all carry the same coordinates, so the sheet could not be placed on the model."; return p; }
        p._ar = sr / sz; p._ai = si / sz; p._br = mx; p._bi = my;
        p.MetresPerPoint = 1 / Math.Sqrt(p._ar * p._ar + p._ai * p._ai);
        p.Scale = p.MetresPerPoint / 0.0254 * 72;
        foreach (var q in points)
        {
            var (x, y) = p.ToSheet(q.E, q.N);
            p.MaxError = Math.Max(p.MaxError, Math.Sqrt((x - q.X) * (x - q.X) + (y - q.Y) * (y - q.Y)) * p.MetresPerPoint);
        }
        if (p.MaxError > settings.FitError)
            p.Reason = $"The grid crosses of the sheet do not fit their printed coordinates: one is {p.MaxError:0.00} m off (limit {settings.FitError:0.00} m). The sheet was not placed on the model.";
        else if (p.PrintedScales.Count > 0 && !p.PrintedScales.Any(s => Math.Abs(p.Scale - s) <= 0.005 * s))
            p.Reason = $"The coordinate grid gives a scale of 1:{p.Scale:0}, but the sheet prints {string.Join(" and ", p.PrintedScales.Select(s => "1:" + s))}. The sheet was not placed on the model.";
        else p.Placed = true;
        return p;
    }

    private static List<(double Value, SheetText Text)> Values(SheetGeometry sheet, string pattern)
    {
        var list = new List<(double, SheetText)>();
        foreach (var t in sheet.Texts)
            if (Regex.Match(t.Text.Replace(" ", ""), pattern.Replace(@"\s*", "")) is { Success: true } m && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                list.Add((v, t));
        return list;
    }

    /// <summary>The value written next to a cross: its text starts or ends within 20 points of it.</summary>
    private static double? Nearest(List<(double Value, SheetText Text)> texts, (double X, double Y) c)
    {
        double best = 20; double? value = null;
        foreach (var (v, t) in texts)
        {
            double d = Math.Min(Math.Sqrt((t.X0 - c.X) * (t.X0 - c.X) + (t.Y0 - c.Y) * (t.Y0 - c.Y)), Math.Sqrt((t.X1 - c.X) * (t.X1 - c.X) + (t.Y1 - c.Y) * (t.Y1 - c.Y)));
            if (d < best) { best = d; value = v; }
        }
        return value;
    }
}
