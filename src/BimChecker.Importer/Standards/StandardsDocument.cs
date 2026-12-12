using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace BimChecker.Importer.Standards;

/// <summary>A piece of a standards document with a location that can be cited ("Object Naming > Table 27", "Data!B6").</summary>
public sealed record DocumentChunk(string Location, string Text);

/// <summary>A code list found in a document: an Excel table, a sheet range or a Word table with a Code/Abbreviation column.</summary>
public sealed record CodeTable(string Id, string Key, string Title, string Location, Dictionary<string, string> Codes, List<string>? ExtraColumns = null)
{
    /// <summary>Further columns per code (e.g. a reference to another table), code -> column -> value.</summary>
    public Dictionary<string, Dictionary<string, string>> Extra { get; init; } = new();
}

/// <summary>
/// The text of a client standard (BEP, EIR, naming convention, LOIN, MIDP) with citeable locations,
/// plus the code tables it contains. Word: heading path + paragraphs + tables (with their "Table N" captions).
/// Excel: each sheet as cells with addresses; code tables are pulled out whole so long lists are not lost.
/// </summary>
public sealed class StandardsDocument
{
    public required string Path { get; init; }
    /// <summary>Display name: file name without the upload prefix.</summary>
    public required string Name { get; init; }
    /// <summary>Document number found in the file name or title block, e.g. "PLN-BM-000002".</summary>
    public string? Number { get; set; }
    public string? Title { get; set; }
    public string? Revision { get; set; }
    public List<DocumentChunk> Chunks { get; } = [];
    public List<CodeTable> CodeTables { get; } = [];

    private static readonly Regex UploadPrefix = new(@"^[0-9a-f]{8}-", RegexOptions.IgnoreCase);
    private static readonly Regex DocNumber = new(@"[A-Z]{3}-[A-Z]{2}-\d{6}|[A-Z]\d{4}-[A-Z]{3}-[A-Z]{3}-[A-Z]{2}-\d{5}");

    private static readonly Regex FileRevision = new(@"-[A-Z]{2,4}-\d{5,6}-(?<rev>[A-Z]{1,2}\d?|\d{2})(?=$|[_ .])", RegexOptions.IgnoreCase);

    public static StandardsDocument Read(string path)
    {
        var name = UploadPrefix.Replace(System.IO.Path.GetFileName(path), "");
        var doc = new StandardsDocument { Path = path, Name = name, Number = DocNumber.Match(name) is { Success: true } m ? m.Value : null };
        // A controlled file name carries the revision right after the document number's series:
        // ...-BDS-DC-000001-04_EDMS_NAMING_CONVENTION.pdf -> 04.
        if (FileRevision.Match(System.IO.Path.GetFileNameWithoutExtension(name)) is { Success: true } fr) doc.Revision = fr.Groups["rev"].Value;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".docx" or ".docm") ReadWord(doc);
        else if (ext is ".xlsx" or ".xlsm") ReadExcel(doc);
        else if (ext is ".pdf") ReadPdf(doc);
        else if (ext is ".txt" or ".md") doc.Chunks.Add(new("text", File.ReadAllText(path)));
        else throw new InvalidDataException($"Unsupported document type '{ext}'. Use .docx, .xlsx, .pdf, .txt or .md.");
        // Two lists with the same title would share one profile code list: keep them apart by where they sit.
        foreach (var g in doc.CodeTables.GroupBy(t => t.Key).Where(g => g.Count() > 1).ToList())
            foreach (var t in g.Skip(1).ToList())
            {
                var i = doc.CodeTables.IndexOf(t);
                doc.CodeTables[i] = t with { Key = t.Key + "-" + Slug(t.Location.Split('!')[0]) };
            }
        return doc;
    }

    // ---------------- Word ----------------

    private static readonly Regex Caption = new(@"^(Table|Figure)\s+\d+\b", RegexOptions.IgnoreCase);

    private static void ReadWord(StandardsDocument doc)
    {
        using var word = WordprocessingDocument.Open(doc.Path, false);
        var main = word.MainDocumentPart ?? throw new InvalidDataException("Word file has no body.");
        doc.Title = word.PackageProperties.Title is { Length: > 0 } t ? t : null;
        var headingLevels = HeadingStyles(main);

        var path = new List<string>();
        string? lastCaption = null;
        int tableNo = 0;
        var para = new StringBuilder();
        string Loc() => path.Count == 0 ? "(start)" : string.Join(" > ", path);
        void Flush()
        {
            if (para.Length == 0) return;
            doc.Chunks.Add(new(Loc(), para.ToString().Trim()));
            para.Clear();
        }

        foreach (var el in main.Document.Body!.ChildElements)
        {
            if (el is W.Paragraph p)
            {
                var text = Text(p);
                if (text.Length == 0) continue;
                var styleId = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
                var outline = p.ParagraphProperties?.OutlineLevel?.Val?.Value;
                int? level = styleId is not null && headingLevels.TryGetValue(styleId, out var lv) ? lv : outline is int o && o < 9 ? o + 1 : null;
                if (level is int l && text.Length < 200)
                {
                    Flush();
                    while (path.Count >= l) path.RemoveAt(path.Count - 1);
                    while (path.Count < l - 1) path.Add("");
                    path.Add(text);
                    lastCaption = null;
                    continue;
                }
                if (Caption.IsMatch(text) && text.Length < 140 && !text.Contains('\t'))
                {
                    Flush();
                    lastCaption = text;
                    continue;
                }
                if (para.Length + text.Length > 1500) Flush();
                para.AppendLine(text);
            }
            else if (el is W.Table table)
            {
                Flush();
                tableNo++;
                var label = lastCaption ?? $"table {tableNo}";
                var rows = table.Elements<W.TableRow>()
                    .Select(r => r.Elements<W.TableCell>().Select(c => Clean(string.Join(" ", c.Elements<W.Paragraph>().Select(Text)))).ToList())
                    .Where(r => r.Any(c => c.Length > 0))
                    .ToList();
                var sb = new StringBuilder();
                foreach (var r in rows) sb.AppendLine("| " + string.Join(" | ", r) + " |");
                var loc = $"{Loc()} > {label}".TrimStart(' ', '>');
                doc.Chunks.Add(new(loc, sb.ToString().TrimEnd()));
                if (CodeTableFromRows(rows, $"W{tableNo}", label, loc) is { } ct) doc.CodeTables.Add(ct);
                // Revision history table: "Rev. | Status | ..." -> the last row's revision is the current one.
                if (doc.Revision is null && rows.Count > 1 && Regex.IsMatch(rows[0][0], @"^rev(ision)?\.?\s*(no\.?)?$", RegexOptions.IgnoreCase))
                    doc.Revision = rows.Skip(1).Select(r => r[0]).LastOrDefault(LooksLikeRevision);
                lastCaption = null;
            }
        }
        Flush();
    }

    private static Dictionary<string, int> HeadingStyles(MainDocumentPart main)
    {
        var map = new Dictionary<string, int>();
        var styles = main.StyleDefinitionsPart?.Styles?.Elements<W.Style>() ?? [];
        foreach (var s in styles)
        {
            var id = s.StyleId?.Value;
            var name = s.StyleName?.Val?.Value ?? "";
            var m = Regex.Match(name, @"^heading\s*(\d)$", RegexOptions.IgnoreCase);
            if (id is not null && m.Success) map[id] = int.Parse(m.Groups[1].Value);
            else if (id is not null && s.StyleParagraphProperties?.OutlineLevel?.Val?.Value is int o && o < 9 && name.Contains("eading")) map[id] = o + 1;
        }
        return map;
    }

    private static string Text(W.Paragraph p) =>
        Clean(string.Concat(p.Descendants().Select(d => d switch
        {
            W.Text t => t.Text,
            W.TabChar => "\t",
            W.Break => " ",
            _ => "",
        })));

    // ---------------- PDF ----------------

    // "4.1.2 References", "6.3.3 Object Naming Convention", "3 PROJECT INFORMATION" - numbered headings.
    private static readonly Regex PdfHeading = new(@"^(\d{1,2}(\.\d{1,2}){0,3})\.?\s+([A-Z][^.]{2,90})$");
    private static readonly Regex DotLeader = new(@"\.{5,}\s*\d*\s*$");

    /// <summary>
    /// PDF text in reading order, grouped by numbered section heading, with the page number in each location.
    /// Tables come through as lines of text (PDF has no table structure); repeated page headers/footers are dropped.
    /// </summary>
    private static void ReadPdf(StandardsDocument doc)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(doc.Path);
        var pages = pdf.GetPages().Select(p => (p.Number, Lines: UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor
            .GetText(p).Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0).ToList())).ToList();
        doc.Title ??= pdf.Information.Title is { Length: > 0 } t ? t : null;

        // Lines on most pages (running headers, footers, confidentiality notes) are noise.
        var repeated = pages.SelectMany(p => p.Lines.Distinct()).GroupBy(l => Regex.Replace(l, @"\d+", "#"))
                            .Where(g => g.Count() > Math.Max(3, pages.Count / 2)).Select(g => g.Key).ToHashSet();

        // The table of contents (lines with dot leaders) is the most reliable list of headings when there is one.
        var toc = pages.SelectMany(p => p.Lines).Where(l => DotLeader.IsMatch(l))
                       .Select(l => PdfHeading.Match(DotLeader.Replace(l, "").Trim()))
                       .Where(m => m.Success).Select(m => Norm(m.Groups[1].Value + " " + m.Groups[3].Value)).ToHashSet();
        static string Norm(string x) => Regex.Replace(x, @"[^A-Za-z0-9]+", "").ToUpperInvariant();

        string section = "(start)";
        int[] current = [0];
        var sb = new StringBuilder();
        int sectionPage = 1;
        // Numbered table rows ("5 Construction Sequencing Support") look like headings; a real heading continues the
        // numbering: same or next chapter, and later than the current section.
        bool FollowsOn(int[] n)
        {
            if (n[0] != current[0] && n[0] != current[0] + 1) return false;
            for (int i = 0; i < Math.Min(n.Length, current.Length); i++)
                if (n[i] != current[i]) return n[i] > current[i] && n.Skip(i + 1).All(x => x == 1);
            return n.Length > current.Length && n.Skip(current.Length).All(x => x == 1);
        }
        void Flush()
        {
            if (sb.Length > 0) doc.Chunks.Add(new($"{section} (p. {sectionPage})", sb.ToString().TrimEnd()));
            sb.Clear();
        }
        foreach (var (number, lines) in pages)
        {
            foreach (var line in lines)
            {
                if (repeated.Contains(Regex.Replace(line, @"\d+", "#")) || DotLeader.IsMatch(line)) continue;
                if (PdfHeading.Match(line) is { Success: true } h && h.Groups[3].Value.Count(char.IsLetter) >= 3
                    && h.Groups[1].Value.Split('.').Select(int.Parse).ToArray() is var num
                    && (toc.Count > 5 ? toc.Contains(Norm(h.Groups[1].Value + " " + h.Groups[3].Value)) : FollowsOn(num)))
                {
                    Flush();
                    current = num;
                    section = $"{h.Groups[1].Value} {h.Groups[3].Value.Trim()}";
                    sectionPage = number;
                    continue;
                }
                if (Caption.IsMatch(line) && line.Length < 140) { Flush(); sectionPage = number; sb.AppendLine($"[{line}]"); continue; }
                if (sb.Length > 3000) { Flush(); sectionPage = number; }
                if (sb.Length == 0) sectionPage = number;
                sb.AppendLine(line);
            }
        }
        Flush();

        // Revision: "Revision Log" tables list AA, AB...; also the document number suffix (P2426-...-00004-AB).
        var all = string.Join("\n", pages.Take(3).SelectMany(p => p.Lines));
        if (doc.Revision is null && Regex.Match(doc.Name, @"-(?<rev>[A-Z]{1,2}\d?|\d{2})\.pdf$", RegexOptions.IgnoreCase) is { Success: true } fm) doc.Revision = fm.Groups["rev"].Value;
        if (doc.Revision is null && Regex.Match(all, @"\b[A-Z]{1,6}\d{0,6}(-[A-Z0-9]{2,6}){2,7}-\d{3,6}-(?<rev>[A-Z]{1,2}|\d{2})\b") is { Success: true } m) doc.Revision = m.Groups["rev"].Value;
    }

    // ---------------- Excel ----------------

    private static readonly Regex CodeHeader = new(@"^(abbr(eviation)?s?|codes?|acronyms?|prefix|.*\bcode)$", RegexOptions.IgnoreCase);
    private static readonly Regex NameHeader = new(@"(name|description|meaning|categor|discipline|originator|hosting|title|type|value|definition)", RegexOptions.IgnoreCase);

    private static void ReadExcel(StandardsDocument doc)
    {
        using var wb = new XLWorkbook(doc.Path);
        foreach (var ws in wb.Worksheets.Where(w => w.Visibility == XLWorksheetVisibility.Visible))
        {
            var used = ws.RangeUsed();
            if (used is null) continue;
            var inTable = new HashSet<(int, int)>();

            // 1. Named Excel tables with a code/abbreviation column.
            foreach (var t in ws.Tables.OrderBy(t => t.RangeAddress.FirstAddress.ColumnNumber).ThenBy(t => t.RangeAddress.FirstAddress.RowNumber))
            {
                var ct = CodeTableFromExcelTable(ws, t);
                if (ct is null) continue;
                doc.CodeTables.Add(ct);
                foreach (var c in t.DataRange?.Cells() ?? Enumerable.Empty<IXLCell>()) inTable.Add((c.Address.RowNumber, c.Address.ColumnNumber));
            }
            // 2. Named ranges (Formulas > Name Manager) of two columns: name | code.
            foreach (var ct in CodeTablesFromNames(wb, ws, inTable)) doc.CodeTables.Add(ct);
            // 3. Plain ranges with a header pair like "Discipline Code | Discipline Name".
            foreach (var ct in CodeTablesFromRanges(ws, used, inTable)) doc.CodeTables.Add(ct);

            // Title block values (revision, document number) are commonly "Label: | value" pairs.
            for (int r = used.FirstRow().RowNumber(); r <= Math.Min(used.LastRow().RowNumber(), 40); r++)
                for (int c = used.FirstColumn().ColumnNumber(); c <= Math.Min(used.LastColumn().ColumnNumber(), 15); c++)
                {
                    var label = CellText(ws.Cell(r, c)).ToLowerInvariant();
                    if (label.Length == 0 || label.Length > 30) continue;
                    var value = NextValue(ws, r, c);
                    if (value is null) continue;
                    if (doc.Revision is null && Regex.IsMatch(label, @"^rev(ision)?\.?\s*(no|number)?\.?:?$"))
                    {
                        if (LooksLikeRevision(value)) doc.Revision = value;
                        else
                        {
                            // A revision history table: the label is a column header; the latest revision is the last one below it.
                            string? last = null;
                            // Stop at the first empty cell; skip notes such as "08 DMP" between revisions.
                            for (int rr = r + 1; rr <= r + 60 && CellText(ws.Cell(rr, c)).Length > 0; rr++)
                                if (LooksLikeRevision(CellText(ws.Cell(rr, c)))) last = CellText(ws.Cell(rr, c));
                            if (last is not null) doc.Revision = last;
                        }
                    }
                    if (doc.Title is null && Regex.IsMatch(label, @"^(document\s+title:?|title:|document\s+name:?)$")) doc.Title = value;
                }

            // The rest of the sheet as addressed text, one line per row.
            var sb = new StringBuilder();
            foreach (var row in used.Rows())
            {
                var cells = row.Cells()
                    .Where(c => !inTable.Contains((c.Address.RowNumber, c.Address.ColumnNumber)))
                    .Select(c => (c.Address.ToString(), CellText(c)))
                    .Where(c => c.Item2.Length > 0)
                    .ToList();
                if (cells.Count == 0) continue;
                var line = string.Join(" | ", cells.Select(c => $"[{c.Item1}] {c.Item2}"));
                if (sb.Length + line.Length > 6000) { doc.Chunks.Add(new(ws.Name, sb.ToString().TrimEnd())); sb.Clear(); }
                sb.AppendLine(line);
            }
            if (sb.Length > 0) doc.Chunks.Add(new(ws.Name, sb.ToString().TrimEnd()));
        }
    }

    private static bool LooksLikeRevision(string v) => Regex.IsMatch(v.Trim(), @"^(P|C|R|Rev\s*)?[A-Z]?\d{1,3}(\.\d+)?[A-Z]?$|^[A-Z]$", RegexOptions.IgnoreCase);

    private static string? NextValue(IXLWorksheet ws, int r, int c)
    {
        for (int k = 1; k <= 3; k++)
        {
            var v = CellText(ws.Cell(r, c + k));
            if (v.Length > 0) return v;
        }
        return null;
    }

    private static readonly Regex CodeLike = new(@"^[A-Z0-9~_/]{1,6}$");

    /// <summary>
    /// Header words vary by client ("ABBREVIATION", "CODE", "CHARACTERS"...), so also recognise a code column by its
    /// content: nearly all values are short upper-case codes while a neighbouring column holds longer names.
    /// </summary>
    private static int CodeColumnByContent(IXLTable t, int columns)
    {
        var rows = t.DataRange?.Rows().Take(200).ToList() ?? [];
        if (rows.Count < 3 || columns < 2) return -1;
        var stats = Enumerable.Range(1, columns).Select(c =>
        {
            var values = rows.Select(r => CellText(r.Cell(c))).Where(v => v.Length > 0).ToList();
            // Codes are unique; a column of repeated short values (colours, line weights) is not a code list.
            double unique = values.Count == 0 ? 0 : values.Distinct().Count() / (double)values.Count;
            return (Col: c - 1, Filled: values.Count, CodeShare: values.Count == 0 || unique < 0.9 ? 0 : values.Count(v => CodeLike.IsMatch(v)) / (double)values.Count,
                    AvgLen: values.Count == 0 ? 0 : values.Average(v => v.Length));
        }).ToList();
        var code = stats.Where(s => s.Filled >= 3 && s.CodeShare >= 0.8).OrderByDescending(s => s.CodeShare).FirstOrDefault();
        if (code.Filled == 0) return -1;
        return stats.Any(s => s.Col != code.Col && s.AvgLen > code.AvgLen + 2) ? code.Col : -1;
    }

    private static CodeTable? CodeTableFromExcelTable(IXLWorksheet ws, IXLTable t)
    {
        var headers = t.Fields.Select(f => f.Name).ToList();
        int codeCol = headers.FindIndex(h => CodeHeader.IsMatch(h.Trim()));
        if (codeCol < 0) codeCol = CodeColumnByContent(t, headers.Count);
        if (codeCol < 0) return null;
        int nameCol = headers.FindIndex(h => h != headers[codeCol] && NameHeader.IsMatch(h));
        if (nameCol < 0) nameCol = codeCol == 0 ? 1 : 0;
        if (nameCol >= headers.Count) return null;

        var first = t.RangeAddress.FirstAddress;
        // Title: the cell above the table header (e.g. "Architectural" above CATEGORIES | ABBREVIATION).
        var above = CellText(ws.Cell(first.RowNumber - 1, first.ColumnNumber));
        var title = above.Length is > 0 and < 60 ? $"{above} {headers[nameCol]}" : headers[nameCol];
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        var extra = new Dictionary<string, Dictionary<string, string>>();
        foreach (var row in t.DataRange?.Rows() ?? Enumerable.Empty<IXLTableRow>())
        {
            var code = CellText(row.Cell(codeCol + 1));
            var meaning = CellText(row.Cell(nameCol + 1));
            if (code.Length == 0 || code.StartsWith("#")) continue;
            codes.TryAdd(code, meaning);
            var more = new Dictionary<string, string>();
            for (int i = 0; i < headers.Count; i++)
                if (i != codeCol && i != nameCol && CellText(row.Cell(i + 1)) is { Length: > 0 } v) more[headers[i]] = v;
            if (more.Count > 0) extra[code] = more;
        }
        if (codes.Count == 0) return null;
        var extraCols = headers.Where((h, i) => i != codeCol && i != nameCol).ToList();
        return new CodeTable(t.Name, Slug(t.Name), title.Trim(), $"{ws.Name}!{t.RangeAddress}", codes, extraCols.Count > 0 ? extraCols : null) { Extra = extra };
    }

    private static IEnumerable<CodeTable> CodeTablesFromNames(XLWorkbook wb, IXLWorksheet ws, HashSet<(int, int)> inTable)
    {
        foreach (var dn in wb.DefinedNames)
        {
            IXLRange? range;
            try { range = dn.Ranges.Count == 1 ? dn.Ranges.First() : null; }
            catch (Exception) { continue; }
            if (range is null || range.Worksheet.Name != ws.Name || range.ColumnCount() != 2 || range.RowCount() < 3) continue;
            var first = range.FirstCell();
            if (inTable.Contains((first.Address.RowNumber, first.Address.ColumnNumber))) continue;
            var codes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in range.Rows())
            {
                var name = CellText(row.Cell(1));
                var code = CellText(row.Cell(2));
                if (code.Length is > 0 and <= 12) codes.TryAdd(code, name);
                inTable.Add((row.RowNumber(), row.Cell(1).Address.ColumnNumber));
                inTable.Add((row.RowNumber(), row.Cell(2).Address.ColumnNumber));
            }
            if (codes.Count < 3) continue;
            yield return new CodeTable(dn.Name, Slug(dn.Name), dn.Name, $"{ws.Name}!{range.RangeAddress}", codes);
        }
    }

    private static IEnumerable<CodeTable> CodeTablesFromRanges(IXLWorksheet ws, IXLRange used, HashSet<(int, int)> inTable)
    {
        int lastRow = used.LastRow().RowNumber(), lastCol = used.LastColumn().ColumnNumber();
        for (int r = used.FirstRow().RowNumber(); r <= lastRow; r++)
            for (int c = used.FirstColumn().ColumnNumber(); c < lastCol; c++)
            {
                if (inTable.Contains((r, c)) || inTable.Contains((r + 1, c))) continue;
                var h1 = CellText(ws.Cell(r, c));
                var h2 = CellText(ws.Cell(r, c + 1));
                int codeC, nameC;
                if (CodeHeader.IsMatch(h1) && NameHeader.IsMatch(h2) && !CodeHeader.IsMatch(h2)) (codeC, nameC) = (c, c + 1);
                else if (CodeHeader.IsMatch(h2) && NameHeader.IsMatch(h1) && !CodeHeader.IsMatch(h1)) (codeC, nameC) = (c + 1, c);
                else continue;

                var codes = new Dictionary<string, string>(StringComparer.Ordinal);
                int rr = r + 1;
                for (; rr <= lastRow; rr++)
                {
                    var code = CellText(ws.Cell(rr, codeC));
                    if (code.Length == 0) break;
                    codes.TryAdd(code, CellText(ws.Cell(rr, nameC)));
                    inTable.Add((rr, codeC)); inTable.Add((rr, nameC));
                }
                if (codes.Count < 2) continue;
                inTable.Add((r, codeC)); inTable.Add((r, nameC));
                var title = Regex.Replace(h1.Length >= h2.Length ? (codeC == c ? h2 : h1) : (codeC == c ? h2 : h1), @"\s+(name|description)$", "", RegexOptions.IgnoreCase);
                // A bare column header ("Description", "Name") says nothing about the list: name it after the sheet.
                if (Regex.IsMatch(title.Trim(), @"^(description|name|title|value|meaning|definition|details?)$", RegexOptions.IgnoreCase)) title = ws.Name.Trim();
                var id = $"{ws.Name}!{ws.Cell(r, Math.Min(codeC, nameC)).Address}";
                yield return new CodeTable(id, Slug(title), title, $"{ws.Name}!{ws.Cell(r, Math.Min(codeC, nameC)).Address}:{ws.Cell(rr - 1, Math.Max(codeC, nameC)).Address}", codes);
            }
    }

    /// <summary>A Word table whose header has a Code/Abbreviation column becomes a code table.</summary>
    internal static CodeTable? CodeTableFromRows(List<List<string>> rows, string id, string caption, string location)
    {
        if (rows.Count < 3) return null;
        var header = rows[0];
        int codeCol = header.FindIndex(h => CodeHeader.IsMatch(h.Trim()));
        if (codeCol < 0) return null;
        int nameCol = header.FindIndex(h => h.Length > 0 && !CodeHeader.IsMatch(h.Trim()) && NameHeader.IsMatch(h));
        if (nameCol < 0) nameCol = codeCol == 0 ? 1 : 0;
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in rows.Skip(1))
            if (r.Count > Math.Max(codeCol, nameCol) && r[codeCol].Length is > 0 and <= 12)
                codes.TryAdd(r[codeCol], r[nameCol]);
        if (codes.Count < 2) return null;
        var title = Regex.Replace(caption, @"^Table\s+\d+\s*[–—-]\s*", "");
        return new CodeTable(id, Slug(title), title, location, codes);
    }

    // ---------------- helpers ----------------

    public static string CellText(IXLCell cell)
    {
        try
        {
            if (cell.HasFormula) return Clean(cell.CachedValue.ToString());
            return Clean(cell.GetFormattedString());
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string Clean(string? s) =>
        s is null ? "" : Regex.Replace(s.Replace(' ', ' '), @"[ \t]*\r?\n[ \t]*", " / ").Replace("  ", " ").Trim();

    /// <summary>"Discipline Code" -> "disciplineCode", "CateARCT" -> "cateARCT".</summary>
    public static string Slug(string text)
    {
        var words = Regex.Split(text, "[^A-Za-z0-9]+").Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return "list";
        var first = words[0];
        var head = first.All(char.IsUpper) ? first.ToLowerInvariant() : char.ToLowerInvariant(first[0]) + first.Substring(1);
        return head + string.Concat(words.Skip(1).Select(w => char.ToUpperInvariant(w[0]) + (w.All(char.IsUpper) && w.Length > 3 ? w.Substring(1).ToLowerInvariant() : w.Substring(1))));
    }

    /// <summary>The document as text for an AI prompt, with each chunk tagged by location. Code tables are summarised by id.</summary>
    public string ToPromptText(int maxChars = 400_000)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Document: {Name}{(Number is null ? "" : $" ({Number})")}{(Revision is null ? "" : $" rev {Revision}")}{(Title is null ? "" : $" - {Title}")}");
        if (CodeTables.Count > 0)
        {
            sb.AppendLine("\n<code_tables> (full lists are kept by the tool; refer to them by id)");
            foreach (var t in CodeTables)
            {
                var sample = string.Join(", ", t.Codes.Take(8).Select(kv => $"{kv.Key}={kv.Value}"));
                var extra = t.ExtraColumns is { Count: > 0 } ? $"; other columns: {string.Join(", ", t.ExtraColumns)}" : "";
                var extraSample = t.Extra.Count > 0 ? "; e.g. " + string.Join("; ", t.Extra.Take(3).Select(e => $"{e.Key}: " + string.Join(", ", e.Value.Select(v => $"{v.Key}={v.Value}")))) : "";
                sb.AppendLine($"[{t.Id}] \"{t.Title}\" at {t.Location}: {t.Codes.Count} codes, e.g. {sample}{extra}{extraSample}");
            }
            sb.AppendLine("</code_tables>");
        }
        sb.AppendLine("\n<text>");
        foreach (var c in Chunks)
        {
            var block = $"\n@ {c.Location}\n{c.Text}\n";
            if (sb.Length + block.Length > maxChars) { sb.AppendLine("\n[... document truncated ...]"); break; }
            sb.Append(block);
        }
        sb.AppendLine("</text>");
        return sb.ToString();
    }
}
