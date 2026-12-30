namespace BimChecker.Core.DrawingMatch;

/// <summary>One drawn path of a PDF page: its layer, colour and points. Page points, x to the right, y DOWN from the top edge.</summary>
public sealed class SheetPath
{
    public string Layer = "";
    public double R, G, B;
    public bool Stroked, Filled;
    public double[] X = [], Y = [];

    public int Count => X.Length;
    /// <summary>The layer name without the attached file in front ("C-STRM-PIPE" of "…DM-55001|C-STRM-PIPE").</summary>
    public string Short => Layer.Substring(Layer.LastIndexOf('|') + 1);
    /// <summary>The attached file the layer comes from, or "" for a layer of the sheet itself.</summary>
    public string File => Layer.IndexOf('|') is var i and > 0 ? Layer.Substring(0, i) : "";
    public bool Is(SheetColour c) => Math.Abs(R - c.R) < 0.03 && Math.Abs(G - c.G) < 0.03 && Math.Abs(B - c.B) < 0.03;
    public (double X0, double Y0, double X1, double Y1) Box => (X.Min(), Y.Min(), X.Max(), Y.Max());
}

public readonly record struct SheetColour(double R, double G, double B)
{
    /// <summary>"#00FF40" as written in the project profile.</summary>
    public static SheetColour Parse(string hex)
    {
        hex = hex.Trim().TrimStart('#');
        if (hex.Length != 6) throw new FormatException($"Colour \"{hex}\" is not written as #RRGGBB.");
        return new SheetColour(Convert.ToInt32(hex.Substring(0, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(2, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(4, 2), 16) / 255.0);
    }
}

/// <summary>One line of text as written on the page: where it starts and ends (base line), so rotated text keeps its direction.</summary>
public sealed class SheetText
{
    public string Text = "";
    public double X0, Y0, X1, Y1, Size;
    public double Length => Math.Sqrt((X1 - X0) * (X1 - X0) + (Y1 - Y0) * (Y1 - Y0));
    public (double X, double Y) Direction => Length < 1e-6 ? (1, 0) : ((X1 - X0) / Length, (Y1 - Y0) / Length);
    public (double X, double Y) Middle => ((X0 + X1) / 2, (Y0 + Y1) / 2);
}

/// <summary>Lines of text that stand under each other and read as one label (name, CL, IL).</summary>
public sealed class SheetLabel
{
    public List<SheetText> Lines = [];
    public string First => Lines[0].Text.Trim();
    /// <summary>Outline of the label on the page, with a small margin: 4 corners.</summary>
    public (double X, double Y)[] Corners(double margin = 2)
    {
        var (ux, uy) = Lines[0].Direction;
        double vx = -uy, vy = ux; // down the label
        double a0 = double.MaxValue, a1 = double.MinValue, b0 = double.MaxValue, b1 = double.MinValue;
        foreach (var l in Lines)
            foreach (var (x, y) in new[] { (l.X0, l.Y0), (l.X1, l.Y1) })
            {
                double a = x * ux + y * uy, b = x * vx + y * vy;
                a0 = Math.Min(a0, a); a1 = Math.Max(a1, a); b0 = Math.Min(b0, b - l.Size); b1 = Math.Max(b1, b);
            }
        a0 -= margin; a1 += margin; b0 -= margin; b1 += margin;
        (double, double) P(double a, double b) => (a * ux + b * vx, a * uy + b * vy);
        return [P(a0, b0), P(a1, b0), P(a1, b1), P(a0, b1)];
    }
    /// <summary>Distance from a point to the label's outline box (0 inside).</summary>
    public double DistanceTo(double x, double y)
    {
        var (ux, uy) = Lines[0].Direction;
        double vx = -uy, vy = ux;
        var c = Corners(0);
        double a = x * ux + y * uy, b = x * vx + y * vy;
        double a0 = c[0].X * ux + c[0].Y * uy, a1 = c[1].X * ux + c[1].Y * uy, b0 = c[0].X * vx + c[0].Y * vy, b1 = c[2].X * vx + c[2].Y * vy;
        double da = Math.Max(Math.Max(a0 - a, 0), a - a1), db = Math.Max(Math.Max(b0 - b, 0), b - b1);
        return Math.Sqrt(da * da + db * db);
    }
    public (double X, double Y) Middle { get { var c = Corners(0); return ((c[0].X + c[2].X) / 2, (c[0].Y + c[2].Y) / 2); } }
}

/// <summary>What one PDF page shows: its linework with layers and colours, and its text. Read by the PDF reader, compared here.</summary>
public sealed class SheetGeometry
{
    public int Page = 1;
    public double Width, Height;
    /// <summary>The PDF was plotted with layer information ("Include layer information").</summary>
    public bool HasLayers;
    public List<string> Layers = [];
    public List<SheetPath> Paths = [];
    public List<SheetText> Texts = [];
    /// <summary>Why the page could not be read, or null.</summary>
    public string? Error;

    /// <summary>The attached files (xrefs) the layers come from.</summary>
    public IEnumerable<string> Files => Layers.Select(l => l.IndexOf('|') is var i and > 0 ? l.Substring(0, i) : "").Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Joins the text lines into labels: same direction, one under the other, overlapping along the line.</summary>
    public List<SheetLabel> Labels()
    {
        var labels = new List<SheetLabel>();
        // Top to bottom along each line's own "down" direction, so the first line of a label comes first.
        foreach (var t in Texts.Where(t => t.Text.Trim().Length > 0).OrderBy(t => { var (ux, uy) = t.Direction; return Math.Round(Math.Atan2(uy, ux), 2) * 1e7 + (-uy * t.X0 + ux * t.Y0); }))
        {
            var (ux, uy) = t.Direction;
            double vx = -uy, vy = ux;
            SheetLabel? home = null;
            foreach (var l in labels)
            {
                var last = l.Lines[l.Lines.Count - 1];
                var (lx, ly) = last.Direction;
                if (lx * ux + ly * uy < 0.9995) continue;
                if (Math.Max(t.Size, last.Size) > 1.3 * Math.Min(t.Size, last.Size)) continue; // another text style: another label
                double down = (t.X0 - last.X0) * vx + (t.Y0 - last.Y0) * vy;
                double size = Math.Max(t.Size, last.Size);
                if (down <= 0.3 * size || down > 2.4 * size + 2) continue;
                double a0 = t.X0 * ux + t.Y0 * uy, a1 = t.X1 * ux + t.Y1 * uy, b0 = last.X0 * ux + last.Y0 * uy, b1 = last.X1 * ux + last.Y1 * uy;
                if (a0 < b1 + 5 && a1 > b0 - 5) { home = l; break; }
            }
            if (home is null) labels.Add(home = new SheetLabel());
            home.Lines.Add(t);
        }
        return labels;
    }
}
