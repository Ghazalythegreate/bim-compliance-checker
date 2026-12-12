using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Importer.Standards;

/// <summary>Gap report as Excel: per rule, whether the project values it needs are supplied, missing or in conflict.</summary>
public static class CoverageWorkbook
{
    public static void Write(RuleSet ruleSet, ProjectProfile profile, string path)
    {
        var rows = RuleCoverage.For(ruleSet, profile);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Rules");
        string[] h = ["Rule ID", "Title", "Automation", "Values status", "Supplied values", "Source", "Missing values", "Conflicting values", "Client requirement"];
        for (int c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        int r = 2;
        foreach (var row in rows)
        {
            ws.Cell(r, 1).Value = row.Rule.Id;
            ws.Cell(r, 2).Value = row.Rule.Title;
            ws.Cell(r, 3).Value = row.Rule.Automation.ToString();
            ws.Cell(r, 4).Value = Label(row.Status);
            ws.Cell(r, 5).Value = string.Join("\n", row.Supplied);
            ws.Cell(r, 6).Value = string.Join("\n", row.Sources);
            ws.Cell(r, 7).Value = string.Join("\n", row.Missing);
            ws.Cell(r, 8).Value = string.Join("\n", row.Conflicts);
            ws.Cell(r, 9).Value = row.Rule.Source.Text;
            ws.Cell(r, 4).Style.Fill.BackgroundColor = row.Status switch
            {
                CoverageStatus.Supplied => XLColor.FromHtml("#E2F0D9"),
                CoverageStatus.NoValuesNeeded => XLColor.FromHtml("#EDEDED"),
                CoverageStatus.Partial => XLColor.FromHtml("#FFF2CC"),
                CoverageStatus.NotApplicable => XLColor.FromHtml("#D9D9D9"),
                _ => XLColor.FromHtml("#FCE4D6"),
            };
            r++;
        }
        ws.Range(1, 1, Math.Max(r - 1, 2), h.Length).CreateTable("Coverage").Theme = XLTableTheme.TableStyleLight9;
        foreach (var (c, w) in new[] { (1, 20.0), (2, 36.0), (3, 11.0), (4, 18.0), (5, 32.0), (6, 46.0), (7, 32.0), (8, 26.0), (9, 60.0) }) ws.Column(c).Width = w;
        foreach (var c in new[] { 2, 5, 6, 7, 8, 9 }) ws.Column(c).Style.Alignment.WrapText = true;
        ws.Rows().Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);

        var keys = wb.AddWorksheet("Values");
        string[] kh = ["Profile key", "Status", "Needed by rules", "Source"];
        for (int c = 0; c < kh.Length; c++) keys.Cell(1, c + 1).Value = kh[c];
        int k = 2;
        foreach (var (key, ids, supplied, conflict, inScope) in RuleCoverage.Keys(ruleSet, profile))
        {
            keys.Cell(k, 1).Value = key;
            keys.Cell(k, 2).Value = conflict ? "Conflict" : supplied ? "Supplied" : inScope ? "Missing" : "Not needed (rules out of scope)";
            keys.Cell(k, 3).Value = string.Join(", ", ids);
            keys.Cell(k, 4).Value = RuleCoverage.SourceOf(profile, key) ?? "";
            keys.Cell(k, 2).Style.Fill.BackgroundColor = supplied ? XLColor.FromHtml("#E2F0D9") : inScope ? XLColor.FromHtml("#FCE4D6") : XLColor.FromHtml("#D9D9D9");
            k++;
        }
        keys.Range(1, 1, Math.Max(k - 1, 2), kh.Length).CreateTable("Keys").Theme = XLTableTheme.TableStyleLight9;
        foreach (var (c, w) in new[] { (1, 32.0), (2, 12.0), (3, 50.0), (4, 70.0) }) keys.Column(c).Width = w;
        keys.Column(3).Style.Alignment.WrapText = true; keys.Column(4).Style.Alignment.WrapText = true;
        keys.SheetView.FreezeRows(1);
        wb.SaveAs(path);
    }

    public static string Label(CoverageStatus s) => s switch
    {
        CoverageStatus.NoValuesNeeded => "No values needed",
        CoverageStatus.Supplied => "Supplied",
        CoverageStatus.Partial => "Partly supplied",
        CoverageStatus.Missing => "Missing",
        CoverageStatus.Conflict => "Conflict",
        CoverageStatus.NotApplicable => "Not applicable",
        _ => s.ToString(),
    };
}
