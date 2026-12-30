using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BimChecker.Core.DrawingMatch;

/// <summary>One mark to put on a copy of the sheet: a numbered cloud around the place and a note box next to it.</summary>
public sealed class SheetMark
{
    public int Number;
    /// <summary>Sure: solid pink cloud. Not sure (team to confirm): dashed orange cloud.</summary>
    public bool Sure;
    /// <summary>The area to cloud: x, y pairs, page points from the top left corner.</summary>
    public double[] Outline = [];
    /// <summary>The note box, top left corner and size, in the same points. First line is the heading.</summary>
    public double NoteX, NoteY, NoteWidth, NoteHeight;
    public List<string> Lines = [];
    /// <summary>The whole finding, kept inside the mark (a PDF reader shows it when the mark is opened).</summary>
    public string Text = "";
}

/// <summary>
/// Writes a copy of a drawing PDF with the marks on it. The original page is not redrawn: the marks are added as PDF
/// comments (annotations) at the end of the file, so the sheet itself stays exactly as issued and each mark can be
/// selected, moved or deleted in a PDF reader. Written here without a PDF library, so it also runs inside Civil 3D.
/// </summary>
public static class MarkedPdf
{
    private const double NoteFont = 11.5, Line = 15;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Encoding Latin = Encoding.GetEncoding("ISO-8859-1");

    /// <summary>Height of a note box with this many lines.</summary>
    public static double NoteHeight(int lines) => Line * lines + 9;

    /// <summary>Rough width of a text in Helvetica, in points.</summary>
    public static double TextWidth(string text, double size, bool bold = false)
    {
        double w = 0;
        foreach (var c in text) w += char.IsUpper(c) ? 0.69 : char.IsDigit(c) ? 0.556 : c is ' ' or '.' or ',' or ':' or ';' or 'i' or 'l' or 'j' or 't' or 'f' or '(' or ')' or '\'' or '-' ? 0.3 : c is 'm' or 'w' ? 0.8 : 0.53;
        return w * size * (bold ? 1.06 : 1);
    }

    /// <summary>Breaks a text into lines that fit a width.</summary>
    public static List<string> Wrap(string text, double width, double size = NoteFont, bool bold = false)
    {
        var lines = new List<string>();
        var cur = "";
        foreach (var word in text.Split(' '))
        {
            var next = cur.Length == 0 ? word : cur + " " + word;
            if (cur.Length > 0 && TextWidth(next, size, bold) > width) { lines.Add(cur); cur = word; }
            else cur = next;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    /// <summary>Why this PDF cannot get marks, or null when it can.</summary>
    public static string? Write(string source, string target, int page, IReadOnlyList<SheetMark> marks, (double X, double Y, double Width, List<string> Lines)? legend = null)
    {
        byte[] pdf;
        try { pdf = File.ReadAllBytes(source); }
        catch (Exception ex) { return "The PDF could not be read: " + ex.Message; }
        try
        {
            var result = Add(pdf, page, marks, legend);
            File.WriteAllBytes(target, result);
            return null;
        }
        catch (NotSupportedException ex) { return ex.Message; }
        catch (Exception ex) { return "The marked copy could not be written: " + ex.Message; }
    }

    public static byte[] Add(byte[] pdf, int pageNumber, IReadOnlyList<SheetMark> marks, (double X, double Y, double Width, List<string> Lines)? legend)
    {
        var raw = new Raw(pdf);
        var pageId = raw.Page(pageNumber) ?? throw new NotSupportedException($"Page {pageNumber} was not found in the PDF, so the marks could not be put on it.");
        var page = raw.Dict(pageId);
        if (page.TryGetValue("Rotate", out var rot) && rot.Trim() is not ("0" or "")) throw new NotSupportedException("The PDF page is stored turned, so the marks could not be put on it. The Excel file and the text hold the same findings.");
        var box = Regex.Matches(page.TryGetValue("MediaBox", out var mb) ? raw.Resolve(mb) : "", @"-?\d+(?:\.\d+)?").Cast<Match>().Select(m => double.Parse(m.Value, Inv)).ToArray();
        if (box.Length != 4) throw new NotSupportedException("The size of the PDF page could not be read, so the marks could not be put on it.");
        double ox = box[0], top = box[3];

        int next = raw.Size;
        var objects = new List<(int Id, byte[] Body)>();
        int New(string body) { objects.Add((next, Latin.GetBytes(body))); return next++; }
        int Stream(string dict, string content)
        {
            var bytes = Latin.GetBytes(content);
            var head = Latin.GetBytes($"<< {dict} /Length {bytes.Length} >>\nstream\n");
            objects.Add((next, [.. head, .. bytes, .. Latin.GetBytes("\nendstream")]));
            return next++;
        }
        int helv = New("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        int bold = New("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        string fonts = $"/Resources << /Font << /Helv {helv} 0 R /HelvB {bold} 0 R >> >>";
        string stamp = "D:" + DateTime.Now.ToString("yyyyMMddHHmmss", Inv);
        var annots = new List<int>();
        string N(double v) => Math.Round(v, 2).ToString("0.##", Inv);
        (double X, double Y) P(double x, double y) => (ox + x, top - y);

        int Annot(string subtype, double x0, double y0, double x1, double y1, string colour, string contents, string extra, string appearance, string name)
        {
            int ap = Stream($"/Type /XObject /Subtype /Form /FormType 1 /BBox [{N(x0)} {N(y0)} {N(x1)} {N(y1)}] {fonts}", appearance);
            int id = New($"<< /Type /Annot /Subtype /{subtype} /Rect [{N(x0)} {N(y0)} {N(x1)} {N(y1)}] /F 4 /P {pageId} 0 R /C [{colour}] /T {Str(ToolVersion.Name)} /Subj (Drawing against model) /NM {Str(name)} /M ({stamp}) /Contents {Str(contents)} {extra} /AP << /N {ap} 0 R >> >>");
            annots.Add(id);
            return id;
        }

        var notes = new List<Action>();
        foreach (var m in marks)
        {
            string colour = m.Sure ? "0.85 0 0.55" : "0.85 0.4 0";
            string dash = m.Sure ? "[] 0 d" : "[4 2.2] 0 d";
            var pts = new List<(double X, double Y)>();
            for (int i = 0; i + 1 < m.Outline.Length; i += 2) pts.Add(P(m.Outline[i], m.Outline[i + 1]));
            if (pts.Count < 3) continue;
            // Counter-clockwise, so the bumps of the cloud point outwards.
            double area = 0;
            for (int i = 0; i < pts.Count; i++) { var a = pts[i]; var b = pts[(i + 1) % pts.Count]; area += a.X * b.Y - b.X * a.Y; }
            if (area < 0) pts.Reverse();
            bool big = Math.Max(pts.Max(p => p.X) - pts.Min(p => p.X), pts.Max(p => p.Y) - pts.Min(p => p.Y)) > 90;
            double bump = big ? 9 : 6, width = big ? 1.8 : 1.3, reach = bump * 0.7 + width;
            var sb = new StringBuilder($"q {colour} RG {N(width)} w 1 j {dash}\n");
            bool first = true;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                int n = Math.Max(2, (int)(len / bump));
                double dx = (b.X - a.X) / n, dy = (b.Y - a.Y) / n;
                for (int k = 0; k < n; k++)
                {
                    double ux = a.X + dx * k, uy = a.Y + dy * k, vx = ux + dx, vy = uy + dy, f = big ? 0.6 : 0.5;
                    if (first) { sb.Append($"{N(ux)} {N(uy)} m\n"); first = false; }
                    sb.Append($"{N(ux + dy * f)} {N(uy - dx * f)} {N(vx + dy * f)} {N(vy - dx * f)} {N(vx)} {N(vy)} c\n");
                }
            }
            sb.Append("S Q\n");
            Annot("Polygon", pts.Min(p => p.X) - reach, pts.Min(p => p.Y) - reach, pts.Max(p => p.X) + reach, pts.Max(p => p.Y) + reach, colour, $"{m.Number}. {m.Text}",
                $"/Vertices [{string.Join(" ", pts.Select(p => N(p.X) + " " + N(p.Y)))}] /BE << /S /C /I 1 >> /BS << /W {N(width)} /S /{(m.Sure ? "S" : "D")}{(m.Sure ? "" : " /D [4 2.2]")} >>",
                sb.ToString(), $"bimcheck-cloud-{m.Number}");

            // The note box, and a line from it to the cloud.
            var (nx, nyTop) = P(m.NoteX, m.NoteY);
            double nw = m.NoteWidth, nh = m.NoteHeight, ny = nyTop - nh;
            double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y);
            var near = pts.OrderBy(p => Math.Pow(p.X - Math.Min(Math.Max(p.X, nx), nx + nw), 2) + Math.Pow(p.Y - Math.Min(Math.Max(p.Y, ny), ny + nh), 2)).First();
            double tx = (near.X + cx) / 2 * 0 + near.X, ty = near.Y;
            double ax = Math.Min(Math.Max(tx, nx), nx + nw), ay = Math.Min(Math.Max(ty, ny), ny + nh);
            if (Math.Abs(ax - tx) + Math.Abs(ay - ty) > 2)
                Annot("Line", Math.Min(ax, tx) - 2, Math.Min(ay, ty) - 2, Math.Max(ax, tx) + 2, Math.Max(ay, ty) + 2, colour, "", $"/L [{N(ax)} {N(ay)} {N(tx)} {N(ty)}] /BS << /W 1.4 >>",
                    $"q {colour} RG 1.4 w {N(ax)} {N(ay)} m {N(tx)} {N(ty)} l S Q\n", $"bimcheck-line-{m.Number}");
            notes.Add(() =>
            {
                var note = new StringBuilder($"q 1 1 1 rg {colour} RG 1.6 w {dash} {N(nx)} {N(ny)} {N(nw)} {N(nh)} re B Q\n");
                for (int i = 0; i < m.Lines.Count; i++)
                    note.Append($"BT /{(i == 0 ? "HelvB" : "Helv")} {N(NoteFont)} Tf {(i == 0 ? colour : "0 0 0")} rg {N(nx + 20)} {N(nyTop - Line * (i + 1))} Td {Str(m.Lines[i])} Tj ET\n");
                // The number, in a filled circle on the corner of the box.
                note.Append($"q {colour} rg {Circle(nx, nyTop - 10, 9)} f Q\n");
                string num = m.Number.ToString(Inv);
                note.Append($"BT /HelvB 12 Tf 1 1 1 rg {N(nx - TextWidth(num, 12, true) / 2)} {N(nyTop - 14.2)} Td ({num}) Tj ET\n");
                Annot("FreeText", nx - 10, ny - 1, nx + nw + 1, nyTop + 1, colour, $"{m.Number}. {m.Text}", $"/DA (/Helv {N(NoteFont)} Tf 0 g) /Q 0 /IT /FreeText", note.ToString(), $"bimcheck-note-{m.Number}");
            });
        }
        // The note boxes go on last, so a line to another cloud never runs over a note.
        foreach (var write in notes) write();

        if (legend is { } lg)
        {
            var (lx, lyTop) = P(lg.X, lg.Y);
            double lh = 15 * lg.Lines.Count + 36, ly = lyTop - lh;
            var sb = new StringBuilder($"q 1 1 1 rg 0 0 0 RG 1 w {N(lx)} {N(ly)} {N(lg.Width)} {N(lh)} re B Q\n");
            for (int i = 0; i < lg.Lines.Count; i++)
                sb.Append($"BT /{(i == 0 ? "HelvB" : "Helv")} {(i == 0 ? "11.5" : "10.5")} Tf 0 0 0 rg {N(lx + 8)} {N(lyTop - 15 * (i + 1))} Td {Str(lg.Lines[i])} Tj ET\n");
            double sy = ly + 14;
            sb.Append($"q 0.85 0 0.55 RG 2 w {N(lx + 8)} {N(sy)} m {N(lx + 42)} {N(sy)} l S Q\nBT /HelvB 11 Tf 0.85 0 0.55 rg {N(lx + 50)} {N(sy - 4)} Td (Sure: drawing and model differ) Tj ET\n");
            sb.Append($"q 0.85 0.4 0 RG 2 w [4 2.2] 0 d {N(lx + 268)} {N(sy)} m {N(lx + 302)} {N(sy)} l S Q\nBT /HelvB 11 Tf 0.85 0.4 0 rg {N(lx + 310)} {N(sy - 4)} Td (Team to confirm) Tj ET\n");
            Annot("FreeText", lx - 1, ly - 1, lx + lg.Width + 1, lyTop + 1, "0 0 0", string.Join("\n", lg.Lines), "/DA (/Helv 10.5 Tf 0 g) /Q 0", sb.ToString(), "bimcheck-legend");
        }

        // The page again, with the new marks added to the comments it already has.
        var old = page.TryGetValue("Annots", out var an) ? Regex.Matches(raw.Resolve(an), @"(\d+)\s+(\d+)\s+R").Cast<Match>().Select(m => m.Value).ToList() : [];
        var kept = old.Where(reference => !raw.IsOurs(int.Parse(reference.Split(' ')[0], Inv))).ToList(); // a second run replaces our marks
        var all = kept.Concat(annots.Select(i => i + " 0 R"));
        var body = new StringBuilder("<<");
        foreach (var kv in page) if (kv.Key != "Annots") body.Append($" /{kv.Key} {kv.Value}");
        body.Append($" /Annots [{string.Join(" ", all)}] >>");
        objects.Add((pageId, Latin.GetBytes(body.ToString())));

        // The update is added after the end of the file: new objects, their table, and where the table starts.
        using var ms = new MemoryStream();
        ms.Write(pdf, 0, pdf.Length);
        if (pdf.Length > 0 && pdf[pdf.Length - 1] != (byte)'\n') ms.WriteByte((byte)'\n');
        var offsets = new SortedDictionary<int, long>();
        foreach (var (id, bytes) in objects)
        {
            offsets[id] = ms.Position;
            var head = Latin.GetBytes($"{id} 0 obj\n");
            ms.Write(head, 0, head.Length); ms.Write(bytes, 0, bytes.Length);
            var tail = Latin.GetBytes("\nendobj\n");
            ms.Write(tail, 0, tail.Length);
        }
        long xref = ms.Position;
        var table = new StringBuilder("xref\n");
        var ids = offsets.Keys.ToList();
        for (int i = 0; i < ids.Count;)
        {
            int j = i;
            while (j + 1 < ids.Count && ids[j + 1] == ids[j] + 1) j++;
            table.Append($"{ids[i]} {j - i + 1}\n");
            for (int k = i; k <= j; k++) table.Append(offsets[ids[k]].ToString("0000000000", Inv) + " 00000 n \n");
            i = j + 1;
        }
        table.Append($"trailer\n<< /Size {next} /Root {raw.Root} /Prev {raw.StartXref}{(raw.Info is null ? "" : " /Info " + raw.Info)}{(raw.Id is null ? "" : " /ID " + raw.Id)} >>\nstartxref\n{xref}\n%%EOF\n");
        var t = Latin.GetBytes(table.ToString());
        ms.Write(t, 0, t.Length);
        return ms.ToArray();
    }

    private static string Circle(double x, double y, double r)
    {
        double k = 0.5523 * r;
        string N(double v) => Math.Round(v, 2).ToString("0.##", Inv);
        return $"{N(x + r)} {N(y)} m {N(x + r)} {N(y + k)} {N(x + k)} {N(y + r)} {N(x)} {N(y + r)} c {N(x - k)} {N(y + r)} {N(x - r)} {N(y + k)} {N(x - r)} {N(y)} c {N(x - r)} {N(y - k)} {N(x - k)} {N(y - r)} {N(x)} {N(y - r)} c {N(x + k)} {N(y - r)} {N(x + r)} {N(y - k)} {N(x + r)} {N(y)} c";
    }

    /// <summary>A PDF text string. Letters outside Western European become "?" (the built-in font has no others).</summary>
    private static string Str(string text)
    {
        var sb = new StringBuilder("(");
        foreach (var ch in text)
        {
            char c = ch switch { '\u2013' or '\u2014' => '-', '\u2018' or '\u2019' => '\'', '\u201C' or '\u201D' => '"', _ => ch };
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') { }
            else if (c < 32 || c > 255) sb.Append('?');
            else if (c > 126) sb.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
            else sb.Append(c);
        }
        return sb.Append(')').ToString();
    }

    /// <summary>Just enough reading of a PDF file to find a page and add to it.</summary>
    private sealed class Raw
    {
        private readonly byte[] _b;
        private readonly string _s;
        private readonly Dictionary<int, long> _at = [];
        public long StartXref;
        public int Size;
        public string Root = "";
        public string? Info, Id;

        public Raw(byte[] pdf)
        {
            _b = pdf; _s = Latin.GetString(pdf);
            int sx = _s.LastIndexOf("startxref", StringComparison.Ordinal);
            if (sx < 0 || !long.TryParse(Regex.Match(_s.Substring(sx + 9, Math.Min(40, _s.Length - sx - 9)), @"\d+").Value, out StartXref)) throw new NotSupportedException("The end of the PDF could not be read, so the marked copy could not be written.");
            long at = StartXref;
            for (int guard = 0; guard < 200 && at >= 0 && at < _s.Length; guard++)
            {
                int i = (int)at;
                if (string.CompareOrdinal(_s, i, "xref", 0, 4) != 0) throw new NotSupportedException("This PDF keeps its table of contents in a packed form that the checker does not write yet, so the marked copy could not be written. The Excel file and the text hold the same findings.");
                i += 4;
                int tr = _s.IndexOf("trailer", i, StringComparison.Ordinal);
                if (tr < 0) throw new NotSupportedException("The table at the end of the PDF could not be read, so the marked copy could not be written.");
                foreach (Match sub in Regex.Matches(_s.Substring(i, tr - i), @"(\d+)\s+(\d+)\s*[\r\n]+((?:\d{10} \d{5} [nf]\s*)+)"))
                {
                    int first = int.Parse(sub.Groups[1].Value, Inv), k = 0;
                    foreach (Match e in Regex.Matches(sub.Groups[3].Value, @"(\d{10}) (\d{5}) ([nf])"))
                    {
                        if (e.Groups[3].Value == "n" && !_at.ContainsKey(first + k)) _at[first + k] = long.Parse(e.Groups[1].Value, Inv);
                        k++;
                    }
                }
                int end = Close(tr + 7);
                var trailer = Fields(_s.Substring(tr + 7, end - tr - 7));
                if (guard == 0)
                {
                    if (trailer.ContainsKey("Encrypt")) throw new NotSupportedException("The PDF is protected with a password, so the marked copy could not be written. The Excel file and the text hold the same findings.");
                    Root = trailer.TryGetValue("Root", out var root) ? root.Trim() : throw new NotSupportedException("The PDF has no start page entry, so the marked copy could not be written.");
                    Info = trailer.TryGetValue("Info", out var info) ? info.Trim() : null;
                    Id = trailer.TryGetValue("ID", out var id) ? id.Trim() : null;
                    Size = trailer.TryGetValue("Size", out var size) ? int.Parse(size.Trim(), Inv) : _at.Keys.DefaultIfEmpty(0).Max() + 1;
                }
                if (trailer.ContainsKey("XRefStm")) throw new NotSupportedException("This PDF keeps part of its table of contents in a packed form that the checker does not write yet, so the marked copy could not be written. The Excel file and the text hold the same findings.");
                if (!trailer.TryGetValue("Prev", out var prev) || !long.TryParse(prev.Trim(), out at)) break;
            }
            Size = Math.Max(Size, _at.Keys.DefaultIfEmpty(0).Max() + 1);
        }

        /// <summary>The end of the dictionary that starts at or after "from".</summary>
        private int Close(int from)
        {
            int i = _s.IndexOf("<<", from, StringComparison.Ordinal), depth = 0;
            if (i < 0) throw new NotSupportedException("A part of the PDF could not be read, so the marked copy could not be written.");
            for (; i < _s.Length - 1; i++)
            {
                if (_s[i] == '(') { i = SkipString(_s, i); continue; }
                if (_s[i] == '<' && _s[i + 1] == '<') { depth++; i++; }
                else if (_s[i] == '>' && _s[i + 1] == '>') { depth--; i++; if (depth == 0) return i + 1; }
            }
            throw new NotSupportedException("A part of the PDF could not be read, so the marked copy could not be written.");
        }

        private static int SkipString(string s, int i)
        {
            int depth = 0;
            for (; i < s.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '(') depth++;
                else if (s[i] == ')' && --depth == 0) return i;
            }
            return s.Length - 1;
        }

        /// <summary>The body of an object: the text between "obj" and "endobj" (or the stream).</summary>
        private string Body(int id)
        {
            if (!_at.TryGetValue(id, out var at)) return "";
            var m = Regex.Match(_s.Substring((int)at, Math.Min(40, _s.Length - (int)at)), @"^\s*\d+\s+\d+\s+obj");
            if (!m.Success) return "";
            int start = (int)at + m.Length;
            int next = _s.IndexOf("<<", start, StringComparison.Ordinal), endobj = _s.IndexOf("endobj", start, StringComparison.Ordinal);
            if (endobj < 0) endobj = _s.Length;
            if (next >= 0 && next < endobj && _s.Substring(start, next - start).Trim().Length == 0) return _s.Substring(next, Close(next) - next);
            return _s.Substring(start, endobj - start);
        }

        /// <summary>The fields of an object that is a dictionary: name to the text of its value.</summary>
        public Dictionary<string, string> Dict(int id) => Fields(Body(id));

        /// <summary>The value itself when it is written in place, or the body of the object it points to.</summary>
        public string Resolve(string value)
        {
            for (int i = 0; i < 8; i++)
            {
                var m = Regex.Match(value, @"^\s*(\d+)\s+\d+\s+R\s*$");
                if (!m.Success) return value;
                value = Body(int.Parse(m.Groups[1].Value, Inv));
            }
            return value;
        }

        /// <summary>One of the marks this checker wrote earlier.</summary>
        public bool IsOurs(int id) => Body(id).Contains("/NM (bimcheck-");

        private static Dictionary<string, string> Fields(string dict)
        {
            var map = new Dictionary<string, string>();
            int i = dict.IndexOf("<<", StringComparison.Ordinal);
            if (i < 0) return map;
            i += 2;
            while (i < dict.Length)
            {
                while (i < dict.Length && char.IsWhiteSpace(dict[i])) i++;
                if (i >= dict.Length || dict[i] != '/') break;
                int k = i + 1;
                while (k < dict.Length && !char.IsWhiteSpace(dict[k]) && "/<>[]()".IndexOf(dict[k]) < 0) k++;
                string key = dict.Substring(i + 1, k - i - 1);
                int v = k, depth = 0;
                for (; k < dict.Length; k++)
                {
                    char c = dict[k];
                    if (c == '(') { k = SkipString(dict, k); continue; }
                    if (c == '<' && k + 1 < dict.Length && dict[k + 1] == '<') { depth++; k++; continue; }
                    if (c == '>' && k + 1 < dict.Length && dict[k + 1] == '>') { if (depth == 0) break; depth--; k++; continue; }
                    if (c == '[') depth++;
                    else if (c == ']') depth--;
                    else if (c == '/' && depth == 0 && k > v && dict.Substring(v, k - v).Trim().Length > 0) break;
                }
                map[key] = dict.Substring(v, k - v).Trim();
                i = k;
            }
            return map;
        }

        public int? Page(int number)
        {
            var catalog = Dict(int.Parse(Regex.Match(Root, @"\d+").Value, Inv));
            if (!catalog.TryGetValue("Pages", out var pages)) return null;
            int count = 0;
            return Find(int.Parse(Regex.Match(pages, @"\d+").Value, Inv), number, ref count, 0);
        }

        private int? Find(int node, int number, ref int count, int depth)
        {
            if (depth > 40) return null;
            var d = Dict(node);
            if (!d.TryGetValue("Kids", out var kids)) return ++count == number ? node : null;
            foreach (Match m in Regex.Matches(Resolve(kids), @"(\d+)\s+\d+\s+R"))
                if (Find(int.Parse(m.Groups[1].Value, Inv), number, ref count, depth + 1) is { } found) return found;
            return null;
        }
    }
}
