using System.Text;

namespace BimChecker.Core.Registers;

/// <summary>
/// A project's deliverables register (MIDP / TIDP export, document register): one row per model or drawing,
/// matched to the open model by its document number. Rules compare what the model shows (splash screen,
/// title block, file name) with the register's values.
/// </summary>
public sealed class DocumentRegister
{
    /// <summary>Column names tried, in order, when no key column is given.</summary>
    public static readonly string[] DefaultKeyColumns = ["Number", "Document Number", "Document No", "Document No.", "Doc Number", "Doc No"];

    public string SourcePath { get; }
    public string? SheetName { get; }
    public string KeyColumn { get; }
    public List<string> Columns { get; }
    public List<Dictionary<string, string>> Rows { get; }

    private DocumentRegister(string path, string? sheet, string keyColumn, List<string> columns, List<Dictionary<string, string>> rows)
    {
        SourcePath = path; SheetName = sheet; KeyColumn = keyColumn; Columns = columns; Rows = rows;
    }

    /// <summary>
    /// Reads an .xlsx or .csv export. The header row is the first row (of the first 15) that holds the key column.
    /// With no sheet given, the first sheet that has the key column is used.
    /// </summary>
    public static DocumentRegister Load(string path, string? sheet = null, string? keyColumn = null)
    {
        var keys = keyColumn is { Length: > 0 } ? [keyColumn] : DefaultKeyColumns;
        if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            return FromRows(path, null, ReadCsv(File.ReadAllText(path)), keys) ?? throw NoKey(path, keys);

        var names = sheet is { Length: > 0 } ? [sheet] : XlsxTable.SheetNames(path);
        foreach (var name in names)
        {
            var reg = FromRows(path, name, XlsxTable.Read(path, name), keys);
            if (reg is not null) return reg;
        }
        throw NoKey(path, keys);
    }

    /// <summary>A register from CSV text (as saved in a BIM Agent package).</summary>
    public static DocumentRegister FromCsv(string csv, string sourceName, string? keyColumn = null)
    {
        var keys = keyColumn is { Length: > 0 } ? [keyColumn] : DefaultKeyColumns;
        return FromRows(sourceName, null, ReadCsv(csv), keys) ?? throw NoKey(sourceName, keys);
    }

    /// <summary>The register as CSV text: header row, then one line per row.</summary>
    public string ToCsv()
    {
        static string Q(string v) => v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        var sb = new StringBuilder();
        sb.Append(string.Join(",", Columns.Select(Q))).Append('\n');
        foreach (var row in Rows)
            sb.Append(string.Join(",", Columns.Select(c => Q(row.TryGetValue(c, out var v) ? v : "")))).Append('\n');
        return sb.ToString();
    }

    private static InvalidDataException NoKey(string path, IEnumerable<string> keys) =>
        new($"No sheet in {Path.GetFileName(path)} has a '{string.Join("' or '", keys)}' column.");

    private static DocumentRegister? FromRows(string path, string? sheet, List<List<string>> rows, IEnumerable<string> keys)
    {
        for (int h = 0; h < Math.Min(15, rows.Count); h++)
        {
            var header = rows[h].Select(c => c.Trim()).ToList();
            var key = keys.Select(k => header.FirstOrDefault(c => string.Equals(c, k, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(c => c is not null);
            if (key is null) continue;
            var list = new List<Dictionary<string, string>>();
            foreach (var row in rows.Skip(h + 1))
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < header.Count; i++)
                    if (header[i].Length > 0 && !d.ContainsKey(header[i])) d[header[i]] = i < row.Count ? row[i].Trim() : "";
                if (d.TryGetValue(key, out var k) && k.Length > 0) list.Add(d);
            }
            return new DocumentRegister(path, sheet, key, header.Where(c => c.Length > 0).ToList(), list);
        }
        return null;
    }

    /// <summary>
    /// When the register lists the same number more than once (for example one row per design stage), the row with the
    /// highest rank is the one used. Set by the checks from the project's stage column; null: the first row is used.
    /// </summary>
    public Func<Dictionary<string, string>, int>? Rank { get; set; }

    /// <summary>
    /// The row for a model file: the row whose number equals the file name, or else the longest number the file name
    /// starts with (local copies and suffixes such as "_user" or "-2" still match). Case and spaces are ignored.
    /// Of several rows with the same number, the one with the highest <see cref="Rank"/>.
    /// </summary>
    public Dictionary<string, string>? Find(string? fileName)
    {
        var rows = FindAll(fileName);
        if (rows.Count <= 1 || Rank is null) return rows.FirstOrDefault();
        return rows.Select((row, i) => (row, i)).OrderByDescending(x => Rank(x.row)).ThenBy(x => x.i).First().row;
    }

    /// <summary>Every row for a model file: all rows with exactly its number, or else all rows with the longest number it starts with.</summary>
    public List<Dictionary<string, string>> FindAll(string? fileName)
    {
        var exact = new List<Dictionary<string, string>>();
        var best = new List<Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(fileName)) return exact;
        var name = Normal(Path.GetFileNameWithoutExtension(fileName!.Trim()));
        int bestLength = 0;
        foreach (var row in Rows)
        {
            var key = Normal(row[KeyColumn]);
            if (key.Length == 0) continue;
            if (key == name) { exact.Add(row); continue; }
            if (!name.StartsWith(key, StringComparison.Ordinal) || char.IsLetterOrDigit(name[key.Length])) continue;
            if (key.Length > bestLength) { best.Clear(); bestLength = key.Length; }
            if (key.Length == bestLength) best.Add(row);
        }
        return exact.Count > 0 ? exact : best;
    }

    /// <summary>Upper case with every space removed: how register and model text are compared.</summary>
    public static string Normal(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s!.Length);
        foreach (var ch in s) if (!char.IsWhiteSpace(ch)) sb.Append(char.ToUpperInvariant(ch));
        return sb.ToString();
    }

    private static List<List<string>> ReadCsv(string text)
    {
        var sep = text.Split('\n').FirstOrDefault() is { } first && first.Count(c => c == ';') > first.Count(c => c == ',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cell.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\n') { row.Add(cell.ToString().TrimEnd('\r')); cell.Clear(); rows.Add(row); row = []; }
            else cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    public override string ToString() => $"{Path.GetFileName(SourcePath)}{(SheetName is null ? "" : $" [{SheetName}]")}: {Rows.Count} rows";
}
