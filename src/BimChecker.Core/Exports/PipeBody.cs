namespace BimChecker.Core.Exports;

/// <summary>
/// Measures a straight pipe on the points of its exported body: the centre of each end and, for a round pipe, the outer
/// diameter. Every point of a straight pipe lies on one of its two flat ends; a body that is not built like that
/// (a curved pipe, a structure with steps) gives nothing, so nothing is concluded from it.
/// </summary>
public static class PipeBody
{
    public static PartValues? Measure(IReadOnlyList<double[]> points)
    {
        if (points.Count < 8) return null;
        var c = new double[3];
        foreach (var p in points) for (int k = 0; k < 3; k++) c[k] += p[k] / points.Count;
        // The three main directions of the cloud of points; the pipe's axis is one of them (the longest, unless the pipe is shorter than it is wide).
        var cov = new double[3, 3];
        foreach (var p in points)
            for (int r = 0; r < 3; r++)
                for (int k = 0; k < 3; k++) cov[r, k] += (p[r] - c[r]) * (p[k] - c[k]);
        foreach (var axis in Axes(cov))
            if (Along(points, c, axis) is { } v) return v;
        return null;
    }

    private static PartValues? Along(IReadOnlyList<double[]> points, double[] c, double[] axis)
    {
        double tmin = double.MaxValue, tmax = double.MinValue;
        var t = new double[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            t[i] = Dot(Sub(points[i], c), axis);
            if (t[i] < tmin) tmin = t[i];
            if (t[i] > tmax) tmax = t[i];
        }
        double length = tmax - tmin;
        if (length < 0.01) return null;
        // Two ends only: no point in the middle half.
        var endA = new List<double[]>();
        var endB = new List<double[]>();
        for (int i = 0; i < points.Count; i++)
        {
            if (t[i] < tmin + length * 0.25) endA.Add(points[i]);
            else if (t[i] > tmax - length * 0.25) endB.Add(points[i]);
            else return null;
        }
        if (endA.Count < 4 || endB.Count < 4) return null;
        if (Centre(endA) is not { } a || Centre(endB) is not { } b) return null;
        var d = Sub(b, a);
        double len = Math.Sqrt(Dot(d, d));
        if (len < 0.01) return null;
        var ax = new[] { d[0] / len, d[1] / len, d[2] / len };
        // Both ends are flat and square to the line between their centres.
        double rmax = 0, rmin = double.MaxValue;
        var radii = new List<double>();
        foreach (var p in points)
        {
            var q = Sub(p, a);
            double along = Dot(q, ax);
            if (Math.Abs(along) > 0.002 && Math.Abs(along - len) > 0.002) return null;
            double r = Math.Sqrt(Math.Max(0, Dot(q, q) - along * along));
            if (along > len / 2)
            {
                var q2 = Sub(p, b);
                double a2 = Dot(q2, ax);
                r = Math.Sqrt(Math.Max(0, Dot(q2, q2) - a2 * a2));
            }
            radii.Add(r);
            if (r > rmax) rmax = r;
            if (r < rmin) rmin = r;
        }
        if (rmax < 0.005) return null;
        var v = new PartValues { Start = a, End = b };
        // The points on the outside of one end say the shape: many on one circle is a round pipe, four corners is a box
        // section. The corners of a box all lie at the same distance from the centre (half its diagonal), so the distance
        // alone would give the diagonal as a "diameter". Any other shape: the size is not measured.
        radii.Sort();
        int rings = 1;
        for (int i = 1; i < radii.Count; i++) if (radii[i] - radii[i - 1] > 0.002) rings++;
        var outside = new List<double[]>();
        foreach (var p in endA)
        {
            var q = Sub(p, a);
            double along = Dot(q, ax);
            if (Math.Abs(Math.Sqrt(Math.Max(0, Dot(q, q) - along * along)) - rmax) > 0.002) continue;
            if (!outside.Any(u => Math.Abs(u[0] - p[0]) < 1e-6 && Math.Abs(u[1] - p[1]) < 1e-6 && Math.Abs(u[2] - p[2]) < 1e-6)) outside.Add(p);
        }
        if (rings <= 2 && outside.Count >= 8) v.Outer = 2 * rmax;
        else if (rings <= 2 && outside.Count == 4 && Box(outside, a, ax, rmax) is { } box) (v.Outer, v.OuterHeight) = box;
        return v;
    }

    /// <summary>Width (level, across the pipe) and height of a box section from its four outer corners; null when it is turned or not a rectangle.</summary>
    private static (double Width, double Height)? Box(List<double[]> corners, double[] centre, double[] axis, double r)
    {
        // Across: level and square to the pipe. A pipe that stands upright has no "across".
        var across = new[] { axis[1], -axis[0], 0.0 };
        double n = Math.Sqrt(Dot(across, across));
        if (n < 0.05) return null;
        across = [across[0] / n, across[1] / n, 0];
        var up = new[] { across[1] * axis[2] - across[2] * axis[1], across[2] * axis[0] - across[0] * axis[2], across[0] * axis[1] - across[1] * axis[0] };
        double w = 0, h = 0;
        foreach (var p in corners)
        {
            var q = Sub(p, centre);
            w = Math.Max(w, Math.Abs(Dot(q, across)));
            h = Math.Max(h, Math.Abs(Dot(q, up)));
        }
        // A rectangle that lies level: every corner is at (±w, ±h), so w² + h² is the half diagonal squared.
        foreach (var p in corners)
        {
            var q = Sub(p, centre);
            if (Math.Abs(Math.Abs(Dot(q, across)) - w) > 0.002 || Math.Abs(Math.Abs(Dot(q, up)) - h) > 0.002) return null;
        }
        if (w < 0.005 || h < 0.005 || Math.Abs(Math.Sqrt(w * w + h * h) - r) > 0.002) return null;
        return (2 * w, 2 * h);
    }

    /// <summary>The centre of one end: the middle of its points, which must agree with the middle of their box (an even ring).</summary>
    private static double[]? Centre(List<double[]> ring)
    {
        var unique = new List<double[]>();
        foreach (var p in ring)
            if (!unique.Any(u => Math.Abs(u[0] - p[0]) < 1e-6 && Math.Abs(u[1] - p[1]) < 1e-6 && Math.Abs(u[2] - p[2]) < 1e-6)) unique.Add(p);
        var mean = new double[3];
        var lo = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var hi = new[] { double.MinValue, double.MinValue, double.MinValue };
        foreach (var p in unique)
            for (int k = 0; k < 3; k++)
            {
                mean[k] += p[k] / unique.Count;
                if (p[k] < lo[k]) lo[k] = p[k];
                if (p[k] > hi[k]) hi[k] = p[k];
            }
        var box = new[] { (lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, (lo[2] + hi[2]) / 2 };
        var gap = Sub(mean, box);
        return Math.Sqrt(Dot(gap, gap)) > 0.002 ? null : box;
    }

    /// <summary>The main directions of a symmetric 3 x 3 matrix (Jacobi turns), the longest first.</summary>
    private static List<double[]> Axes(double[,] m)
    {
        var a = (double[,])m.Clone();
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off < 1e-18 * (Math.Abs(a[0, 0]) + Math.Abs(a[1, 1]) + Math.Abs(a[2, 2]) + 1e-300)) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double tt = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) tt = 1;
                    double cs = 1 / Math.Sqrt(tt * tt + 1), sn = tt * cs;
                    for (int k = 0; k < 3; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = cs * akp - sn * akq;
                        a[k, q] = sn * akp + cs * akq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = cs * apk - sn * aqk;
                        a[q, k] = sn * apk + cs * aqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = cs * vkp - sn * vkq;
                        v[k, q] = sn * vkp + cs * vkq;
                    }
                }
        }
        return Enumerable.Range(0, 3).OrderByDescending(i => a[i, i]).Select(i => new[] { v[0, i], v[1, i], v[2, i] }).ToList();
    }

    private static double[] Sub(double[] p, double[] q) => [p[0] - q[0], p[1] - q[1], p[2] - q[2]];
    private static double Dot(double[] p, double[] q) => p[0] * q[0] + p[1] * q[1] + p[2] * q[2];
}
