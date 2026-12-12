using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Importer;

/// <summary>
/// The human-in-the-loop step for rules: an Excel sheet where the BIM manager approves or rejects
/// each proposed rule, then <see cref="ApplyDecisions"/> writes the decisions back to the rule set.
/// </summary>
public static class ReviewWorkbook
{
    private static readonly string[] Headers =
    [
        "Decision", "Reviewer note", "Rule ID", "Checklist ref", "Client requirement", "Platform", "Automation",
        "Severity", "What the tool will check", "Suggested fix", "Why (AI rationale)", "Category", "Sheet", "BIM uses",
    ];

    public static void Write(RuleSet ruleSet, string path, IEnumerable<ProfileKey>? profileKeys = null)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Rules");
        for (int c = 0; c < Headers.Length; c++) ws.Cell(1, c + 1).Value = Headers[c];

        int r = 2;
        foreach (var rule in ruleSet.Rules)
        {
            ws.Cell(r, 1).Value = rule.Status switch { RuleStatus.Approved => "Approve", RuleStatus.Rejected => "Reject", _ => "" };
            ws.Cell(r, 2).Value = rule.ReviewerNote ?? "";
            ws.Cell(r, 3).Value = rule.Id;
            ws.Cell(r, 4).Value = rule.Source.Ref ?? "";
            ws.Cell(r, 5).Value = rule.Source.Text;
            ws.Cell(r, 6).Value = rule.Platform.ToString();
            ws.Cell(r, 7).Value = rule.Automation.ToString();
            ws.Cell(r, 8).Value = rule.Severity.ToString();
            ws.Cell(r, 9).Value = RuleDescriber.Describe(rule.Check);
            ws.Cell(r, 10).Value = RuleDescriber.Describe(rule.Fix);
            ws.Cell(r, 11).Value = rule.Rationale ?? "";
            ws.Cell(r, 12).Value = rule.Category ?? "";
            ws.Cell(r, 13).Value = rule.Source.Sheet ?? "";
            ws.Cell(r, 14).Value = rule.BimUses is { Count: > 0 } u ? string.Join(", ", u) : "all projects";
            var fill = rule.Automation switch
            {
                Automation.Automated => XLColor.FromHtml("#E2F0D9"),
                Automation.Assisted => XLColor.FromHtml("#FFF2CC"),
                _ => XLColor.FromHtml("#F2F2F2"),
            };
            ws.Cell(r, 7).Style.Fill.BackgroundColor = fill;
            r++;
        }

        var table = ws.Range(1, 1, Math.Max(r - 1, 2), Headers.Length).CreateTable("Rules");
        table.Theme = XLTableTheme.TableStyleLight9;
        ws.Range(2, 1, Math.Max(r - 1, 2), 1).CreateDataValidation().List("\"Approve,Reject\"");
        ws.Column(1).Width = 11; ws.Column(2).Width = 30; ws.Column(3).Width = 22; ws.Column(4).Width = 10;
        ws.Column(5).Width = 55; ws.Column(9).Width = 55; ws.Column(10).Width = 45; ws.Column(11).Width = 55;
        foreach (var col in new[] { 5, 9, 10, 11 }) ws.Column(col).Style.Alignment.WrapText = true;
        ws.Rows().Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);
        ws.SheetView.FreezeColumns(3);

        var keys = profileKeys?.ToList();
        if (keys is { Count: > 0 })
        {
            var ps = wb.Worksheets.Add("Profile values needed");
            ps.Cell(1, 1).Value = "Profile key"; ps.Cell(1, 2).Value = "What it is"; ps.Cell(1, 3).Value = "Example";
            for (int i = 0; i < keys.Count; i++)
            {
                ps.Cell(i + 2, 1).Value = keys[i].Key;
                ps.Cell(i + 2, 2).Value = keys[i].Description;
                ps.Cell(i + 2, 3).Value = keys[i].Example;
            }
            ps.Range(1, 1, keys.Count + 1, 3).CreateTable("ProfileKeys");
            ps.Columns().AdjustToContents(1, 60);
        }

        var help = wb.Worksheets.Add("How to review");
        help.Cell(1, 1).Value = "How to review";
        help.Cell(2, 1).Value = "1. For each row on the Rules sheet, set Decision to Approve or Reject. Leave blank to decide later.";
        help.Cell(3, 1).Value = "2. Use Reviewer note to say what to change; rejected rules with a note can be re-proposed.";
        help.Cell(4, 1).Value = "3. Green = the tool decides pass/fail. Yellow = the tool gathers evidence, you decide. Grey = manual tick box in the report.";
        help.Cell(5, 1).Value = "4. Save, then run: bimcheck review-apply <rules.json> <this file>. Only approved rules are ever run.";
        if (ruleSet.Purpose == RuleSetPurpose.TemplateSpec)
            help.Cell(7, 1).Value = "This is a TEMPLATE SPEC: each row says what the new template (DWT/RTE) must contain. " +
                                    "It is used to build the template and to verify the finished template file. It is never run on design models.";
        help.Cell(1, 1).Style.Font.Bold = true;
        help.Column(1).Width = 120;

        wb.SaveAs(path);
    }

    /// <summary>Reads Approve / Reject decisions and notes back into the rule set. Returns the updated set and a summary.</summary>
    public static (RuleSet RuleSet, int Approved, int Rejected, int Pending) ApplyDecisions(RuleSet ruleSet, string reviewPath)
    {
        using var wb = new XLWorkbook(reviewPath);
        var ws = wb.Worksheet("Rules");
        var decisions = new Dictionary<string, (string Decision, string Note)>();
        foreach (var row in ws.RowsUsed().Skip(1))
        {
            var id = row.Cell(3).GetString().Trim();
            if (id.Length > 0) decisions[id] = (row.Cell(1).GetString().Trim(), row.Cell(2).GetString().Trim());
        }

        int approved = 0, rejected = 0, pending = 0;
        var rules = ruleSet.Rules.Select(rule =>
        {
            if (!decisions.TryGetValue(rule.Id, out var d)) { pending++; return rule; }
            var status = d.Decision.ToLowerInvariant() switch
            {
                "approve" or "approved" or "yes" or "y" => RuleStatus.Approved,
                "reject" or "rejected" or "no" or "n" => RuleStatus.Rejected,
                _ => RuleStatus.Proposed,
            };
            if (status == RuleStatus.Approved) approved++;
            else if (status == RuleStatus.Rejected) rejected++;
            else pending++;
            return rule with { Status = status, ReviewerNote = d.Note.Length > 0 ? d.Note : rule.ReviewerNote };
        }).ToList();

        return (ruleSet with { Rules = rules }, approved, rejected, pending);
    }
}
