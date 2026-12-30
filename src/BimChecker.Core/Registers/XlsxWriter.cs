using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace BimChecker.Core.Registers;

/// <summary>One worksheet to write: a title and notes on top, then a table with a dark header row, a filter and a frozen header.</summary>
public sealed class XlsxSheet
{
    public required string Name { get; init; }
    public string Title { get; init; } = "";
    public List<string> Notes { get; } = [];
    /// <summary>Column headers with their width in characters.</summary>
    public required IReadOnlyList<(string Text, double Width)> Columns { get; init; }
    public List<XlsxRow> Rows { get; } = [];
    /// <summary>Not shown in Excel (data for a tool).</summary>
    public bool Hidden { get; init; }
    /// <summary>Columns the reader of the sheet writes in: tinted, and kept as text by Excel.</summary>
    public HashSet<int> Editable { get; init; } = [];
    /// <summary>The column with a Yes / No list.</summary>
    public int? YesNo { get; init; }
    public void Add(params object?[] cells) => Rows.Add(new XlsxRow { Cells = cells });
    /// <summary>Marks one cell of the last row in yellow (the team has to look at it).</summary>
    public void Mark(int column) => Rows[Rows.Count - 1].Marked.Add(column);
}

public sealed class XlsxRow
{
    public object?[] Cells { get; init; } = [];
    public HashSet<int> Marked { get; } = [];
}

/// <summary>
/// A minimal .xlsx writer (no Excel and no extra library, so it also runs inside Civil 3D and Revit).
/// Text is always written as text: a name that starts with "=" stays a name.
/// </summary>
public static class XlsxWriter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

    public static void Write(string path, IReadOnlyList<XlsxSheet> sheets)
    {
        // Built in memory first: a failure never leaves half a workbook, or destroys the one that was there.
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(Head + xml);
            }
            var names = Names(sheets);
            Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
                + string.Concat(sheets.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) + "</Types>");
            Part("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{Rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            var defined = string.Concat(sheets.Select((s, i) => $"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{i}\" hidden=\"1\">{X(Range(s, names[i]))}</definedName><definedName name=\"_xlnm.Print_Titles\" localSheetId=\"{i}\">{X($"{Quoted(names[i])}!${HeaderRow(s)}:${HeaderRow(s)}")}</definedName>"));
            Part("xl/workbook.xml", $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets>"
                + string.Concat(names.Select((n, i) => $"<sheet name=\"{X(n)}\" sheetId=\"{i + 1}\"{(sheets[i].Hidden ? " state=\"hidden\"" : "")} r:id=\"rId{i + 1}\"/>")) + $"</sheets><definedNames>{defined}</definedNames></workbook>");
            Part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + string.Concat(sheets.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>"))
                + $"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/></Relationships>");
            Part("xl/styles.xml", Styles);
            for (int i = 0; i < sheets.Count; i++) Part($"xl/worksheets/sheet{i + 1}.xml", Sheet(sheets[i]));
        }
        if (SafeFile.TryWrite(path, memory.ToArray(), 2) is { } problem)
        {
            try { File.Delete(path + ".tmp"); } catch (Exception) { }
            throw problem;
        }
    }

    // Cell styles: 0 normal, 1 title, 2 note, 3 header, 4 cell, 5 marked cell, 6 cell to write in (text), 7 the same, marked.
    private const string Styles = "<styleSheet xmlns=\"" + Main + "\"><fonts count=\"4\"><font><sz val=\"10\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"14\"/><color rgb=\"FF1F3A4D\"/><name val=\"Calibri\"/></font><font><i/><sz val=\"10\"/><color rgb=\"FF52606D\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font></fonts>"
        + "<fills count=\"5\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F3A4D\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFF4CC\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEAF4FB\"/></patternFill></fill></fills>"
        + "<borders count=\"2\"><border/><border><left/><right/><top/><bottom style=\"thin\"><color rgb=\"FFD9E2EC\"/></bottom></border></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs>"
        + "<cellXfs count=\"8\"><xf xfId=\"0\"/><xf fontId=\"1\" applyFont=\"1\"/><xf fontId=\"2\" applyFont=\"1\"/>"
        + "<xf fontId=\"3\" fillId=\"2\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" wrapText=\"1\"/></xf>"
        + "<xf fontId=\"0\" applyFont=\"1\" borderId=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"top\" wrapText=\"1\"/></xf>"
        + "<xf fontId=\"0\" applyFont=\"1\" fillId=\"3\" borderId=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"top\" wrapText=\"1\"/></xf>"
        + "<xf numFmtId=\"49\" fontId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" fillId=\"4\" borderId=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"top\" wrapText=\"1\"/></xf>"
        + "<xf numFmtId=\"49\" fontId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" fillId=\"3\" borderId=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"top\" wrapText=\"1\"/></xf></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";

    private static int HeaderRow(XlsxSheet s) => 1 + s.Notes.Count + 2;
    private static string Quoted(string n) => "'" + n.Replace("'", "''") + "'";
    private static string Range(XlsxSheet s, string name) => $"{Quoted(name)}!$A${HeaderRow(s)}:${Column(s.Columns.Count - 1)}${HeaderRow(s) + s.Rows.Count}";

    private static List<string> Names(IReadOnlyList<XlsxSheet> sheets)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return sheets.Select(s =>
        {
            var clean = new string(s.Name.Select(c => "[]:*?/\\".IndexOf(c) >= 0 ? ' ' : c).ToArray());
            var name = clean.Length > 31 ? clean.Substring(0, 31) : clean;
            for (int i = 2; !used.Add(name); i++) name = (clean.Length > 27 ? clean.Substring(0, 27) : clean) + " " + i;
            return name;
        }).ToList();
    }

    private static string Sheet(XlsxSheet s)
    {
        var sb = new StringBuilder();
        int head = HeaderRow(s);
        sb.Append($"<worksheet xmlns=\"{Main}\"><sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr><sheetViews><sheetView showGridLines=\"0\" workbookViewId=\"0\"><pane ySplit=\"{head}\" topLeftCell=\"A{head + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
        for (int c = 0; c < s.Columns.Count; c++) sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{s.Columns[c].Width.ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
        sb.Append("</cols><sheetData>");
        void Row(int r, IEnumerable<(object? Value, int Style)> cells, double height = 0)
        {
            sb.Append($"<row r=\"{r}\"{(height > 0 ? $" ht=\"{height.ToString(CultureInfo.InvariantCulture)}\" customHeight=\"1\"" : "")}>");
            int c = 0;
            foreach (var (v, style) in cells)
            {
                var at = Column(c++) + r;
                if (v is int or long or double) sb.Append($"<c r=\"{at}\" s=\"{style}\"><v>{Convert.ToString(v, CultureInfo.InvariantCulture)}</v></c>");
                else if (v?.ToString() is { Length: > 0 } t) sb.Append($"<c r=\"{at}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{X(t.Length > 32000 ? t.Substring(0, 32000) : t)}</t></is></c>");
                else sb.Append($"<c r=\"{at}\" s=\"{style}\"/>");
            }
            sb.Append("</row>");
        }
        Row(1, [(s.Title, 1)], 21);
        for (int i = 0; i < s.Notes.Count; i++) Row(2 + i, [(s.Notes[i], 2)]);
        Row(head, s.Columns.Select(c => ((object?)c.Text, 3)), 20);
        for (int i = 0; i < s.Rows.Count; i++)
        {
            var row = s.Rows[i];
            // Row height for wrapped text: Excel does not work it out for a file it did not write.
            int lines = 1;
            for (int c = 0; c < s.Columns.Count && c < row.Cells.Length; c++)
                lines = Math.Max(lines, (row.Cells[c]?.ToString() ?? "").Split('\n').Sum(l => 1 + (int)(l.Length / (s.Columns[c].Width * 1.05))));
            Row(head + 1 + i, Enumerable.Range(0, s.Columns.Count).Select(c => (c < row.Cells.Length ? row.Cells[c] : null, (row.Marked.Contains(c) ? 5 : 4) + (s.Editable.Contains(c) ? 2 : 0))), 4 + 13.5 * Math.Min(lines, 25));
        }
        sb.Append($"</sheetData><autoFilter ref=\"A{head}:{Column(s.Columns.Count - 1)}{head + s.Rows.Count}\"/>{YesNoList(s, head)}<pageMargins left=\"0.4\" right=\"0.4\" top=\"0.5\" bottom=\"0.5\" header=\"0.3\" footer=\"0.3\"/><pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/></worksheet>");
        return sb.ToString();
    }

    private static string YesNoList(XlsxSheet s, int head) => s.YesNo is not { } c || s.Rows.Count == 0 ? ""
        : $"<dataValidations count=\"1\"><dataValidation type=\"list\" errorStyle=\"warning\" allowBlank=\"1\" showErrorMessage=\"1\" errorTitle=\"Apply?\" error=\"Choose Yes or No.\" sqref=\"{Column(c)}{head + 1}:{Column(c)}{head + s.Rows.Count}\"><formula1>\"Yes,No\"</formula1></dataValidation></dataValidations>";

    private static string Column(int index)
    {
        var s = "";
        for (index++; index > 0; index = (index - 1) / 26) s = (char)('A' + (index - 1) % 26) + s;
        return s;
    }

    /// <summary>XML text; characters XML does not allow (they do occur in drawing names) are left out.</summary>
    private static string X(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(ch).Append(s[++i]); continue; }
            if (char.IsSurrogate(ch) || ch is '\uFFFE' or '\uFFFF' || ch < ' ' && ch is not '\n' and not '\t') continue;
            sb.Append(ch switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", _ => ch.ToString() });
        }
        return sb.ToString();
    }
}
