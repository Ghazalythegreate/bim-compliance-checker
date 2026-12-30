using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Packages;
using ClosedXML.Excel;

namespace BimAgent.Tools;

/// <summary>A cause the agent found behind several issues, as written in the report and comment sheet.</summary>
public sealed record Cause(string Title, string Explanation, string Priority, List<string> RuleIds, List<string> ElementIds, string Fix);

/// <summary>One fix the person approved (recorded for the fix package; applied on the work PC in phase B).</summary>
public sealed record ApprovedFix(string ElementId, string? ElementName, string? RuleId, string Property, string? Current, string Proposed, string? Reason, DateTime ApprovedAt);

public sealed class ProposeFixesTool : AgentTool
{
    public override string Name => "propose_fixes";
    public override string Description =>
        "Put fixes in front of the person on an approval card, each with the element, the value now and the proposed value (and a picture when there is one). " +
        "The person approves or rejects each one; you get their answers back. Approved fixes are saved for the fix package that goes back to the work PC. " +
        "Nothing is changed in any model by this tool. Group fixes for one cause into one card (up to 150).";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("title", PStr("Card title in plain words, e.g. 'Rename 12 storm pipes to the KSIA pattern'."), true),
        ("why", PStr("One or two sentences: the cause and the evidence."), true),
        ("fixes", PObjList("The fixes.", S(
            ("element_id", PStr("Element id."), true),
            ("property", PStr("What changes: Name, a parameter, Layer..."), true),
            ("proposed", PStr("New value."), true),
            ("current", PStr("Value now."), false),
            ("rule_id", PStr("Rule this fixes."), false),
            ("reason", PStr("Short reason if it differs from the card's."), false))), true));
    public override string Activity(JsonElement input) => $"Asking you to approve: {Str(input, "title")}";

    public override async Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var (path, pkg) = ctx.Package(Req(input, "package"));
        var fixes = Objects(input, "fixes").Take(150).Select((f, i) => new
        {
            Key = "f" + i,
            Id = Req(f, "element_id"),
            Property = Req(f, "property"),
            Proposed = Req(f, "proposed"),
            Current = Str(f, "current"),
            Rule = Str(f, "rule_id"),
            Reason = Str(f, "reason"),
        }).ToList();
        if (fixes.Count == 0) throw new AgentToolException("No fixes given.");

        var items = fixes.Select(f =>
        {
            var el = pkg.Model.Elements.FirstOrDefault(e => string.Equals(e.Id, f.Id, StringComparison.OrdinalIgnoreCase));
            var current = f.Current ?? el?.Get(f.Property);
            return new ApprovalItem(f.Key, $"{el?.Label ?? f.Id} ({f.Property})", f.Reason, current, f.Proposed,
                pkg.Pictures.ContainsKey(f.Id) ? ctx.PictureUrl(path, f.Id) : null);
        }).ToList();

        var answers = await ctx.Session.AskApprovalAsync(Req(input, "title"), Str(input, "why"), items, ct);

        var approved = new List<ApprovedFix>();
        foreach (var f in fixes)
            if (answers.TryGetValue(f.Key, out var a) && a.Approved)
            {
                var el = pkg.Model.Elements.FirstOrDefault(e => string.Equals(e.Id, f.Id, StringComparison.OrdinalIgnoreCase));
                approved.Add(new ApprovedFix(f.Id, el?.Name, f.Rule, f.Property, f.Current ?? el?.Get(f.Property), f.Proposed, f.Reason, DateTime.Now));
            }
        if (approved.Count > 0) FixStore.Add(ctx, path, pkg, approved);

        var rejected = fixes.Where(f => !(answers.TryGetValue(f.Key, out var a) && a.Approved)).Select(f => new
        {
            element = f.Id, note = answers.TryGetValue(f.Key, out var a) ? a.Note : null,
        }).ToList();
        return ToolOutput.Json(new
        {
            approved = approved.Count,
            rejected = rejected.Count,
            rejectedItems = rejected,
            savedTo = approved.Count > 0 ? ctx.Workspace.RelativeToRoot(FixStore.PathFor(ctx, pkg)) : null,
            note = "Approved fixes are recorded only. They are applied in Revit / Civil 3D on the work PC from the fix package (coming in phase B).",
        });
    }
}

/// <summary>Approved fixes per model, kept in Outputs as "&lt;model&gt; - approved fixes.json".</summary>
public static class FixStore
{
    public static string PathFor(AgentContext ctx, ModelPackage pkg) =>
        Path.Combine(ctx.Workspace.Outputs, Workspace.Safe(Path.GetFileNameWithoutExtension(pkg.Model.FileName) + " - approved fixes") + ".json");

    public static List<ApprovedFix> Load(AgentContext ctx, ModelPackage pkg)
    {
        var p = PathFor(ctx, pkg);
        if (!File.Exists(p)) return [];
        var doc = JsonNode.Parse(File.ReadAllText(p));
        return doc?["fixes"]?.Deserialize<List<ApprovedFix>>(AgentJson.Options) ?? [];
    }

    public static void Add(AgentContext ctx, string packagePath, ModelPackage pkg, List<ApprovedFix> fixes)
    {
        var all = Load(ctx, pkg);
        // A later approval for the same element and property replaces the earlier one.
        all.RemoveAll(o => fixes.Any(n => n.ElementId == o.ElementId && string.Equals(n.Property, o.Property, StringComparison.OrdinalIgnoreCase)));
        all.AddRange(fixes);
        var doc = new JsonObject
        {
            ["format"] = "bim-agent-approved-fixes",
            ["version"] = 1,
            ["model"] = pkg.Model.FileName,
            ["platform"] = pkg.Model.Platform,
            ["package"] = Path.GetFileName(packagePath),
            ["fixes"] = JsonSerializer.SerializeToNode(all, AgentJson.Options),
        };
        File.WriteAllText(PathFor(ctx, pkg), doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        ctx.Session.Emit("file", new JsonObject { ["name"] = Path.GetFileName(PathFor(ctx, pkg)), ["path"] = ctx.Workspace.RelativeToRoot(PathFor(ctx, pkg)), ["kind"] = "fixes" });
    }
}

public sealed class WriteQcReportTool : AgentTool
{
    public override string Name => "write_qc_report";
    public override string Description =>
        "Write the QC outputs for a package from its last run_checks: (1) a QC report web page with your summary, the causes you found " +
        "(each with explanation, priority, the rules and elements involved, pictures and the fix), the fixes approved so far, then every check with its result; and " +
        "(2) a client comment sheet in Excel with one row per issue, its cause, the suggested fix and columns for the designer's response. " +
        "Results come from the check engine; you supply only the summary, causes and open items.";
    public override JsonObject Schema => S(
        ("package", PStr("Package file name."), true),
        ("summary", PStr("3 to 8 sentences in plain language: overall state, main causes, what to do first."), true),
        ("causes", PObjList("Causes behind the issues, most important first.", S(
            ("title", PStr("e.g. 'Pipe names use underscores instead of hyphens'."), true),
            ("explanation", PStr("What is wrong and the evidence."), true),
            ("priority", PStr("High, Medium or Low.", "High", "Medium", "Low"), true),
            ("rule_ids", PStrList("Rules this cause explains."), true),
            ("element_ids", PStrList("Elements involved (all, or the main ones)."), false),
            ("fix", PStr("How to fix it."), true))), true),
        ("open_items", PStrList("Things still open: checks that could not run and what document or file they need, manual checks for the reviewer."), false),
        ("title", PStr("Report title. Default 'QC report: <model>'."), false));
    public override string Activity(JsonElement input) => "Writing the QC report and comment sheet";

    public override Task<ToolOutput> RunAsync(JsonElement input, AgentContext ctx, CancellationToken ct)
    {
        var pkgName = Req(input, "package");
        var run = ctx.LastCheck(pkgName);
        var (path, pkg) = ctx.Package(pkgName);
        var causes = Objects(input, "causes").Select(c => new Cause(
            Req(c, "title"), Req(c, "explanation"), Str(c, "priority") ?? "Medium",
            StrList(c, "rule_ids"), StrList(c, "element_ids"), Req(c, "fix"))).ToList();
        var openItems = StrList(input, "open_items");
        var summary = Req(input, "summary");
        var model = Path.GetFileNameWithoutExtension(pkg.Model.FileName);
        var title = Str(input, "title") ?? $"QC report: {pkg.Model.FileName}";
        var fixes = FixStore.Load(ctx, pkg);

        var htmlPath = ctx.Workspace.NewOutput($"{model} - QC report {DateTime.Now:yyyy-MM-dd}", ".html");
        File.WriteAllText(htmlPath, QcReport.Html(title, summary, causes, openItems, fixes, run, pkg), new UTF8Encoding(true));
        var xlsxPath = ctx.Workspace.NewOutput($"{model} - comment sheet {DateTime.Now:yyyy-MM-dd}", ".xlsx");
        var rows = QcReport.CommentSheet(xlsxPath, title, summary, causes, openItems, run, pkg);

        foreach (var (p, kind) in new[] { (htmlPath, "report"), (xlsxPath, "sheet") })
            ctx.Session.Emit("file", new JsonObject { ["name"] = Path.GetFileName(p), ["path"] = ctx.Workspace.RelativeToRoot(p), ["kind"] = kind });

        return Task.FromResult(ToolOutput.Json(new
        {
            report = Path.GetFileName(htmlPath),
            commentSheet = Path.GetFileName(xlsxPath),
            commentRows = rows,
            unassignedRules = run.Report.Results.Where(r => r.Status is ResultStatus.Fail or ResultStatus.Review)
                .Select(r => r.Rule.Id).Where(id => !causes.Any(c => c.RuleIds.Contains(id, StringComparer.OrdinalIgnoreCase))).ToList(),
            note = "Both files are in the Outputs folder and linked in the chat.",
        }));
    }
}

public static class QcReport
{
    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Html(string title, string summary, List<Cause> causes, List<string> openItems, List<ApprovedFix> fixes, CheckRun run, ModelPackage pkg)
    {
        var report = run.Report;
        // Pictures from the package go into the full results too.
        foreach (var f in report.Results.SelectMany(r => r.Findings))
            if (f.ElementId is not null && f.Image is null && pkg.Pictures.TryGetValue(f.ElementId, out var png))
                f.Image = "data:image/png;base64," + Convert.ToBase64String(png);
        var full = HtmlReport.Build(report);

        var sb = new StringBuilder();
        sb.Append("<style>.agent{border:1px solid #cbd2d9;border-radius:8px;padding:14px 18px;margin:16px 0;background:#fbfcfd}")
          .Append(".agent h2{font-size:18px;margin:0 0 8px}.cause{border-top:1px solid #e4e7eb;padding:10px 0}.cause h3{font-size:15px;margin:0 0 4px}")
          .Append(".pri{display:inline-block;font-size:11px;font-weight:600;border-radius:10px;padding:1px 8px;margin-right:6px}.High{background:#fde2e1;color:#b42318}")
          .Append(".Medium{background:#fff1d6;color:#b54708}.Low{background:#e3f2e6;color:#1f7a3a}.pics img{max-width:300px;border:1px solid #ccc;margin:4px 6px 0 0}")
          .Append(".small{color:#52606d;font-size:12px}</style>");
        sb.Append("<div class=\"agent\"><h2>").Append(H(title)).Append("</h2>");
        sb.Append("<p class=\"small\">Written by the BIM Agent from the check results. Pass and fail come from the check engine; the grouping into causes and the wording are the agent's, for the reviewer to confirm.</p>");
        foreach (var para in summary.Split("\n\n")) sb.Append("<p>").Append(H(para).Replace("\n", "<br>")).Append("</p>");

        if (causes.Count > 0)
        {
            sb.Append("<h2>Causes found</h2>");
            int n = 1;
            foreach (var c in causes)
            {
                var findings = report.Results.Where(r => c.RuleIds.Contains(r.Rule.Id, StringComparer.OrdinalIgnoreCase)).SelectMany(r => r.Findings).ToList();
                var count = report.Results.Where(r => c.RuleIds.Contains(r.Rule.Id, StringComparer.OrdinalIgnoreCase)).Sum(r => Math.Max(r.FailCount, r.Findings.Count));
                sb.Append("<div class=\"cause\"><h3>").Append(n++).Append(". <span class=\"pri ").Append(H(c.Priority)).Append("\">").Append(H(c.Priority)).Append("</span>")
                  .Append(H(c.Title)).Append("</h3><div>").Append(H(c.Explanation)).Append("</div>")
                  .Append("<div><b>Fix:</b> ").Append(H(c.Fix)).Append("</div>")
                  .Append("<div class=\"small\">Rules: ").Append(H(string.Join(", ", c.RuleIds))).Append(" · ").Append(count).Append(" issue(s)");
                if (c.ElementIds.Count > 0) sb.Append(" · Elements: ").Append(H(string.Join(", ", c.ElementIds.Take(25)))).Append(c.ElementIds.Count > 25 ? $" and {c.ElementIds.Count - 25} more" : "");
                sb.Append("</div>");
                var pics = c.ElementIds.Concat(findings.Select(f => f.ElementId ?? "")).Distinct().Where(pkg.Pictures.ContainsKey).Take(6).ToList();
                if (pics.Count > 0)
                {
                    sb.Append("<div class=\"pics\">");
                    foreach (var id in pics) sb.Append("<img alt=\"").Append(H(id)).Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(pkg.Pictures[id])).Append("\">");
                    sb.Append("</div>");
                }
                sb.Append("</div>");
            }
        }
        if (fixes.Count > 0)
        {
            sb.Append("<h2>Fixes approved</h2><table><tr><th>Element</th><th>What</th><th>Now</th><th>Approved value</th><th>Rule</th></tr>");
            foreach (var f in fixes)
                sb.Append("<tr><td>").Append(H(f.ElementName ?? f.ElementId)).Append("</td><td>").Append(H(f.Property)).Append("</td><td>").Append(H(f.Current))
                  .Append("</td><td class=\"sug\">").Append(H(f.Proposed)).Append("</td><td>").Append(H(f.RuleId)).Append("</td></tr>");
            sb.Append("</table><p class=\"small\">Approved fixes are applied on the work PC from the fix package.</p>");
        }
        if (openItems.Count > 0)
        {
            sb.Append("<h2>Still open</h2><ul>");
            foreach (var o in openItems) sb.Append("<li>").Append(H(o)).Append("</li>");
            sb.Append("</ul>");
        }
        sb.Append("</div><h2>All checks</h2>");

        var anchor = "<table><tr><th>Rule</th>";
        var i = full.IndexOf(anchor, StringComparison.Ordinal);
        return i < 0 ? full.Replace("</body>", sb + "</body>") : full.Insert(i, sb.ToString());
    }

    /// <summary>Client comment sheet: one row per issue. Returns the number of rows.</summary>
    public static int CommentSheet(string path, string title, string summary, List<Cause> causes, List<string> openItems, CheckRun run, ModelPackage pkg)
    {
        var report = run.Report;
        using var wb = new XLWorkbook();

        var info = wb.AddWorksheet("Summary");
        var rowsInfo = new (string, string)[]
        {
            ("Report", title),
            ("Model", pkg.Model.FileName),
            ("Read by", pkg.Model.ReadBy ?? ""),
            ("Exported", pkg.Manifest.CreatedAt.ToString("yyyy-MM-dd HH:mm")),
            ("Rules", report.RuleSetName),
            ("Project profile", report.ProfileName ?? ""),
            ("Checked", report.RunAt.ToString("yyyy-MM-dd HH:mm")),
            ("Score", report.Score is { } s ? $"{s}%" : "-"),
            ("Result counts", string.Join(", ", Enum.GetValues<ResultStatus>().Select(st => $"{HtmlReport.Label(st)} {report.Count(st)}"))),
            ("Skipped", report.SkippedNote ?? ""),
            ("Summary", summary),
        };
        for (int i = 0; i < rowsInfo.Length; i++) { info.Cell(i + 1, 1).Value = rowsInfo[i].Item1; info.Cell(i + 1, 2).Value = rowsInfo[i].Item2; }
        info.Column(1).Width = 18; info.Column(1).Style.Font.Bold = true; info.Column(2).Width = 110;
        info.Column(2).Style.Alignment.WrapText = true;
        int r0 = rowsInfo.Length + 2;
        info.Cell(r0, 1).Value = "Causes"; info.Cell(r0, 1).Style.Font.Bold = true;
        for (int i = 0; i < causes.Count; i++)
            info.Cell(r0 + 1 + i, 1).Value = $"C{i + 1} ({causes[i].Priority})";
        for (int i = 0; i < causes.Count; i++)
            info.Cell(r0 + 1 + i, 2).Value = $"{causes[i].Title}. {causes[i].Explanation} Fix: {causes[i].Fix}";
        if (openItems.Count > 0)
        {
            int o = r0 + causes.Count + 2;
            info.Cell(o, 1).Value = "Still open"; info.Cell(o, 1).Style.Font.Bold = true;
            for (int i = 0; i < openItems.Count; i++) info.Cell(o + 1 + i, 2).Value = openItems[i];
        }

        var ws = wb.AddWorksheet("Comments");
        string[] headers = ["No", "Checklist ref", "Rule", "Check", "Priority", "Cause", "Element id", "Element", "Category", "Comment", "Found", "Suggested fix", "Status", "Designer response", "Reviewer close-out"];
        for (int c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        int row = 2, no = 1;
        string CauseFor(string ruleId)
        {
            var i = causes.FindIndex(c => c.RuleIds.Contains(ruleId, StringComparer.OrdinalIgnoreCase));
            return i < 0 ? "" : $"C{i + 1}: {causes[i].Title}";
        }
        string PriorityFor(RuleResult r)
        {
            var c = causes.FirstOrDefault(c => c.RuleIds.Contains(r.Rule.Id, StringComparer.OrdinalIgnoreCase));
            return c?.Priority ?? r.Rule.Severity.ToString();
        }
        foreach (var r in HtmlReport.Order(report.Results).Where(r => r.Status is ResultStatus.Fail or ResultStatus.Review or ResultStatus.NotChecked))
        {
            var items = r.Findings.Count > 0 ? r.Findings : [new Finding { Problem = r.Message }];
            foreach (var f in items.Take(2000))
            {
                ws.Cell(row, 1).Value = no++;
                ws.Cell(row, 2).Value = r.Rule.Source.Ref ?? "";
                ws.Cell(row, 3).Value = r.Rule.Id;
                ws.Cell(row, 4).Value = r.Rule.Title;
                ws.Cell(row, 5).Value = r.Status == ResultStatus.NotChecked ? "Info" : PriorityFor(r);
                ws.Cell(row, 6).Value = CauseFor(r.Rule.Id);
                ws.Cell(row, 7).Value = f.ElementId ?? "";
                ws.Cell(row, 8).Value = f.ElementName ?? (f.ElementId is null ? "(model)" : "");
                ws.Cell(row, 9).Value = f.Category ?? "";
                ws.Cell(row, 10).Value = r.Status == ResultStatus.NotChecked ? "Not checked: " + f.Problem : f.Problem;
                ws.Cell(row, 11).Value = f.Found ?? "";
                ws.Cell(row, 12).Value = f.Suggested ?? System.Text.RegularExpressions.Regex.Replace(r.FixInstruction ?? "", @"^Highlight and snapshot for the reviewer\.\s*", "");
                ws.Cell(row, 13).Value = "Open";
                row++;
            }
            if (r.FailCount > r.Findings.Count && r.Findings.Count > 0)
            {
                ws.Cell(row, 1).Value = no++;
                ws.Cell(row, 3).Value = r.Rule.Id;
                ws.Cell(row, 10).Value = $"{r.FailCount - r.Findings.Count} more of the same not listed; see the QC report.";
                ws.Cell(row, 13).Value = "Open";
                row++;
            }
        }
        var last = Math.Max(row - 1, 2);
        ws.Range(1, 1, last, headers.Length).CreateTable("Comments").Theme = XLTableTheme.TableStyleLight9;
        int[] widths = [6, 12, 22, 36, 9, 34, 11, 30, 16, 50, 26, 34, 9, 34, 24];
        for (int c = 0; c < widths.Length; c++) ws.Column(c + 1).Width = widths[c];
        foreach (var c in new[] { 4, 6, 10, 11, 12, 14, 15 }) ws.Column(c).Style.Alignment.WrapText = true;
        ws.Range(2, 1, last, headers.Length).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);

        var manual = report.Results.Where(r => r.Status == ResultStatus.Manual).ToList();
        if (manual.Count > 0)
        {
            var ms = wb.AddWorksheet("Manual checks");
            string[] mh = ["Checklist ref", "Rule", "Check", "Checklist text", "Pass / Fail", "Reviewer note"];
            for (int c = 0; c < mh.Length; c++) ms.Cell(1, c + 1).Value = mh[c];
            int mr = 2;
            foreach (var r in manual)
            {
                ms.Cell(mr, 1).Value = r.Rule.Source.Ref ?? ""; ms.Cell(mr, 2).Value = r.Rule.Id; ms.Cell(mr, 3).Value = r.Rule.Title; ms.Cell(mr, 4).Value = r.Rule.Source.Text;
                mr++;
            }
            ms.Range(1, 1, Math.Max(mr - 1, 2), mh.Length).CreateTable("Manual").Theme = XLTableTheme.TableStyleLight9;
            int[] mw = [12, 24, 40, 70, 12, 40];
            for (int c = 0; c < mw.Length; c++) ms.Column(c + 1).Width = mw[c];
            ms.Column(4).Style.Alignment.WrapText = true;
        }
        wb.Worksheet("Comments").SetTabActive();
        wb.SaveAs(path);
        return no - 1;
    }
}
