using System.Globalization;
using System.Net;
using System.Text;

namespace BimChecker.Core.Reference;

/// <summary>
/// Plan pictures (SVG) of a reference model: one of the whole model and one per network, with the road alignments,
/// linework, pole blocks, pipes and structures. Pipe ends with nothing within reach are circled. No AI involved.
/// </summary>
public static class ReferencePictures
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double Width = 1600;
    /// <summary>A duct end within this distance (1 m) of a block, such as a pole, counts as reaching it.</summary>
    private const double BlockReach = 1.0;

    /// <summary>Plan of the whole model.</summary>
    public static string Overview(ReferenceModel m) =>
        Plan(m, m.Parts, $"{m.FileName}: all networks", null);

    /// <summary>Plan of one network and what is around it.</summary>
    public static string Network(ReferenceModel m, RefNetwork n)
    {
        var type = NetworkTypes.NameOf(n.Type ?? n.SuggestedType);
        var title = $"{n.Name} ({(type.Length > 0 ? type : "type not set")}{(n.Voltage is null ? "" : ", " + n.Voltage)})";
        return Plan(m, m.PartsOf(n).ToList(), title, n);
    }

    private static string Plan(ReferenceModel m, IList<RefPart> parts, string title, RefNetwork? only)
    {
        // Extents: the parts, else everything.
        var pts = parts.SelectMany(PointsOf).ToList();
        if (pts.Count == 0)
            pts = m.Alignments.SelectMany(a => a.Points.Select(p => new[] { p[1], p[2] }))
                .Concat(m.Blocks.Select(b => b.Position)).Concat(m.Lines.SelectMany(l => l.Points)).ToList();
        if (pts.Count == 0) return Empty(title);
        double x0 = pts.Min(p => p[0]), x1 = pts.Max(p => p[0]), y0 = pts.Min(p => p[1]), y1 = pts.Max(p => p[1]);
        var margin = Math.Max(Math.Max(x1 - x0, y1 - y0) * 0.08, 10);
        x0 -= margin; x1 += margin; y0 -= margin; y1 += margin;
        var k = Width / Math.Max(x1 - x0, 1e-6);
        var height = Math.Max(Math.Min((y1 - y0) * k, Width * 1.5), 200);
        if ((y1 - y0) * k > height) k = height / (y1 - y0);
        string X(double x) => ((x - x0) * k).ToString("0.#", Inv);
        string Y(double y) => (height - (y - y0) * k).ToString("0.#", Inv);
        bool Inside(double[] p) => p[0] >= x0 && p[0] <= x1 && p[1] >= y0 && p[1] <= y1;
        string Poly(IEnumerable<double[]> ps) => string.Join(" ", ps.Select(p => X(p[0]) + "," + Y(p[1])));

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Width.ToString(Inv)}\" height=\"{(height + 90).ToString("0", Inv)}\" viewBox=\"0 -40 {Width.ToString(Inv)} {(height + 90).ToString("0", Inv)}\" font-family=\"Segoe UI, Arial, sans-serif\">");
        sb.Append($"<rect x=\"0\" y=\"-40\" width=\"100%\" height=\"100%\" fill=\"#fbfbf9\"/>");
        sb.Append($"<text x=\"12\" y=\"-14\" font-size=\"20\" font-weight=\"600\" fill=\"#222\">{Esc(title)}</text>");

        // Linework (kerbs, edges...) and alignments for context.
        foreach (var l in m.Lines.Where(l => l.Points.Count > 1 && l.Points.Any(Inside)))
            sb.Append($"<polyline points=\"{Poly(l.Points)}\" fill=\"none\" stroke=\"#c9c9c4\" stroke-width=\"1\"/>");
        foreach (var a in m.Alignments.Where(a => a.Points.Count > 1 && a.Points.Any(p => Inside([p[1], p[2]]))))
        {
            sb.Append($"<polyline points=\"{Poly(a.Points.Select(p => new[] { p[1], p[2] }))}\" fill=\"none\" stroke=\"#4a78b5\" stroke-width=\"1.5\" stroke-dasharray=\"10 4 2 4\"/>");
            var mid = a.Points[a.Points.Count / 2];
            sb.Append($"<text x=\"{X(mid[1])}\" y=\"{Y(mid[2])}\" font-size=\"11\" fill=\"#4a78b5\">{Esc(a.Name)}</text>");
        }
        var blocks = m.Blocks.Where(b => Inside(b.Position)).ToList();
        foreach (var b in blocks)
        {
            sb.Append($"<circle cx=\"{X(b.Position[0])}\" cy=\"{Y(b.Position[1])}\" r=\"3.5\" fill=\"#e0a020\" stroke=\"#8a5a00\" stroke-width=\"0.8\"><title>{Esc(b.Name)} ({Esc(b.Layer)})</title></circle>");
            if (blocks.Count <= 120)
                sb.Append($"<text x=\"{X(b.Position[0])}\" y=\"{Y(b.Position[1])}\" dx=\"5\" dy=\"-4\" font-size=\"9\" fill=\"#8a5a00\">{Esc(b.Name)}</text>");
        }

        // Network parts.
        const double nearReach = 0.05; // drawing units (5 cm): ends closer than this count as meeting
        var ends = parts.Where(p => p.Start is not null && p.End is not null).SelectMany(p => new[] { (Part: p, Pt: p.Start!), (Part: p, Pt: p.End!) }).ToList();
        var others = parts.Where(p => p.Location is not null).ToList();
        foreach (var p in parts)
        {
            var colour = Colour(m, p, only);
            if (p.Start is not null && p.End is not null)
            {
                var w = Math.Max(1.5, Math.Min((p.OuterSize ?? 0.1) * k, 8));
                sb.Append($"<line x1=\"{X(p.Start[0])}\" y1=\"{Y(p.Start[1])}\" x2=\"{X(p.End[0])}\" y2=\"{Y(p.End[1])}\" stroke=\"{colour}\" stroke-width=\"{w.ToString("0.#", Inv)}\" stroke-linecap=\"round\"><title>{Esc(p.Name)} {Esc(p.Size)}</title></line>");
            }
            else if (p.Location is not null)
            {
                var s = Math.Max(5, Math.Min((p.OuterSize ?? 1) * k, 14));
                sb.Append($"<rect x=\"{((p.Location[0] - x0) * k - s / 2).ToString("0.#", Inv)}\" y=\"{(height - (p.Location[1] - y0) * k - s / 2).ToString("0.#", Inv)}\" width=\"{s.ToString("0.#", Inv)}\" height=\"{s.ToString("0.#", Inv)}\" fill=\"#fff\" stroke=\"{colour}\" stroke-width=\"2\"><title>{Esc(p.Name)} {Esc(p.Size)}</title></rect>");
            }
        }
        // Pipe ends that meet nothing (no other pipe end, structure or block close by): circled in red.
        int loose = 0;
        foreach (var (part, pt) in ends)
        {
            bool met = ends.Any(o => o.Part != part && Dist2(o.Pt, pt) <= nearReach * nearReach)
                       || others.Any(o => Dist2(o.Location!, pt) <= Math.Pow(Math.Max(o.OuterSize ?? 1, o.Length ?? 0) / 2 + nearReach, 2))
                       || blocks.Any(b => Dist2(b.Position, pt) <= BlockReach * BlockReach)
                       || (part.Connected?.Count ?? 0) >= 2;
            if (met) continue;
            loose++;
            sb.Append($"<circle cx=\"{X(pt[0])}\" cy=\"{Y(pt[1])}\" r=\"7\" fill=\"none\" stroke=\"#d0342c\" stroke-width=\"1.5\"/>");
        }
        var legend = $"{parts.Count} parts · {blocks.Count} blocks · {loose} pipe end(s) meeting nothing (red circles: no other pipe end, structure or block within reach) · blue dashed: alignments · orange: blocks";
        sb.Append($"<text x=\"12\" y=\"{(height + 22).ToString("0", Inv)}\" font-size=\"13\" fill=\"#555\">{Esc(legend)}</text>");
        sb.Append(ScaleBar(k, height));
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string ScaleBar(double k, double height)
    {
        var target = 200 / k;
        var nice = new[] { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 }.LastOrDefault(v => v <= target);
        if (nice <= 0) nice = 1;
        var len = nice * k;
        var y = (height + 16).ToString("0", Inv);
        return $"<line x1=\"{(Width - 20 - len).ToString("0.#", Inv)}\" y1=\"{y}\" x2=\"{(Width - 20).ToString(Inv)}\" y2=\"{y}\" stroke=\"#333\" stroke-width=\"3\"/>" +
               $"<text x=\"{(Width - 20 - len).ToString("0.#", Inv)}\" y=\"{(height + 34).ToString("0", Inv)}\" font-size=\"12\" fill=\"#333\">{nice} m</text>";
    }

    private static readonly string[] Palette = ["#1b7f5f", "#7a3db8", "#b8432f", "#1f6fb2", "#8a6d00", "#007c89", "#b02a6b", "#4d5b00"];

    private static string Colour(ReferenceModel m, RefPart p, RefNetwork? only)
    {
        if (only is not null) return "#1b7f5f";
        var i = m.Networks.FindIndex(n => n.Name == p.Network && n.Kind == p.NetworkKind);
        return Palette[(i < 0 ? 0 : i) % Palette.Length];
    }

    private static IEnumerable<double[]> PointsOf(RefPart p)
    {
        if (p.Start is not null) yield return p.Start;
        if (p.End is not null) yield return p.End;
        if (p.Location is not null) yield return p.Location;
    }

    private static double Dist2(double[] a, double[] b) => (a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]);

    private static string Empty(string title) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"600\" height=\"80\"><text x=\"12\" y=\"40\" font-family=\"Arial\" font-size=\"16\">{Esc(title)}: nothing to draw</text></svg>";

    private static string Esc(string? s) => WebUtility.HtmlEncode(s ?? "");
}
