namespace BimChecker.Core.Reference;

/// <summary>One straight piece of a pipe's long section: positions along the pipe in plan (0 to 1) and centre levels.</summary>
public sealed class VerticalPiece
{
    public double From { get; set; }
    public double To { get; set; }
    public double FromLevel { get; set; }
    public double ToLevel { get; set; }
}

/// <summary>
/// The true centreline of a pipe, cable or duct. Civil 3D gives only the two ends directly; a long cable can bend in plan
/// (an arc) and in level (vertical segments) between them. A path is trusted only when its length agrees with the length
/// Civil 3D records for the pipe: drawing such a cable as a straight line gave a false finding on 1A1-44001 (2026-12-23).
/// </summary>
public static class PipePath
{
    /// <summary>Recorded lengths are rounded to 0.1 mm.</summary>
    private const double Rounding = 1e-4;

    /// <summary>Builds the centreline from the plan arc (bulge, 0 = straight) and the vertical pieces; also its exact length.</summary>
    public static (List<double[]> Points, double Length) Build(double[] start, double[] end, double bulge, IList<VerticalPiece>? pieces)
    {
        var stops = new SortedSet<double> { 0, 1 };
        if (pieces is not null) foreach (var p in pieces) { stops.Add(Unit(p.From)); stops.Add(Unit(p.To)); }
        var cuts = stops.ToList();
        double level(double t)
        {
            if (pieces is { Count: > 0 })
            {
                foreach (var p in pieces)
                {
                    double a = Math.Min(p.From, p.To), b = Math.Max(p.From, p.To);
                    if (t < a - 1e-9 || t > b + 1e-9 || b - a < 1e-12) continue;
                    return p.FromLevel + (p.ToLevel - p.FromLevel) * (t - p.From) / (p.To - p.From);
                }
            }
            return start[2] + (end[2] - start[2]) * t;
        }
        double plan = PlanLength(start, end, bulge);
        var points = new List<double[]>();
        double length = 0;
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            double a = cuts[i], b = cuts[i + 1];
            if (b - a < 1e-9) continue;
            double za = level(a + 1e-10), zb = level(b - 1e-10);
            length += Math.Sqrt(Math.Pow((b - a) * plan, 2) + Math.Pow(zb - za, 2));
            int steps = Math.Abs(bulge) < 1e-9 ? 1 : Math.Max(1, (int)Math.Ceiling((b - a) * Math.Max(8, 4 * Math.Atan(Math.Abs(bulge)) / 0.05)));
            for (int s = 0; s <= steps; s++)
            {
                if (s == 0 && points.Count > 0 && Math.Abs(points[points.Count - 1][2] - za) < 1e-6) continue;
                var t = a + (b - a) * s / steps;
                var xy = OnArc(start, end, bulge, t);
                points.Add([Math.Round(xy[0], 4), Math.Round(xy[1], 4), Math.Round(za + (zb - za) * s / steps, 4)]);
            }
        }
        return (points, length);
    }

    /// <summary>Length in plan of the straight line or arc between the ends.</summary>
    public static double PlanLength(double[] start, double[] end, double bulge)
    {
        double chord = Plan(start, end), b = Math.Abs(bulge);
        return b < 1e-9 ? chord : chord * (1 + b * b) * Math.Atan(b) / b;
    }

    /// <summary>The long section of a pipe bent in level to a radius: hanging down (sag) or arching up (crest).</summary>
    public static List<VerticalPiece> VerticalCurve(double plan, double from, double to, double radius, bool sag)
    {
        const int n = 64;
        double rise = to - from, chord = Math.Sqrt(plan * plan + rise * rise);
        if (radius <= chord / 2 || plan <= 0) throw new ArgumentException("The vertical radius does not fit the pipe.");
        double h = Math.Sqrt(radius * radius - chord * chord / 4), side = sag ? 1 : -1;
        // Centre of the circle, above the pipe for a sag and below it for a crest.
        double cs = plan / 2 - side * rise / chord * h, cz = (from + to) / 2 + side * plan / chord * h;
        double Z(int i) => i == 0 ? from : i == n ? to : cz - side * Math.Sqrt(Math.Max(0, radius * radius - Math.Pow(plan * i / n - cs, 2)));
        return Enumerable.Range(0, n).Select(i => new VerticalPiece { From = (double)i / n, To = (i + 1.0) / n, FromLevel = Z(i), ToLevel = Z(i + 1) }).ToList();
    }

    public static double Distance(double[] a, double[] b) => Space(a, b);

    /// <summary>
    /// Keeps the path on the part when its length agrees with the recorded length and its ends are the pipe's ends.
    /// Returns false (and leaves the part without a path) when it does not.
    /// </summary>
    public static bool Accept(RefPart p, List<double[]> points, double length)
    {
        if (points.Count < 2 || p.Start is null || p.End is null || p.Length is not { } recorded) return false;
        if (Space(points[0], p.Start) > 0.02 || Space(points[points.Count - 1], p.End) > 0.02) return false;
        if (Math.Abs(length - recorded) > Math.Max(0.01, recorded * 2e-4)) return false;
        p.Path = points;
        return true;
    }

    /// <summary>How far the pipe may really lie from a straight line between its ends, from its recorded length.</summary>
    public static double MaxOffset(RefPart p)
    {
        if (p.Start is null || p.End is null || p.Length is not { } recorded) return 0;
        var straight = Space(p.Start, p.End);
        var extra = Math.Max(0, recorded - straight);
        return extra < 2 * Rounding && straight < 1 ? 0 : Math.Sqrt((extra + Rounding) * Math.Max(straight, recorded) / 2);
    }

    /// <summary>The route between the ends is known: read from Civil 3D, or the recorded length shows it is straight.</summary>
    public static bool Known(RefPart p, double tolerance = 0.15) => p.Path is { Count: > 1 } || MaxOffset(p) <= tolerance ||
        p is { Start: { } a, End: { } b, Length: { } l } && l - Space(a, b) <= 3 * Rounding;

    /// <summary>The centreline: the path when read, otherwise the straight line between the ends.</summary>
    public static IList<double[]> Centreline(RefPart p) =>
        p.Path is { Count: > 1 } path ? path : p.Start is not null && p.End is not null ? [p.Start, p.End] : [];

    /// <summary>Sign of a plan arc's bulge that puts its centre where Civil 3D says it is.</summary>
    public static double SignedBulge(double[] start, double[] end, double bulge, double[] centre)
    {
        double b = Math.Abs(bulge);
        double[] c1 = Centre(start, end, b), c2 = Centre(start, end, -b);
        return Plan(c1, centre) <= Plan(c2, centre) ? b : -b;
    }

    private static double[] Centre(double[] s, double[] e, double bulge)
    {
        double f = (1 - bulge * bulge) / (4 * bulge);
        return [(s[0] + e[0]) / 2 - (e[1] - s[1]) * f, (s[1] + e[1]) / 2 + (e[0] - s[0]) * f];
    }

    private static double[] OnArc(double[] s, double[] e, double bulge, double t)
    {
        if (Math.Abs(bulge) < 1e-9 || t <= 0 || t >= 1)
            return t <= 0 ? [s[0], s[1]] : t >= 1 ? [e[0], e[1]] : [s[0] + (e[0] - s[0]) * t, s[1] + (e[1] - s[1]) * t];
        var c = Centre(s, e, bulge);
        double angle = 4 * Math.Atan(bulge) * t, x = s[0] - c[0], y = s[1] - c[1];
        return [c[0] + x * Math.Cos(angle) - y * Math.Sin(angle), c[1] + x * Math.Sin(angle) + y * Math.Cos(angle)];
    }

    private static double Unit(double t) => t < 1e-9 ? 0 : t > 1 - 1e-9 ? 1 : t;
    internal static double Plan(double[] a, double[] b) => Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2));
    internal static double Space(double[] a, double[] b) => Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2) + Math.Pow(a[2] - b[2], 2));
}
