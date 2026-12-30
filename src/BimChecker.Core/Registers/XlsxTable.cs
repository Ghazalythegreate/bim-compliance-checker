using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BimChecker.Core.Registers;

/// <summary>
/// A minimal .xlsx reader: one worksheet as rows of cell text. No Excel and no extra library, so it also runs
/// inside Revit and Civil 3D. Reads shared strings, inline strings, numbers and booleans; formulas give their cached value.
/// </summary>
public static class XlsxTable
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Sheet names in workbook order.</summary>
    public static List<string> SheetNames(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        return Sheets(zip).Select(s => s.Name).ToList();
    }

    /// <summary>
    /// Rows of the named sheet (or the first sheet), each as a list of cell texts with empty cells kept in place.
    /// Trailing empty rows are dropped.
    /// </summary>
    public static List<List<string>> Read(string path, string? sheet = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var sheets = Sheets(zip);
        if (sheets.Count == 0) throw new InvalidDataException("The workbook has no sheets.");
        var pick = sheet is null ? sheets[0]
            : sheets.FirstOrDefault(s => string.Equals(s.Name, sheet, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidDataException($"The workbook has no sheet named '{sheet}'. Sheets: {string.Join(", ", sheets.Select(s => s.Name))}.");

        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var sr = ss.Open();
            foreach (var si in XDocument.Load(sr).Root!.Elements(S + "si"))
                shared.Add(string.Concat(si.Descendants(S + "t").Select(t => t.Value)));
        }

        var entry = zip.GetEntry(pick.Part) ?? throw new InvalidDataException($"Sheet '{pick.Name}' is missing from the workbook.");
        using var ws = entry.Open();
        var rows = new List<List<string>>();
        foreach (var row in XDocument.Load(ws).Root!.Element(S + "sheetData")?.Elements(S + "row") ?? Enumerable.Empty<XElement>())
        {
            var index = int.TryParse((string?)row.Attribute("r"), out var r) ? r - 1 : rows.Count;
            while (rows.Count < index) rows.Add([]);
            var cells = new List<string>();
            foreach (var c in row.Elements(S + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r")) ?? cells.Count;
                while (cells.Count < col) cells.Add("");
                cells.Add(CellText(c, shared));
            }
            rows.Add(cells);
        }
        while (rows.Count > 0 && rows[rows.Count - 1].All(string.IsNullOrWhiteSpace)) rows.RemoveAt(rows.Count - 1);
        return rows;
    }

    private static string CellText(XElement c, List<string> shared)
    {
        var type = (string?)c.Attribute("t");
        if (type == "inlineStr") return string.Concat(c.Descendants(S + "t").Select(t => t.Value));
        var v = c.Element(S + "v")?.Value ?? "";
        switch (type)
        {
            case "s": return int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "";
            case "b": return v == "1" ? "TRUE" : "FALSE";
            case "str":
            case "e": return v;
        }
        // Numbers: whole numbers without ".0"; dates stay as Excel serial numbers (registers keep dates as text).
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15 ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture) : d.ToString(CultureInfo.InvariantCulture);
        return v;
    }

    private static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        var m = Regex.Match(cellRef, "^([A-Z]+)");
        if (!m.Success) return null;
        int n = 0;
        foreach (var ch in m.Groups[1].Value) n = n * 26 + (ch - 'A' + 1);
        return n - 1;
    }

    private sealed record SheetPart(string Name, string Part);

    private static List<SheetPart> Sheets(ZipArchive zip)
    {
        var wb = zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("Not an Excel workbook (.xlsx).");
        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (zip.GetEntry("xl/_rels/workbook.xml.rels") is { } re)
        {
            using var rs = re.Open();
            foreach (var r in XDocument.Load(rs).Root!.Elements(Pr + "Relationship"))
            {
                var target = ((string?)r.Attribute("Target") ?? "").Replace('\\', '/');
                target = target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
                rels[(string?)r.Attribute("Id") ?? ""] = target;
            }
        }
        using var s = wb.Open();
        var list = new List<SheetPart>();
        int n = 0;
        foreach (var sh in XDocument.Load(s).Root!.Element(S + "sheets")?.Elements(S + "sheet") ?? Enumerable.Empty<XElement>())
        {
            n++;
            var id = (string?)sh.Attribute(R + "id") ?? "";
            var part = rels.TryGetValue(id, out var p) ? p : $"xl/worksheets/sheet{n}.xml";
            list.Add(new SheetPart((string?)sh.Attribute("name") ?? $"Sheet{n}", part));
        }
        return list;
    }
}
