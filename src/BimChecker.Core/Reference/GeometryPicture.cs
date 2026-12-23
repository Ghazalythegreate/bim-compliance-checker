using System.Globalization;
using System.Text;

namespace BimChecker.Core.Reference;

/// <summary>
/// A small picture of one geometry finding: a 3D view and a side view of the parts around it, the suspect in red.
/// Kept as plain lines so the window can draw it and the report can hold it as SVG. No AutoCAD needed.
/// </summary>
public sealed class GeometryPicture
{
    public const int Width = 640, Height = 260;
    public const string Red = "#d11a2a", Grey = "#8a94a0", Blue = "#1f5fa8", Amber = "#b7791f";

    public sealed class Stroke
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double W { get; set; }
        public string C { get; set; } = Grey;
    }

    public List<Stroke> Strokes { get; set; } = [];

    /// <summary>One thing to draw: a centreline with a thickness.</summary>
    internal sealed class Item
    {
        public IList<double[]> Points = [];
        public double Size;
        public string Colour = Grey;
    }

    /// <summary>Draws the items within <paramref name="radius"/> of the point, seen from the side of <paramref name="along"/>.</summary>
    internal static GeometryPicture Draw(IEnumerable<Item> items, double[] at, double[] along, double radius)
    {
        var pic = new GeometryPicture();
        double n = Math.Sqrt(along[0] * along[0] + along[1] * along[1]);
        double ux = n < 1e-9 ? 1 : along[0] / n, uy = n < 1e-9 ? 0 : along[1] / n;
        const double half = Width / 2.0;
        double scale = (half - 16) / (2 * radius);
        // 3D view: turned 35 degrees from the run and looking 30 degrees down.
        double c = Math.Cos(35 * Math.PI / 180), s = Math.Sin(35 * Math.PI / 180), down = 0.5, up = Math.Sqrt(0.75);
        var order = new List<(double Depth, Stroke S)>();
        foreach (var item in items)
        {
            for (int i = 0; i + 1 < item.Points.Count; i++)
            {
                if (Clip(item.Points[i], item.Points[i + 1], at, radius) is not { } seg) continue;
                (double X, double Y, double D) View(double[] p)
                {
                    double dx = p[0] - at[0], dy = p[1] - at[1], dz = p[2] - at[2];
                    double a = dx * ux + dy * uy, b = -dx * uy + dy * ux;
                    double x = a * c - b * s, y = a * s + b * c;
                    return (half / 2 + x * scale, Height / 2.0 - (y * down + dz * up) * scale, y);
                }
                var (x1, y1, d1) = View(seg.A);
                var (x2, y2, d2) = View(seg.B);
                order.Add((d1 + d2, new Stroke { X1 = R(x1), Y1 = R(y1), X2 = R(x2), Y2 = R(y2), W = R(Math.Max(1.5, item.Size * scale)), C = item.Colour }));
            }
        }
        // Far things first; the suspect last among equals.
        pic.Strokes.AddRange(order.OrderByDescending(o => o.Depth).Select(o => o.S));
        foreach (var item in items.OrderBy(i => i.Colour == Red ? 1 : 0))
            for (int i = 0; i + 1 < item.Points.Count; i++)
            {
                if (Clip(item.Points[i], item.Points[i + 1], at, radius) is not { } seg) continue;
                double X(double[] p) => half + half / 2 + ((p[0] - at[0]) * ux + (p[1] - at[1]) * uy) * scale;
                double Y(double[] p) => Height / 2.0 - (p[2] - at[2]) * scale;
                pic.Strokes.Add(new Stroke { X1 = R(X(seg.A)), Y1 = R(Y(seg.A)), X2 = R(X(seg.B)), Y2 = R(Y(seg.B)), W = R(Math.Max(1.5, item.Size * scale)), C = item.Colour });
            }
        return pic;
    }

    private static double R(double v) => Math.Round(v, 1);

    private static (double[] A, double[] B)? Clip(double[] a, double[] b, double[] at, double radius)
    {
        double dx = b[0] - a[0], dy = b[1] - a[1], fx = a[0] - at[0], fy = a[1] - at[1];
        double q = dx * dx + dy * dy;
        if (q < 1e-12) return fx * fx + fy * fy <= radius * radius ? (a, b) : null;
        double k = 2 * (fx * dx + fy * dy), disc = k * k - 4 * q * (fx * fx + fy * fy - radius * radius);
        if (disc < 0) return null;
        double t0 = Math.Max(0, (-k - Math.Sqrt(disc)) / (2 * q)), t1 = Math.Min(1, (-k + Math.Sqrt(disc)) / (2 * q));
        if (t0 >= t1) return null;
        double[] At(double t) => [a[0] + dx * t, a[1] + dy * t, a[2] + (b[2] - a[2]) * t];
        return (At(t0), At(t1));
    }

    public string ToSvg()
    {
        static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {Width} {Height}\" width=\"{Width}\" height=\"{Height}\">")
          .Append($"<defs><clipPath id=\"a\"><rect width=\"{Width / 2}\" height=\"{Height}\"/></clipPath><clipPath id=\"b\"><rect x=\"{Width / 2}\" width=\"{Width / 2}\" height=\"{Height}\"/></clipPath></defs>")
          .Append($"<rect width=\"{Width}\" height=\"{Height}\" fill=\"#fff\"/>");
        foreach (var half in new[] { "a", "b" })
        {
            sb.Append($"<g clip-path=\"url(#{half})\" stroke-opacity=\"0.8\" stroke-linecap=\"butt\">");
            foreach (var s in Strokes.Where(s => (s.X1 + s.X2) / 2 >= Width / 2.0 == (half == "b")))
                sb.Append($"<line x1=\"{N(s.X1)}\" y1=\"{N(s.Y1)}\" x2=\"{N(s.X2)}\" y2=\"{N(s.Y2)}\" stroke=\"{s.C}\" stroke-width=\"{N(s.W)}\"/>");
            sb.Append("</g>");
        }
        sb.Append($"<line x1=\"{Width / 2}\" y1=\"0\" x2=\"{Width / 2}\" y2=\"{Height}\" stroke=\"#c4ccd4\"/>")
          .Append($"<g font-family=\"Segoe UI,Arial\" font-size=\"12\" fill=\"#3e4c59\"><text x=\"8\" y=\"16\">3D view</text><text x=\"{Width / 2 + 8}\" y=\"16\">Side view</text></g></svg>");
        return sb.ToString();
    }

    public string ToDataUri() => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(ToSvg()));
}
