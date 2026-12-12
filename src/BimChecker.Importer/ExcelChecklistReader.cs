using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace BimChecker.Importer;

/// <summary>
/// Reads checklist items from any Excel layout without a per-client template:
/// finds the header row by its words, works out which column is which, carries merged
/// category cells down, and treats bold rows with nothing else in them as section headings.
/// </summary>
public static partial class ExcelChecklistReader
{
    private enum Role { Ref, Title, Description, Category, Importance }

    private static readonly (Role Role, Regex Pattern)[] HeaderPatterns =
    [
        (Role.Ref, new Regex(@"^(no\.?|ref\.?|#|item\s*no\.?|s\.?\s*no\.?|id)$", RegexOptions.IgnoreCase)),
        (Role.Title, new Regex(@"^(check\s*point|checkpoint|check|item|requirement|criteria|criterion|check\s*item)s?$", RegexOptions.IgnoreCase)),
        (Role.Description, new Regex(@"^(description|details?|requirement\s*description|notes?\s*/\s*description)$", RegexOptions.IgnoreCase)),
        (Role.Category, new Regex(@"^(category|section|group|area|topic)$", RegexOptions.IgnoreCase)),
        (Role.Importance, new Regex(@"^(importance|priority|severity|criticality)$", RegexOptions.IgnoreCase)),
    ];

    /// <summary>Words that show a row is a checklist header even when no "Checkpoint" column exists.</summary>
    private static readonly Regex TrackingHeader =
        new(@"^(assignee|status|pass\s*/\s*fail|start\s*date|end\s*date|comments?|remarks?|notes?|weight)$", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> Placeholders =
        new(StringComparer.OrdinalIgnoreCase) { "<please select>", "please select", "-", "n/a", "tbc" };

    public static List<ChecklistItem> Read(string path, string? checklistName = null)
    {
        using var wb = new XLWorkbook(path);
        var name = checklistName ?? Path.GetFileNameWithoutExtension(path);
        var items = new List<ChecklistItem>();
        foreach (var ws in wb.Worksheets.Where(w => w.Visibility == XLWorksheetVisibility.Visible))
            items.AddRange(ReadSheet(ws, name));
        return items;
    }

    private static List<ChecklistItem> ReadSheet(IXLWorksheet ws, string checklist)
    {
        var used = ws.RangeUsed();
        if (used is null) return [];
        int lastRow = used.LastRow().RowNumber(), lastCol = used.LastColumn().ColumnNumber();

        // 1. Header row: the first row in the top 40 with at least 2 header-like cells (title blocks can be tall).
        int headerRow = 0;
        var roles = new Dictionary<Role, int>();
        int trackingCols = 0;
        for (int r = 1; r <= Math.Min(40, lastRow) && headerRow == 0; r++)
        {
            var found = new Dictionary<Role, int>();
            int tracking = 0;
            for (int c = 1; c <= lastCol; c++)
            {
                var text = Clean(ws.Cell(r, c).GetString());
                if (text is null) continue;
                foreach (var (role, pattern) in HeaderPatterns)
                    if (!found.ContainsKey(role) && pattern.IsMatch(text)) { found[role] = c; break; }
                if (TrackingHeader.IsMatch(text)) tracking++;
            }
            if (found.Count + tracking >= 2) { headerRow = r; roles = found; trackingCols = tracking; }
        }
        if (headerRow == 0) return []; // cover pages, revision tables, dropdown lists...

        // A header with tracking columns but no Title column (e.g. a template checklist with the item text in column A).
        int titleCol = roles.GetValueOrDefault(Role.Title, roles.GetValueOrDefault(Role.Description, 1));
        string? sheetContext = null;
        if (!roles.ContainsKey(Role.Title) && !roles.ContainsKey(Role.Description))
        {
            sheetContext = Clean(ws.Cell(headerRow, titleCol).GetString());
            if (trackingCols == 0) return [];
        }

        // Skip a second header line (e.g. "Pass/Fail | Comment" under merged headers) and merged header blocks.
        int firstData = headerRow + 1;
        var headerMerge = ws.Cell(headerRow, titleCol).MergedRange();
        if (headerMerge is not null) firstData = headerMerge.LastRow().RowNumber() + 1;

        var items = new List<ChecklistItem>();
        string? category = null;
        for (int r = firstData; r <= lastRow; r++)
        {
            string? Get(Role role) => roles.TryGetValue(role, out var c) ? CellText(ws, r, c) : null;

            var title = CellText(ws, r, titleCol);
            var categoryCell = Get(Role.Category);
            if (categoryCell is not null) category = StripNumbering(categoryCell);
            // Section heading written in the No./Ref column, e.g. "1.2-Splash Screen" with the requirement cell empty.
            if (title is null && Get(Role.Ref) is { } refText && refText.Any(char.IsLetter) && refText.Length > 4 && !roles.ContainsKey(Role.Category))
            {
                category = StripNumbering(refText);
                continue;
            }
            if (title is null) continue;
            if (TrackingHeader.IsMatch(title)) continue;

            // Section heading: bold, nothing else on the row.
            bool othersEmpty = Enumerable.Range(1, lastCol).Where(c => c != titleCol).All(c => Clean(ws.Cell(r, c).GetString()) is null);
            if (!roles.ContainsKey(Role.Category) && othersEmpty && ws.Cell(r, titleCol).Style.Font.Bold)
            {
                category = title;
                continue;
            }

            var description = roles.ContainsKey(Role.Title) ? Get(Role.Description) : null;
            items.Add(new ChecklistItem
            {
                Checklist = checklist,
                Sheet = ws.Name,
                Row = r,
                Ref = Get(Role.Ref),
                Category = category,
                Title = title,
                Description = description,
                Importance = Get(Role.Importance),
                SheetContext = sheetContext,
            });
        }
        return items;
    }

    /// <summary>Cell text, reading the top-left cell when the cell is part of a merged block.</summary>
    private static string? CellText(IXLWorksheet ws, int row, int col)
    {
        var cell = ws.Cell(row, col);
        var merged = cell.MergedRange();
        // Only the first row of a vertical merge counts for item text; categories are carried forward separately.
        if (merged is not null && merged.FirstRow().RowNumber() != row) return null;
        var text = Clean(cell.GetFormattedString());
        return text is null || Placeholders.Contains(text) ? null : text;
    }

    private static string? Clean(string? s)
    {
        if (s is null) return null;
        s = WhitespaceRegex().Replace(s, " ").Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>"1. Project Setup" and "1.Project Setup" become "Project Setup".</summary>
    private static string StripNumbering(string s) => NumberingRegex().Replace(s, "").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^\d+(\.\d+)*\.?\s*[-–:]?\s*")]
    private static partial Regex NumberingRegex();
}
