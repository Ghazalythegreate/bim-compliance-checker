using System.Text.RegularExpressions;

namespace BimChecker.Core.Engine;

/// <summary>
/// Finds the revision table among a title block's fields and works out its latest row.
/// A revision table is a set of numbered fields, one number per row: REV1, DATE1, DESCRIPTION1, REV2, DATE2...
/// (Civil 3D attributes) or "Revision Table REV 1"... (written by the Revit add-in from the sheet's revisions).
/// The latest row is the one with the highest revision code (AA &lt; AB &lt; ... &lt; AZ &lt; BA, P01 &lt; P02).
/// </summary>
public static class RevisionTable
{
    public const string LatestRev = "RevisionTable.LatestRev";
    public const string LatestRowPrefix = "RevisionTable.LatestRow.";

    private static readonly Regex Numbered = new(@"^(?<col>.*?[A-Za-z].*?)[\s_.\-#]*(?<n>\d{1,2})$", RegexOptions.Compiled);
    private static readonly Regex RevColumn = new(@"(^|[^A-Z])(REV|REVISION|REVNO|REVISIONNO|REVCODE)$", RegexOptions.Compiled);

    public sealed class Row
    {
        public int Number { get; init; }
        public string Rev { get; init; } = "";
        /// <summary>The row's cells by column name (the revision cell included).</summary>
        public Dictionary<string, string> Cells { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>All rows of the table, or null when the fields hold no revision table.</summary>
    public static List<Row>? Rows(IReadOnlyDictionary<string, string?> fields)
    {
        var byColumn = new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in fields)
        {
            if (kv.Key.StartsWith("_", StringComparison.Ordinal)) continue;
            var m = Numbered.Match(kv.Key.Trim());
            if (!m.Success) continue;
            var col = m.Groups["col"].Value.Trim(' ', '_', '-', '.');
            var n = int.Parse(m.Groups["n"].Value);
            if (!byColumn.TryGetValue(col, out var cells)) byColumn[col] = cells = [];
            cells[n] = kv.Value?.Trim() ?? "";
        }
        var rev = byColumn.Keys
            .Where(c => RevColumn.IsMatch(Upper(c)))
            .OrderByDescending(c => byColumn[c].Count)
            .FirstOrDefault();
        if (rev is null) return null;
        var numbers = byColumn[rev].Keys.ToHashSet();
        // Table columns cover the same rows as the revision column; one-off numbered fields (WBS1...) are not part of it.
        var columns = byColumn.Where(kv => numbers.All(kv.Value.ContainsKey)).Select(kv => kv.Key).ToList();
        return numbers.OrderBy(n => n).Select(n =>
        {
            var row = new Row { Number = n, Rev = byColumn[rev][n] };
            foreach (var c in columns) row.Cells[c] = byColumn[c][n];
            return row;
        }).ToList();
    }

    /// <summary>A template's text for "to be filled in": XX, XXX, DD/MM/YYYY.</summary>
    public static bool IsPlaceholder(string? value) =>
        value is not null && Regex.IsMatch(value, @"^\s*(X{2,}|D{1,2}\s*[/.\-]\s*M{1,3}\s*[/.\-]\s*Y{2,4})\s*$", RegexOptions.IgnoreCase);

    /// <summary>The filled-in row with the highest revision code, or null when every row is empty.</summary>
    public static Row? Latest(List<Row> rows) =>
        rows.Where(r => r.Rev.Length > 0 && !IsPlaceholder(r.Rev)).OrderBy(r => r.Rev.Length).ThenBy(r => r.Rev.ToUpperInvariant(), StringComparer.Ordinal).ThenBy(r => r.Number).LastOrDefault();

    /// <summary>
    /// The fields plus the derived "RevisionTable.LatestRev" (empty when the table has no filled row) and
    /// "RevisionTable.LatestRow.&lt;column&gt;" for each column of that row. Unchanged when there is no table.
    /// </summary>
    public static Dictionary<string, string?> WithLatestRow(IReadOnlyDictionary<string, string?> fields) => WithLatestRow(fields, out _);

    /// <summary>As <see cref="WithLatestRow(IReadOnlyDictionary{string, string?})"/>; <paramref name="sources"/> maps each derived field to the real field it came from (REV3...).</summary>
    public static Dictionary<string, string?> WithLatestRow(IReadOnlyDictionary<string, string?> fields, out Dictionary<string, string> sources)
    {
        sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in fields) result[kv.Key] = kv.Value;
        var rows = Rows(fields);
        if (rows is null) return result;
        var latest = Latest(rows);
        result[LatestRev] = latest?.Rev ?? "";
        var columns = rows.FirstOrDefault()?.Cells.Keys ?? Enumerable.Empty<string>();
        // With no filled row, point at the first row: that is where the revision should be written.
        var at = latest ?? rows[0];
        foreach (var c in columns)
        {
            result[LatestRowPrefix + c] = latest is null ? "" : latest.Cells[c];
            var src = Source(fields, c, at.Number);
            if (src is not null) sources[LatestRowPrefix + c] = src;
        }
        var revCol = columns.FirstOrDefault(c => RevColumn.IsMatch(Upper(c)));
        if (revCol is not null && Source(fields, revCol, at.Number) is { } rs) sources[LatestRev] = rs;
        return result;
    }

    private static string? Source(IReadOnlyDictionary<string, string?> fields, string column, int number) =>
        fields.Keys.FirstOrDefault(k =>
        {
            var m = Numbered.Match(k.Trim());
            return m.Success && int.Parse(m.Groups["n"].Value) == number && string.Equals(m.Groups["col"].Value.Trim(' ', '_', '-', '.'), column, StringComparison.OrdinalIgnoreCase);
        });

    private static string Upper(string s) => new string(s.ToUpperInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == ' ').ToArray()).Replace(" ", "_");
}
