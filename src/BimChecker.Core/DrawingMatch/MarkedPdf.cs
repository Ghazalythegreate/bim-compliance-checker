using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BimChecker.Core.DrawingMatch;

/// <summary>
/// Writes a copy of a drawing PDF with the marks on it: on the plan only thin clouds and number discs, and after the
/// last page one or more list pages with the words of every number. A click on a disc goes to its line in the list, a
/// click on the number in the list goes back to the place on the sheet. The original page is not redrawn: the marks are
/// added as PDF comments (annotations) at the end of the file, so the sheet itself stays exactly as issued and each mark
/// can be selected, moved or deleted in a PDF reader. Written here without a PDF library, so it also runs inside Civil 3D.
/// </summary>
public static class MarkedPdf
{
    private const string Pink = "0.85 0 0.55", Orange = "0.85 0.4 0";
    private const double ListWidth = 1191, ListHeight = 842, Left = 60, RowLine = 12.5;
    private static readonly (string Head, double Width)[] Columns = [("No.", 34), ("Item", 170), ("On the drawing", 180), ("In the model", 180), ("What was found and what to do", 410), ("How sure", 97)];
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Encoding Latin = Encoding.GetEncoding("ISO-8859-1");

    // Widths of the letters of Helvetica and Helvetica Bold, characters 32 to 126, in 1/1000 of the font size.
    private static readonly int[] Regular = [278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584];
    private static readonly int[] Bold = [278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584];

    /// <summary>Width of a text in Helvetica, in points.</summary>
    public static double TextWidth(string text, double size, bool bold = false)
    {
        var table = bold ? Bold : Regular;
        double w = 0;
        foreach (var c in text) w += c >= 32 && c <= 126 ? table[c - 32] : 556;
        return w * size / 1000;
    }

    /// <summary>Breaks a text into lines that fit a width. A word longer than the width is cut.</summary>
    public static List<string> Wrap(string text, double width, double size = 10, bool bold = false)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var cur = "";
            foreach (var w in paragraph.Split(' '))
            {
                var word = w;
                while (TextWidth(word, size, bold) > width && word.Length > 1)
                {
                    int n = word.Length - 1;
                    while (n > 1 && TextWidth(word.Substring(0, n), size, bold) > width) n--;
                    if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                    lines.Add(word.Substring(0, n));
                    word = word.Substring(n);
                }
                var next = cur.Length == 0 ? word : cur + " " + word;
                if (cur.Length > 0 && TextWidth(next, size, bold) > width) { lines.Add(cur); cur = word; }
                else cur = next;
            }
            lines.Add(cur);
        }
        return lines;
    }

    // ---------------- the list pages ----------------

    private sealed class ListRow
    {
        public MarkRow Row = null!;
        public List<string>[] Cells = [];
        public double Height;
    }

    private sealed class ListBlock
    {
        public SheetMark Mark = null!;
        public List<ListRow> Rows = [];
        public int Page;
        /// <summary>From the top of its page.</summary>
        public double Y, Height;
    }

    private static List<string> SubLines(MarkPlan plan) => Wrap(plan.Sub + " Pink = the drawing and the model differ. Orange = for the team to confirm. Click a number to go to its place on the sheet.", ListWidth - 2 * Left, 10.5);

    /// <summary>Where the table starts on a list page, under the heading.</summary>
    private static double TableTop(MarkPlan plan) => 70 + 13 * (SubLines(plan).Count - 1) + 14;

    private static List<ListBlock> Layout(MarkPlan plan)
    {
        var blocks = new List<ListBlock>();
        double top = TableTop(plan) + 20, y = top;
        int page = 0;
        foreach (var m in plan.Marks)
        {
            var block = new ListBlock { Mark = m };
            foreach (var r in m.Rows)
            {
                var text = m.Placed || r != m.Rows[0] ? r.Text : r.Text.TrimEnd() + " (No mark on the sheet: there is no free place near it.)";
                var cells = new[] { Wrap(r.Item, Columns[1].Width - 12, 10, true), Wrap(r.OnDrawing, Columns[2].Width - 12), Wrap(r.InModel, Columns[3].Width - 12), Wrap(text, Columns[4].Width - 12) };
                block.Rows.Add(new ListRow { Row = r, Cells = cells, Height = cells.Max(c => c.Count) * RowLine + 9 });
            }
            block.Height = Math.Max(block.Rows.Sum(r => r.Height), 27);
            if (y + block.Height > ListHeight - 45 && y > top) { page++; y = top; }
            block.Page = page; block.Y = y;
            y += block.Height;
            blocks.Add(block);
        }
        return blocks;
    }

    /// <summary>How many list pages the marks need.</summary>
    public static int ListPageCount(MarkPlan plan) => plan.Marks.Count == 0 ? 0 : Layout(plan).Max(b => b.Page) + 1;

    // ---------------- writing ----------------

    /// <summary>Why this PDF cannot get marks, or null when it can.</summary>
    public static string? Write(string source, string target, MarkPlan plan)
    {
        byte[] pdf;
        try { pdf = File.ReadAllBytes(source); }
        catch (Exception ex) { return "The PDF could not be read: " + ex.Message; }
        try
        {
            var result = Add(pdf, plan);
            File.WriteAllBytes(target, result);
            return null;
        }
        catch (NotSupportedException ex) { return ex.Message; }
        catch (Exception ex) { return "The marked copy could not be written: " + ex.Message; }
    }

    public static byte[] Add(byte[] pdf, MarkPlan plan)
    {
        var raw = new Raw(pdf);
        int pageNumber = plan.Page;
        var pageId = raw.Page(pageNumber) ?? throw new NotSupportedException($"Page {pageNumber} was not found in the PDF, so the marks could not be put on it.");
        var page = raw.Dict(pageId);
        if (page.TryGetValue("Rotate", out var rot) && rot.Trim() is not ("0" or "")) throw new NotSupportedException("The PDF page is stored turned, so the marks could not be put on it. The Excel file and the text hold the same findings.");
        var box = Regex.Matches(page.TryGetValue("MediaBox", out var mb) ? raw.Resolve(mb) : "", @"-?\d+(?:\.\d+)?").Cast<Match>().Select(m => double.Parse(m.Value, Inv)).ToArray();
        if (box.Length != 4) throw new NotSupportedException("The size of the PDF page could not be read, so the marks could not be put on it.");
        double ox = box[0], top = box[3];
        int pagesId = raw.PagesRoot() ?? throw new NotSupportedException("The list of pages of the PDF could not be read, so the marked copy could not be written.");
        var pages = raw.Dict(pagesId);

        int next = raw.Size;
        var objects = new List<(int Id, byte[] Body)>();
        int Reserve() => next++;
        void Put(int id, string body) => objects.Add((id, Latin.GetBytes(body)));
        int New(string body) { int id = Reserve(); Put(id, body); return id; }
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

        // The list pages get their numbers first: the discs on the plan point to them.
        var blocks = Layout(plan);
        int listPages = blocks.Count == 0 ? 0 : blocks.Max(b => b.Page) + 1;
        var listIds = Enumerable.Range(0, listPages).Select(_ => Reserve()).ToList();
        var backLinks = listIds.Select(_ => new List<int>()).ToList();

        // A disc with its number: filled for "sure", white with a coloured ring for "team to confirm".
        string Disc(double cx, double cy, double r, int number, bool sure)
        {
            string colour = sure ? Pink : Orange, num = number.ToString(Inv);
            double f = r * (number < 100 ? 1.17 : 0.85);
            return $"q {(sure ? colour : "1 1 1")} rg {colour} RG 1.6 w {Circle(cx, cy, r - 0.8)} B Q\n" +
                   $"BT /HelvB {N(f)} Tf {(sure ? "1 1 1" : colour)} rg {N(cx - TextWidth(num, f, true) / 2)} {N(cy - f * 0.355)} Td ({num}) Tj ET\n";
        }

        foreach (var m in plan.Marks.Where(m => m.Placed))
        {
            string colour = m.Sure ? Pink : Orange, dash = m.Sure ? "[] 0 d" : "[4 2.2] 0 d";
            string contents = string.Join("\n", m.Rows.Select(r => $"{m.Number}. {(r.Sure ? "" : "Team to confirm. ")}{r.Text}"));
            if (m.Style == SheetMark.CloudStyle && m.Cloud.Length >= 3)
            {
                var sb = new StringBuilder($"q {colour} RG 1.3 w 1 j {dash}\n");
                double sign = 0;
                for (int i = 0; i < m.Cloud.Length; i++) { var u = m.Cloud[i]; var v = m.Cloud[(i + 1) % m.Cloud.Length]; sign += u.X * v.Y - v.X * u.Y; }
                sign = sign >= 0 ? 1 : -1;
                for (int i = 0; i < m.Cloud.Length; i++)
                {
                    var a = m.Cloud[i]; var b = m.Cloud[(i + 1) % m.Cloud.Length];
                    double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                    if (i == 0) { var s0 = P(a.X, a.Y); sb.Append($"{N(s0.X)} {N(s0.Y)} m\n"); }
                    if (m.Bump <= 0 || len < 1e-6) { var e0 = P(b.X, b.Y); sb.Append($"{N(e0.X)} {N(e0.Y)} l\n"); continue; }
                    int n = Math.Max(2, (int)Math.Round(len / (m.Bump * 2.6)));
                    double ux = dx / n, uy = dy / n, outX = sign * dy / len * m.Bump * 1.33, outY = -sign * dx / len * m.Bump * 1.33;
                    for (int k = 0; k < n; k++)
                    {
                        var c1 = P(a.X + ux * k + outX, a.Y + uy * k + outY); var c2 = P(a.X + ux * (k + 1) + outX, a.Y + uy * (k + 1) + outY); var e = P(a.X + ux * (k + 1), a.Y + uy * (k + 1));
                        sb.Append($"{N(c1.X)} {N(c1.Y)} {N(c2.X)} {N(c2.Y)} {N(e.X)} {N(e.Y)} c\n");
                    }
                }
                sb.Append("h S Q\n");
                var pts = m.Cloud.Select(p => P(p.X, p.Y)).ToList();
                double reach = m.Bump + 1.5;
                Annot("Polygon", pts.Min(p => p.X) - reach, pts.Min(p => p.Y) - reach, pts.Max(p => p.X) + reach, pts.Max(p => p.Y) + reach, colour, contents,
                    $"/Vertices [{string.Join(" ", pts.Select(p => N(p.X) + " " + N(p.Y)))}] /BS << /W 1.3 /S /{(m.Sure ? "S" : "D")}{(m.Sure ? "" : " /D [4 2.2]")} >>",
                    sb.ToString(), $"bimcheck-cloud-{m.Number}");
            }
            var tip = P(m.Tip.X, m.Tip.Y); var end = P(m.End.X, m.End.Y); var at = P(m.Disc.X, m.Disc.Y);
            string dot = m.Style == SheetMark.DotStyle ? $"q {colour} rg {Circle(tip.X, tip.Y, 1.6)} f Q\n" : "";
            Annot("Line", Math.Min(tip.X, end.X) - 2.5, Math.Min(tip.Y, end.Y) - 2.5, Math.Max(tip.X, end.X) + 2.5, Math.Max(tip.Y, end.Y) + 2.5, colour, "", $"/L [{N(tip.X)} {N(tip.Y)} {N(end.X)} {N(end.Y)}] /BS << /W 1.3 >>",
                $"q {colour} RG 1.3 w {N(tip.X)} {N(tip.Y)} m {N(end.X)} {N(end.Y)} l S Q\n{dot}", $"bimcheck-line-{m.Number}");
            const double r = SheetMarks.DiscRadius;
            Annot("Circle", at.X - r, at.Y - r, at.X + r, at.Y + r, colour, contents, "/BS << /W 1.6 >>", Disc(at.X, at.Y, r, m.Number, m.Sure), $"bimcheck-disc-{m.Number}");
            // A click on the disc goes to its line in the list.
            var block = blocks.First(b => b.Mark == m);
            annots.Add(New($"<< /Type /Annot /Subtype /Link /Rect [{N(at.X - r)} {N(at.Y - r)} {N(at.X + r)} {N(at.Y + r)}] /Border [0 0 0] /F 4 /NM (bimcheck-link-{m.Number}) /Dest [{listIds[block.Page]} 0 R /XYZ 0 {N(ListHeight - block.Y + 30)} null] >>"));
            // And the number in the list goes back to the place on the sheet.
            backLinks[block.Page].Add(New($"<< /Type /Annot /Subtype /Link /Rect [{N(Left)} {N(ListHeight - block.Y - block.Height)} {N(Left + Columns[0].Width)} {N(ListHeight - block.Y)}] /Border [0 0 0] /F 4 /NM (bimcheck-back-{m.Number}) /Dest [{pageId} 0 R /FitR {N(Math.Max(ox, at.X - 300))} {N(at.Y - 200)} {N(at.X + 300)} {N(at.Y + 200)}] >>"));
        }

        if (plan.Key is { } key && plan.KeyLines.Count > 0)
        {
            var (kx, kyTop) = P(key.X, key.Y);
            double ky = kyTop - key.Height;
            var sb = new StringBuilder($"q 1 1 1 rg 0 0 0 RG 0.8 w {N(kx)} {N(ky)} {N(key.Width)} {N(key.Height)} re B Q\n");
            for (int i = 0; i < plan.KeyLines.Count; i++)
                sb.Append($"BT /Helv 11 Tf 0 0 0 rg {N(kx + 9)} {N(kyTop - 16 - 15 * i)} Td {Str(plan.KeyLines[i])} Tj ET\n");
            Annot("FreeText", kx - 1, ky - 1, kx + key.Width + 1, kyTop + 1, "0 0 0", string.Join("\n", plan.KeyLines), "/DA (/Helv 11 Tf 0 g) /Q 0", sb.ToString(), "bimcheck-key");
        }

        // The list pages.
        var sub = SubLines(plan);
        double tableTop = TableTop(plan);
        var xs = new List<double> { Left };
        foreach (var c in Columns) xs.Add(xs[xs.Count - 1] + c.Width);
        for (int pg = 0; pg < listPages; pg++)
        {
            double H = ListHeight;
            var c = new StringBuilder();
            c.Append($"BT /HelvB 17 Tf 0 0 0 rg {N(Left)} {N(H - 52)} Td {Str(plan.Title + (listPages > 1 ? $" (list, page {pg + 1} of {listPages})" : ""))} Tj ET\n");
            for (int i = 0; i < sub.Count; i++) c.Append($"BT /Helv 10.5 Tf 0 0 0 rg {N(Left)} {N(H - 70 - 13 * i)} Td {Str(sub[i])} Tj ET\n");
            c.Append($"q 0.25 0.25 0.25 rg {N(Left)} {N(H - tableTop - 20)} {N(xs[xs.Count - 1] - Left)} 20 re f Q\n");
            for (int i = 0; i < Columns.Length; i++) c.Append($"BT /HelvB 10 Tf 1 1 1 rg {N(xs[i] + 6)} {N(H - tableTop - 14)} Td {Str(Columns[i].Head)} Tj ET\n");
            foreach (var b in blocks.Where(b => b.Page == pg))
            {
                c.Append(Disc(xs[0] + 15, H - b.Y - 14, 10, b.Mark.Number, b.Mark.Sure));
                double y = b.Y;
                foreach (var row in b.Rows)
                {
                    for (int i = 0; i < row.Cells.Length; i++)
                        for (int j = 0; j < row.Cells[i].Count; j++)
                            c.Append($"BT /{(i == 0 ? "HelvB" : "Helv")} 10 Tf 0 0 0 rg {N(xs[i + 1] + 6)} {N(H - y - 13.5 - RowLine * j)} Td {Str(row.Cells[i][j])} Tj ET\n");
                    c.Append($"BT /HelvB 10 Tf {(row.Row.Sure ? Pink : Orange)} rg {N(xs[5] + 6)} {N(H - y - 13.5)} Td ({(row.Row.Sure ? "Sure" : "Team to confirm")}) Tj ET\n");
                    y += row.Height;
                    if (row != b.Rows[b.Rows.Count - 1]) c.Append($"q 0.88 0.88 0.88 RG 0.5 w {N(xs[1])} {N(H - y)} m {N(xs[xs.Count - 1])} {N(H - y)} l S Q\n");
                }
                c.Append($"q 0.55 0.55 0.55 RG 0.7 w {N(Left)} {N(H - b.Y - b.Height)} m {N(xs[xs.Count - 1])} {N(H - b.Y - b.Height)} l S Q\n");
            }
            int content = Stream("", c.ToString());
            Put(listIds[pg], $"<< /Type /Page /BimCheckList true /Parent {pagesId} 0 R /MediaBox [0 0 {N(ListWidth)} {N(ListHeight)}] {fonts} /Contents {content} 0 R /Annots [{string.Join(" ", backLinks[pg].Select(i => i + " 0 R"))}] >>");
        }

        // The page again, with the new marks added to the comments it already has.
        var old = page.TryGetValue("Annots", out var an) ? Regex.Matches(raw.Resolve(an), @"(\d+)\s+(\d+)\s+R").Cast<Match>().Select(m => m.Value).ToList() : [];
        var kept = old.Where(reference => !raw.IsOurs(int.Parse(reference.Split(' ')[0], Inv))).ToList(); // a second run replaces our marks
        var all = kept.Concat(annots.Select(i => i + " 0 R"));
        var body = new StringBuilder("<<");
        foreach (var kv in page) if (kv.Key != "Annots") body.Append($" /{kv.Key} {kv.Value}");
        body.Append($" /Annots [{string.Join(" ", all)}] >>");
        objects.Add((pageId, Latin.GetBytes(body.ToString())));

        // The list of pages again, with the list pages after the last page.
        {
            var kids = Regex.Matches(pages.TryGetValue("Kids", out var kd) ? raw.Resolve(kd) : "", @"(\d+)\s+(\d+)\s+R").Cast<Match>().Select(m => m.Value).ToList();
            if (!int.TryParse(Regex.Match(pages.TryGetValue("Count", out var cnt) ? raw.Resolve(cnt) : "", @"\d+").Value, out int count)) throw new NotSupportedException("The number of pages of the PDF could not be read, so the marked copy could not be written.");
            var tree = new StringBuilder("<<");
            foreach (var kv in pages) if (kv.Key is not ("Kids" or "Count")) tree.Append($" /{kv.Key} {kv.Value}");
            // A copy that was marked before: its list pages are replaced, they do not pile up.
            var mine = kids.Where(k => raw.Body(int.Parse(k.Split(' ')[0], Inv)).Contains("/BimCheckList")).ToList();
            kids = kids.Except(mine).ToList();
            tree.Append($" /Kids [{string.Join(" ", kids.Concat(listIds.Select(i => i + " 0 R")))}] /Count {count - mine.Count + listPages} >>");
            objects.Add((pagesId, Latin.GetBytes(tree.ToString())));
        }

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
        public string Body(int id)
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

        /// <summary>The object that lists the pages of the file.</summary>
        public int? PagesRoot()
        {
            var catalog = Dict(int.Parse(Regex.Match(Root, @"\d+").Value, Inv));
            return catalog.TryGetValue("Pages", out var pages) && int.TryParse(Regex.Match(pages, @"\d+").Value, out int id) ? id : null;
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
