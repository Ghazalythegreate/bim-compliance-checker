using System.Globalization;
using System.Text;

namespace BimChecker.Core.Exports;

/// <summary>
/// A page for one model: a plan of the model's objects with every export finding marked and numbered, and the list of
/// findings under it. Plain HTML with an SVG drawing, so it opens in any browser and needs no AutoCAD.
/// </summary>
public static class ExportPicture
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double W = 1100, H = 700, Pad = 30;

    public static string Html(string model, IReadOnlyList<ModelObject> objects, ExportReport report, ExportFile? ifc)
    {
        // What is drawn: the model's physical objects in grey; findings with a place in colour.
        var shown = objects.Where(o => o.Min is not null && o.Max is not null && ModelObjects.KindOf(o) == ModelObjectKind.Physical).ToList();
        var placed = report.Findings.Where(f => f.At is not null).ToList();
        // Objects far from the model (at 0,0 for instance) would shrink the plan to a dot: they are listed, with an arrow at the edge.
        var xs = shown.SelectMany(o => new[] { o.Min![0], o.Max![0] }).ToList();
        var ys = shown.SelectMany(o => new[] { o.Min![1], o.Max![1] }).ToList();
        if (xs.Count == 0) { xs = placed.Select(f => f.At![0]).ToList(); ys = placed.Select(f => f.At![1]).ToList(); }
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(Esc(model)).Append(" - exports</title><style>")
          .Append("body{font:14px Segoe UI,Arial,sans-serif;color:#1c2733;margin:24px;max-width:1150px}h1{font-size:20px}h2{font-size:15px;margin-top:22px}")
          .Append("table{border-collapse:collapse;width:100%}td,th{border-bottom:1px solid #d9dee4;padding:6px 8px;text-align:left;vertical-align:top}th{background:#f3f5f7}")
          .Append(".n{display:inline-block;min-width:22px;text-align:center;border-radius:11px;color:#fff;font-weight:600;padding:1px 4px}")
          .Append(".k{color:#52606d}svg{border:1px solid #d9dee4;background:#fff;width:100%;height:auto}</style></head><body>");
        sb.Append("<h1>").Append(Esc(model)).Append(": NWC and IFC against the model</h1>");
        sb.Append("<p class=\"k\">").Append(Esc(Summary(report))).Append(" Checked ").Append(DateTime.Now.ToString("d MMM yyyy HH:mm", Inv)).Append(" with ").Append(Esc(ToolVersion.Name)).Append(".</p>");

        if (xs.Count > 0)
        {
            double x0 = xs.Min(), x1 = xs.Max(), y0 = ys.Min(), y1 = ys.Max();
            double grow = Math.Max(Math.Max(x1 - x0, y1 - y0) * 0.04, 2);
            x0 -= grow; x1 += grow; y0 -= grow; y1 += grow;
            double scale = Math.Min((W - 2 * Pad) / (x1 - x0), (H - 2 * Pad) / (y1 - y0));
            double X(double x) => Pad + (x - x0) * scale;
            double Y(double y) => H - Pad - (y - y0) * scale;
            bool Inside(double[] p) => p[0] >= x0 && p[0] <= x1 && p[1] >= y0 && p[1] <= y1;
            sb.Append(string.Format(Inv, "<svg viewBox=\"0 0 {0} {1}\" xmlns=\"http://www.w3.org/2000/svg\">", W, H));
            foreach (var o in shown)
            {
                if (o.Line is { Length: >= 4 } l)
                    sb.Append(string.Format(Inv, "<line x1=\"{0:0.#}\" y1=\"{1:0.#}\" x2=\"{2:0.#}\" y2=\"{3:0.#}\" stroke=\"#8a94a0\" stroke-width=\"{4:0.#}\" stroke-linecap=\"round\"/>", X(l[0]), Y(l[1]), X(l[2]), Y(l[3]), Math.Max(1.5, 2 * o.Slack * scale)));
                else
                {
                    double w = Math.Max((o.Max![0] - o.Min![0]) * scale, 3), h = Math.Max((o.Max[1] - o.Min[1]) * scale, 3);
                    sb.Append(string.Format(Inv, "<rect x=\"{0:0.#}\" y=\"{1:0.#}\" width=\"{2:0.#}\" height=\"{3:0.#}\" fill=\"none\" stroke=\"#8a94a0\" stroke-width=\"1.2\"/>", X((o.Min[0] + o.Max[0]) / 2) - w / 2, Y((o.Min[1] + o.Max[1]) / 2) - h / 2, w, h));
                }
            }
            // Export shapes of the findings (extra, moved), as outlines.
            if (ifc is not null)
                foreach (var f in placed.Where(f => f.Export == ExportFile.Ifc && f.Handle is not null))
                    if (ifc.Objects.FirstOrDefault(e => e.Handle == f.Handle) is { Min: not null, Max: not null } e && Inside(f.At!))
                    {
                        double w = Math.Max((e.Max[0] - e.Min[0]) * scale, 3), h = Math.Max((e.Max[1] - e.Min[1]) * scale, 3);
                        sb.Append(string.Format(Inv, "<rect x=\"{0:0.#}\" y=\"{1:0.#}\" width=\"{2:0.#}\" height=\"{3:0.#}\" fill=\"{4}\" fill-opacity=\"0.12\" stroke=\"{4}\" stroke-width=\"1.5\" stroke-dasharray=\"5 3\"/>", X(e.Min[0]), Y(e.Max[1]), w, h, Colour(f.Kind)));
                    }
            // One mark per place: findings on the same object (NWC and IFC) share it.
            foreach (var g in placed.Where(f => Inside(f.At!)).GroupBy(f => (Math.Round(f.At![0], 1), Math.Round(f.At![1], 1))))
            {
                var first = g.First();
                string label = string.Join(",", g.Select(f => report.Findings.IndexOf(f) + 1).Take(3)) + (g.Count() > 3 ? "+" : "");
                double cx = X(first.At![0]), cy = Y(first.At![1]);
                sb.Append(string.Format(Inv, "<circle cx=\"{0:0.#}\" cy=\"{1:0.#}\" r=\"13\" fill=\"none\" stroke=\"{2}\" stroke-width=\"2.5\"/>", cx, cy, Colour(first.Kind)));
                sb.Append(string.Format(Inv, "<text x=\"{0:0.#}\" y=\"{1:0.#}\" font-size=\"13\" font-weight=\"600\" fill=\"{2}\" font-family=\"Segoe UI,Arial\">{3}</text>", cx + 16, cy - 8, Colour(first.Kind), label));
            }
            sb.Append(string.Format(Inv, "<text x=\"{0}\" y=\"{1}\" font-size=\"12\" fill=\"#52606d\" font-family=\"Segoe UI,Arial\">Plan, north up. Grey: the model. Red: missing from an export. Orange: in an export but not in the model, or should not be exported. Blue: moved or changed size.</text>", Pad, H - 8));
            sb.Append("</svg>");
            int outside = placed.Count(f => !Inside(f.At!));
            if (outside > 0) sb.Append("<p class=\"k\">").Append(outside).Append(outside == 1 ? " finding lies" : " findings lie").Append(" far from the model and ").Append(outside == 1 ? "is" : "are").Append(" not on the plan (see the position in the list).</p>");
        }

        sb.Append("<h2>Findings</h2>");
        if (report.Findings.Count == 0) sb.Append("<p>None: ").Append(Esc(Summary(report))).Append("</p>");
        else
        {
            sb.Append("<table><tr><th>No</th><th>Export</th><th>Finding</th><th>Position (E, N)</th></tr>");
            for (int i = 0; i < report.Findings.Count; i++)
            {
                var f = report.Findings[i];
                sb.Append("<tr><td><span class=\"n\" style=\"background:").Append(Colour(f.Kind)).Append("\">").Append(i + 1).Append("</span></td><td>").Append(Esc(f.Export)).Append("</td><td>")
                  .Append(Esc(f.Text)).Append("</td><td>").Append(f.At is null ? "" : string.Format(Inv, "{0:0.00}, {1:0.00}", f.At[0], f.At[1])).Append("</td></tr>");
            }
            sb.Append("</table>");
        }
        if (report.Notes.Count > 0)
        {
            sb.Append("<h2>Not compared, and how it was compared</h2><ul>");
            foreach (var n in report.Notes) sb.Append("<li>").Append(Esc(n)).Append("</li>");
            sb.Append("</ul>");
        }
        return sb.Append("</body></html>").ToString();
    }

    /// <summary>"The model has 46 objects to export. IFC: 46 found, 20 compared by position. NWC: 46 found."</summary>
    public static string Summary(ExportReport r)
    {
        var s = $"The model has {r.ModelObjects} {(r.ModelObjects == 1 ? "object" : "objects")} to export.";
        foreach (var kind in r.Compared)
        {
            r.Found.TryGetValue(kind, out int found);
            r.Placed.TryGetValue(kind, out int placed);
            s += $" {kind}: {found} found" + (placed > 0 ? $", {placed} of them compared by position and size." : ".");
        }
        return s;
    }

    private static string Colour(string kind) => kind switch
    {
        ExportFinding.Missing => "#d11a2a",
        ExportFinding.Moved or ExportFinding.Shifted => "#1f5fa8",
        _ => "#c05a00",
    };

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
