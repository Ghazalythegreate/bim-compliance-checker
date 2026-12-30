using BimChecker.Core.DrawingMatch;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;

namespace BimChecker.Pdf;

/// <summary>
/// Reads what a drawing PDF shows: every drawn path with its layer and colour, and every text with its direction.
/// The layers are the ones AutoCAD writes when the PDF is plotted with "Include layer information". Read-only.
/// </summary>
public static class PdfSheetReader
{
    public static SheetGeometry Read(string path, int pageNumber = 1)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = PdfDocument.Open(stream);
            return Read(doc, doc.GetPage(pageNumber));
        }
        catch (Exception ex) { return new SheetGeometry { Page = pageNumber, Error = "The PDF page could not be read: " + ex.Message }; }
    }

    public static SheetGeometry Read(PdfDocument doc, Page page)
    {
        double h = page.Height;
        var sheet = new SheetGeometry { Page = page.Number, Width = page.Width, Height = h };
        var names = LayerNames(doc, page);
        sheet.Layers = names.Values.Distinct().ToList();
        sheet.HasLayers = sheet.Layers.Count > 0;

        double[] ctm = [1, 0, 0, 1, 0, 0];
        (double, double, double) stroke = (0, 0, 0), fill = (0, 0, 0);
        var saved = new Stack<(double[] Ctm, (double, double, double) Stroke, (double, double, double) Fill)>();
        var layers = new List<string>();
        var subs = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? cur = null;
        (double X, double Y) P(double a, double b) { return (ctm[0] * a + ctm[2] * b + ctm[4], h - (ctm[1] * a + ctm[3] * b + ctm[5])); }
        void Paint(bool s, bool f)
        {
            string layer = "";
            for (int i = layers.Count - 1; i >= 0 && layer.Length == 0; i--) layer = layers[i];
            var c = s && !f ? stroke : fill;
            foreach (var q in subs)
                if (q.Count > 0)
                    sheet.Paths.Add(new SheetPath { Layer = layer, R = c.Item1, G = c.Item2, B = c.Item3, Stroked = s, Filled = f, X = q.Select(p => p.X).ToArray(), Y = q.Select(p => p.Y).ToArray() });
            subs.Clear(); cur = null;
        }
        void Close() { if (cur is { Count: > 0 }) cur.Add(cur[0]); }

        // The page content is taken as the PDF writes it (operands, then the operator) and read here, so the reading does
        // not depend on the version of the PDF library.
        byte[] content;
        using (var ms = new MemoryStream())
        {
            foreach (var op in page.Operations) { op.Write(ms); ms.WriteByte((byte)'\n'); }
            content = ms.ToArray();
        }
        var nums = new List<double>();
        string lastName = "", prevName = "";
        int i = 0, n = content.Length;
        bool White(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;
        bool Delim(byte c) => c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
        while (i < n)
        {
            byte c = content[i];
            if (White(c)) { i++; continue; }
            if (c == (byte)'%') { while (i < n && content[i] != 10 && content[i] != 13) i++; continue; }
            if (c == (byte)'(')
            {
                int depth = 0;
                for (; i < n; i++)
                {
                    if (content[i] == (byte)'\\') { i++; continue; }
                    if (content[i] == (byte)'(') depth++;
                    else if (content[i] == (byte)')' && --depth == 0) { i++; break; }
                }
                continue;
            }
            if (c == (byte)'<' || c == (byte)'>' || c == (byte)'[' || c == (byte)']' || c == (byte)'{' || c == (byte)'}')
            {
                if (c == (byte)'<' && i + 1 < n && content[i + 1] != (byte)'<') { while (i < n && content[i] != (byte)'>') i++; }
                i++; continue;
            }
            int start = i++;
            while (i < n && !White(content[i]) && !Delim(content[i])) i++;
            var tok = System.Text.Encoding.ASCII.GetString(content, start, i - start);
            if (tok[0] == '/') { prevName = lastName; lastName = tok.Substring(1); continue; }
            if ((char.IsDigit(tok[0]) || tok[0] is '-' or '+' or '.') && double.TryParse(tok, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) { nums.Add(v); continue; }
            double N(int fromEnd) => nums.Count >= fromEnd ? nums[nums.Count - fromEnd] : 0;
            switch (tok)
            {
                case "m": cur = [P(N(2), N(1))]; subs.Add(cur); break;
                case "l": cur?.Add(P(N(2), N(1))); break;
                case "c": cur?.Add(P(N(6), N(5))); cur?.Add(P(N(4), N(3))); cur?.Add(P(N(2), N(1))); break;
                case "v" or "y": cur?.Add(P(N(4), N(3))); cur?.Add(P(N(2), N(1))); break;
                case "h": Close(); break;
                case "re":
                    {
                        double x = N(4), y = N(3), w = N(2), hh = N(1);
                        subs.Add([P(x, y), P(x + w, y), P(x + w, y + hh), P(x, y + hh), P(x, y)]);
                        cur = null; break;
                    }
                case "S": Paint(true, false); break;
                case "s": Close(); Paint(true, false); break;
                case "f" or "F" or "f*": Paint(false, true); break;
                case "B" or "B*": Paint(true, true); break;
                case "b" or "b*": Close(); Paint(true, true); break;
                case "n": subs.Clear(); cur = null; break;
                case "cm":
                    if (nums.Count >= 6)
                    {
                        double[] a = [N(6), N(5), N(4), N(3), N(2), N(1)];
                        var b = ctm;
                        ctm = [a[0] * b[0] + a[1] * b[2], a[0] * b[1] + a[1] * b[3], a[2] * b[0] + a[3] * b[2], a[2] * b[1] + a[3] * b[3], a[4] * b[0] + a[5] * b[2] + b[4], a[4] * b[1] + a[5] * b[3] + b[5]];
                    }
                    break;
                case "q": saved.Push((ctm, stroke, fill)); break;
                case "Q": if (saved.Count > 0) (ctm, stroke, fill) = saved.Pop(); break;
                case "RG" or "G" or "K" or "SC" or "SCN": stroke = Of(nums, stroke); break;
                case "rg" or "g" or "k" or "sc" or "scn": fill = Of(nums, fill); break;
                case "BDC": layers.Add(prevName == "OC" && names.TryGetValue(lastName, out var layer) ? layer : ""); break;
                case "BMC": layers.Add(""); break;
                case "EMC": if (layers.Count > 0) layers.RemoveAt(layers.Count - 1); break;
            }
            nums.Clear(); lastName = prevName = "";
        }
        sheet.Texts = Texts(page, h);
        return sheet;
    }

    private static (double, double, double) Cmyk(double c, double m, double y, double k) => ((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k));
    private static (double, double, double) Of(List<double> v, (double, double, double) old) =>
        v.Count == 3 ? (v[0], v[1], v[2]) : v.Count == 1 ? (v[0], v[0], v[0]) : v.Count == 4 ? Cmyk(v[0], v[1], v[2], v[3]) : old;

    /// <summary>The page's layer table: the short names used in the page content, each with the layer's real name.</summary>
    private static Dictionary<string, string> LayerNames(PdfDocument doc, Page page)
    {
        var map = new Dictionary<string, string>();
        try
        {
            if (Dict(doc, page.Dictionary, "Resources") is not { } res || Dict(doc, res, "Properties") is not { } props) return map;
            foreach (var kv in props.Data)
                if (Resolve(doc, kv.Value) is DictionaryToken d && d.TryGet(NameToken.Create("Name"), out var name) && Resolve(doc, name) is { } text)
                    map[kv.Key] = text is StringToken s ? s.Data : text is HexToken x ? x.Data : text.ToString() ?? "";
        }
        catch (Exception) { /* no layer table: the sheet has no layers */ }
        return map;
    }

    internal static IToken? Resolve(PdfDocument doc, IToken? t)
    {
        for (int i = 0; i < 8 && t is IndirectReferenceToken r; i++) t = doc.Structure.GetObject(r.Data)?.Data;
        return t;
    }
    internal static DictionaryToken? Dict(PdfDocument doc, DictionaryToken d, string key) =>
        d.TryGet(NameToken.Create(key), out var t) ? Resolve(doc, t) as DictionaryToken : null;

    /// <summary>Letters that follow each other on one base line are one text. Works for text at any angle.</summary>
    private static List<SheetText> Texts(Page page, double h)
    {
        var list = new List<SheetText>();
        SheetText? run = null;
        var sb = new System.Text.StringBuilder();
        void End() { if (run is not null) { run.Text = sb.ToString(); if (run.Text.Trim().Length > 0) list.Add(run); } run = null; sb.Clear(); }
        foreach (var l in page.Letters)
        {
            double x0 = l.StartBaseLine.X, y0 = h - l.StartBaseLine.Y, x1 = l.EndBaseLine.X, y1 = h - l.EndBaseLine.Y;
            double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            double size = l.PointSize > 0 ? l.PointSize : l.FontSize;
            if (run is not null)
            {
                var (ux, uy) = run.Length > 1e-6 ? run.Direction : len > 1e-6 ? ((x1 - x0) / len, (y1 - y0) / len) : (1.0, 0.0);
                double along = (x0 - run.X1) * ux + (y0 - run.Y1) * uy, off = Math.Abs(-(x0 - run.X1) * uy + (y0 - run.Y1) * ux);
                bool same = len < 1e-6 || ((x1 - x0) * ux + (y1 - y0) * uy) / len > 0.999;
                if (!same || off > 1.5 || along < -3 || along > Math.Max(8, 0.9 * size)) End();
                else if (along > Math.Max(2.5, 0.28 * size) && sb.Length > 0 && sb[sb.Length - 1] != ' ' && l.Value != " ") sb.Append(' ');
            }
            run ??= new SheetText { X0 = x0, Y0 = y0, Size = size };
            sb.Append(l.Value);
            if (len > 1e-6 || sb.Length == 1) { run.X1 = x1; run.Y1 = y1; }
            run.Size = Math.Max(run.Size, size);
        }
        End();
        return list;
    }
}
