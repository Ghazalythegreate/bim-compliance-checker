using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Importer;

/// <summary>
/// Per-project scope: a tick sheet listing every rule with "Applies" Yes/No, pre-filled from the
/// project's BIM uses. The user changes ticks and reasons; <see cref="ApplyToProfile"/> saves them in the profile.
/// </summary>
public static class ScopeWorkbook
{
    public static void Write(RuleSet ruleSet, ProjectProfile? profile, string path)
    {
        using var wb = new XLWorkbook();

        var uses = wb.Worksheets.Add("BIM uses");
        uses.Cell(1, 1).Value = "In scope"; uses.Cell(1, 2).Value = "BIM use"; uses.Cell(1, 3).Value = "Description";
        var selected = (profile?.Get("scope.bimUses") as JsonArray)?.Select(n => n?.ToString()).ToHashSet() ?? [];
        int r = 2;
        foreach (var (key, desc) in BimUses.Descriptions)
        {
            uses.Cell(r, 1).Value = selected.Count == 0 || selected.Contains(key) ? "Yes" : "No";
            uses.Cell(r, 2).Value = key;
            uses.Cell(r, 3).Value = desc;
            r++;
        }
        uses.Range(1, 1, r - 1, 3).CreateTable("BimUses");
        uses.Range(2, 1, r - 1, 1).CreateDataValidation().List("\"Yes,No\"");
        uses.Columns().AdjustToContents(1, 90);

        var ws = wb.Worksheets.Add("Rules in scope");
        string[] h = ["Applies", "Reason", "Rule ID", "Checklist ref", "Title", "BIM uses", "Automation", "Severity", "Category", "Shown as", "Shown reason"];
        for (int c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        r = 2;
        foreach (var rule in ruleSet.Rules.Where(x => x.Status != RuleStatus.Rejected))
        {
            var a = Applicability.For(rule, profile);
            ws.Cell(r, 1).Value = a.Applies ? "Yes" : "No";
            ws.Cell(r, 2).Value = a.Reason ?? "";
            ws.Cell(r, 3).Value = rule.Id;
            ws.Cell(r, 4).Value = rule.Source.Ref ?? "";
            ws.Cell(r, 5).Value = rule.Title;
            ws.Cell(r, 6).Value = string.Join(", ", rule.BimUses ?? []);
            ws.Cell(r, 7).Value = rule.Automation.ToString();
            ws.Cell(r, 8).Value = rule.Severity.ToString();
            ws.Cell(r, 9).Value = rule.Category ?? "";
            // hidden: what the sheet showed, to detect the user's own changes
            ws.Cell(r, 10).Value = a.Applies ? "Yes" : "No";
            ws.Cell(r, 11).Value = a.Reason ?? "";
            if (!a.Applies) ws.Row(r).Style.Font.FontColor = XLColor.Gray;
            r++;
        }
        ws.Range(1, 1, Math.Max(r - 1, 2), h.Length).CreateTable("RulesInScope");
        ws.Range(2, 1, Math.Max(r - 1, 2), 1).CreateDataValidation().List("\"Yes,No\"");
        ws.Column(1).Width = 9; ws.Column(2).Width = 40; ws.Column(3).Width = 22; ws.Column(5).Width = 50; ws.Column(6).Width = 28;
        ws.Column(10).Hide();
        ws.Column(11).Hide();
        ws.SheetView.FreezeRows(1);

        var help = wb.Worksheets.Add("How to use");
        help.Cell(1, 1).Value = "1. On 'BIM uses', set In scope to Yes/No for this project (e.g. No for 4d and 5d on a 3D-coordination-only job).";
        help.Cell(2, 1).Value = "2. On 'Rules in scope', change any single rule's Applies tick and give a reason. A changed tick overrides the BIM-use setting.";
        help.Cell(3, 1).Value = "3. Save, then run: bimcheck scope-apply <rules.json> <this file> --profile <project-profile.json>";
        help.Cell(4, 1).Value = "Rules that do not apply appear in the report as 'Not applicable' with the reason, and are left out of the pass/fail score.";
        help.Column(1).Width = 130;
        wb.SaveAs(path);
    }

    /// <summary>
    /// Writes the ticked BIM uses and every per-rule tick that differs from what the BIM uses alone would give
    /// into the profile's "scope" section. Returns (applies, notApplicable, overrides).
    /// </summary>
    public static (int Applies, int NotApplicable, int Overrides) ApplyToProfile(RuleSet ruleSet, string scopePath, string profilePath)
    {
        var root = File.Exists(profilePath)
            ? JsonNode.Parse(File.ReadAllText(profilePath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject()
            : new JsonObject();

        using var wb = new XLWorkbook(scopePath);
        var bimUses = new JsonArray();
        foreach (var row in wb.Worksheet("BIM uses").RowsUsed().Skip(1))
            if (IsYes(row.Cell(1).GetString())) bimUses.Add(row.Cell(2).GetString().Trim());

        var scope = new JsonObject { ["bimUses"] = bimUses, ["rules"] = new JsonObject() };
        root["scope"] = scope;
        var baseline = new ProjectProfile(root); // BIM uses only, no per-rule ticks yet

        var ticks = new JsonObject();
        foreach (var row in wb.Worksheet("Rules in scope").RowsUsed().Skip(1))
        {
            var id = row.Cell(3).GetString().Trim();
            var rule = ruleSet.Rules.FirstOrDefault(x => x.Id == id);
            if (rule is null) continue;
            bool applies = IsYes(row.Cell(1).GetString());
            var shown = row.Cell(10).GetString();
            var reason = row.Cell(2).GetString().Trim();
            var fromUses = Applicability.For(rule, baseline);
            // Only a tick the user changed on this sheet is a per-rule override; untouched rows follow the BIM uses.
            // A typed reason also counts as a deliberate tick, e.g. "Yes - phasing required by client" on a 4D rule.
            bool reasonTyped = reason.Length > 0 && reason != row.Cell(11).GetString().Trim();
            bool changedByUser = reasonTyped || (shown.Length > 0 ? IsYes(shown) != applies : fromUses.Applies != applies);
            if (changedByUser && fromUses.Applies != applies)
                ticks[id] = new JsonObject
                {
                    ["applies"] = applies,
                    ["reason"] = reason.Length > 0 && reason != fromUses.Reason ? reason : applies ? "Ticked on for this project" : "Ticked off for this project",
                };
        }
        scope["rules"] = ticks;
        File.WriteAllText(profilePath, root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));

        var (a, n) = Applicability.Count(ruleSet, new ProjectProfile(root));
        return (a, n, ticks.Count);
    }

    private static bool IsYes(string s) => s.Trim().ToLowerInvariant() is "yes" or "y" or "true" or "1" or "x" or "✓";
}
