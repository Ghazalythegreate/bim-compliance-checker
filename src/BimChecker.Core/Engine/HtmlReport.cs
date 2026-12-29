using System.Net;
using System.Text;

namespace BimChecker.Core.Engine;

/// <summary>Single-file HTML report: summary, then every rule with its status, findings and suggested fixes.</summary>
public static class HtmlReport
{
    public static string Build(CheckReport report)
    {
        string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>BIM check - ").Append(H(report.Model.FileName)).Append("</title><style>")
          .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1f2933;max-width:1200px}h1{font-size:22px;margin:0 0 4px}")
          .Append(".meta{color:#52606d;font-size:13px;margin-bottom:16px}.tiles{display:flex;gap:10px;flex-wrap:wrap;margin:12px 0 20px}")
          .Append(".tile{border:1px solid #d9e2ec;border-radius:6px;padding:8px 14px;min-width:90px}.tile b{display:block;font-size:20px}")
          .Append("table{border-collapse:collapse;width:100%;font-size:13px;margin-bottom:6px}th,td{border-bottom:1px solid #e4e7eb;padding:5px 6px;text-align:left;vertical-align:top}")
          .Append("th{background:#f5f7fa}.s{font-weight:600;white-space:nowrap}.Pass{color:#1f7a3a}.Fail{color:#b42318}.Review{color:#b54708}.NotChecked{color:#52606d}.NotApplicable{color:#9aa5b1}.Manual{color:#3e4c59}")
          .Append("details{margin:0 0 8px 0}summary{cursor:pointer}.sug{color:#1f5fa8;font-family:Consolas,monospace}.src{color:#7b8794;font-size:12px}.snap{max-width:520px;border:1px solid #ccc;margin:4px 0}")
          .Append("</style></head><body>");
        sb.Append("<h1>BIM compliance check: ").Append(H(report.Model.FileName)).Append("</h1>");
        sb.Append("<div class=\"meta\">Rules: ").Append(H(report.RuleSetName));
        if (report.ProfileName is not null) sb.Append(" · Project profile: ").Append(H(report.ProfileName));
        sb.Append(" · Read by ").Append(H(report.Model.ReadBy)).Append(" · ").Append(report.RunAt.ToString("yyyy-MM-dd HH:mm")).Append(" · ").Append(H(ToolVersion.Name));
        if (report.IncludesProposedRules) sb.Append(" · Includes rules not yet approved in the review sheet");
        sb.Append("</div>");
        if (report.StageWarning is { } warn) sb.Append("<div class=\"meta\" style=\"background:#FEF3C7;border:1px solid #D97706;color:#7C2D12;padding:8px 10px;border-radius:4px;font-weight:600\">Design stage: ").Append(H(warn)).Append("</div>");
        else if (report.Stage is { } st) sb.Append("<div class=\"meta\">Design stage: ").Append(H(st)).Append("</div>");
        if (report.StageNote is { } rowsNote) sb.Append("<div class=\"meta\">").Append(H(rowsNote)).Append("</div>");
        sb.Append("<div class=\"tiles\">");
        void Tile(string label, string value, string cls = "") => sb.Append($"<div class=\"tile {cls}\"><b>{H(value)}</b>{H(label)}</div>");
        Tile("Score", report.Score is { } sc ? $"{sc}%" : "-");
        Tile("Pass", report.Count(ResultStatus.Pass).ToString(), "Pass");
        Tile("Fail", report.Count(ResultStatus.Fail).ToString(), "Fail");
        Tile("Review", report.Count(ResultStatus.Review).ToString(), "Review");
        Tile("Not checked", report.Count(ResultStatus.NotChecked).ToString(), "NotChecked");
        Tile("Manual", report.Count(ResultStatus.Manual).ToString(), "Manual");
        Tile("Not applicable", report.Count(ResultStatus.NotApplicable).ToString(), "NotApplicable");
        sb.Append("</div>");
        if (report.SkippedNote is { } skipped) sb.Append("<div class=\"meta\">").Append(H(skipped)).Append("</div>");

        sb.Append("<table><tr><th>Rule</th><th>Status</th><th>Check</th><th>Result</th></tr>");
        foreach (var r in Order(report.Results))
        {
            sb.Append("<tr><td>").Append(H(r.Rule.Source.Ref ?? r.Rule.Id)).Append("</td><td class=\"s ").Append(r.Status).Append("\">").Append(Label(r.Status)).Append("</td><td>")
              .Append(H(r.Rule.Title)).Append("<div class=\"src\">").Append(H(r.Rule.Source.Text)).Append("</div></td><td>").Append(H(r.Message));
            if (r.Findings.Count > 0)
            {
                bool levels = r.Findings.Any(f => f.Level is not null);
                bool confirm = r.Findings.Any(f => !string.IsNullOrEmpty(f.Confirm));
                sb.Append("<details><summary>").Append(r.Findings.Count).Append(r.FailCount > r.Findings.Count ? $" of {r.FailCount}" : "").Append(" item(s)");
                if (!string.IsNullOrEmpty(r.FixInstruction) && r.Findings.All(f => string.IsNullOrEmpty(f.Suggested))) sb.Append(" · Fix: ").Append(H(r.FixInstruction));
                sb.Append("</summary><table><tr><th>Element</th><th>Id</th><th>Problem</th><th>Suggested fix</th>").Append(confirm ? "<th>Team to confirm</th>" : "").Append(levels ? "<th>Level</th><th>Justification</th>" : "").Append("</tr>");
                foreach (var f in r.Findings)
                {
                    sb.Append("<tr><td>").Append(H(f.ElementName)).Append("</td><td>").Append(H(f.ElementId)).Append("</td><td>").Append(H(f.Problem))
                      .Append("</td><td class=\"sug\">").Append(H(f.SuggestedShown)).Append("</td>");
                    if (confirm) sb.Append("<td>").Append(H(f.Confirm)).Append("</td>");
                    if (levels) sb.Append("<td>").Append(H(Reference.FindingLevels.NameOf(f.Level))).Append("</td><td>").Append(H(f.Justification)).Append("</td>");
                    sb.Append("</tr>");
                    if ((f.Image ?? f.Picture?.ToDataUri()) is { Length: > 0 } img && img.StartsWith("data:image/", StringComparison.Ordinal))
                        sb.Append("<tr><td colspan=\"6\"><img class=\"snap\" alt=\"snapshot\" src=\"").Append(img).Append("\"></td></tr>");
                }
                sb.Append("</table></details>");
            }
            sb.Append("</td></tr>");
        }
        sb.Append("</table>");
        if (report.Model.ReadNotes.Count > 0)
        {
            sb.Append("<h3>Notes from reading the model</h3><ul>");
            foreach (var n in report.Model.ReadNotes) sb.Append("<li>").Append(H(n)).Append("</li>");
            sb.Append("</ul>");
        }
        if (report.Model.Tolerances is { Count: > 0 } tol)
        {
            sb.Append("<h3>Geometry tolerances used</h3><ul>");
            foreach (var kv in tol)
                sb.Append("<li>").Append(H(kv.Key)).Append(" = ").Append(kv.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                  .Append(": ").Append(H(GeometryTolerances.Meaning(kv.Key))).Append("</li>");
            sb.Append("<li>Set geometry.&lt;name&gt; in the project profile to use the BEP's value instead.</li></ul>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    public static string Label(ResultStatus s) => s switch
    {
        ResultStatus.NotChecked => "Not checked",
        ResultStatus.NotApplicable => "Not applicable",
        _ => s.ToString(),
    };

    /// <summary>Failures first, then review, not checked, manual, pass, not applicable.</summary>
    public static IEnumerable<RuleResult> Order(IEnumerable<RuleResult> results) =>
        results.OrderBy(r => r.Status switch
        {
            ResultStatus.Fail => 0, ResultStatus.Review => 1, ResultStatus.NotChecked => 2,
            ResultStatus.Manual => 3, ResultStatus.Pass => 4, _ => 5,
        });

    /// <summary>CSV of every finding, for Excel.</summary>
    public static string Csv(CheckReport report)
    {
        static string C(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Rule,Ref,Status,Rule title,Result,Element,Element id,Problem,Suggested fix,Team to confirm,Level,Justification\r\n");
        foreach (var r in Order(report.Results))
        {
            if (r.Findings.Count == 0)
                sb.Append(string.Join(",", C(r.Rule.Id), C(r.Rule.Source.Ref), C(Label(r.Status)), C(r.Rule.Title), C(r.Message), "", "", "", "", "", "", "")).Append("\r\n");
            foreach (var f in r.Findings)
                sb.Append(string.Join(",", C(r.Rule.Id), C(r.Rule.Source.Ref), C(Label(r.Status)), C(r.Rule.Title), C(r.Message),
                    C(f.ElementName), C(f.ElementId), C(f.Problem), C(f.SuggestedShown), C(f.Confirm), C(Reference.FindingLevels.NameOf(f.Level)), C(f.Justification))).Append("\r\n");
        }
        return sb.ToString();
    }
}
