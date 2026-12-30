using System.Text.Json;
using System.Text.Json.Nodes;

namespace BimChecker.Core.Engine;

/// <summary>
/// A check report as plain JSON: the tool, the counts and every result with its findings, suggested fixes and
/// explanations. The same shape is returned by the command line (--json) and, later, by the MCP server's tools.
/// </summary>
public static class ReportJson
{
    public static JsonObject Build(CheckReport report, string? tool = null)
    {
        var results = new JsonArray();
        foreach (var r in HtmlReport.Order(report.Results))
        {
            var findings = new JsonArray();
            foreach (var f in r.Findings)
            {
                findings.Add(new JsonObject
                {
                    ["elementId"] = f.ElementId, ["element"] = f.ElementName, ["category"] = f.Category,
                    ["problem"] = f.Problem, ["found"] = f.Found, ["suggested"] = f.Suggested, ["shouldBe"] = f.ShouldBe, ["whatToDo"] = f.Action,
                    ["fixType"] = f.FixType, ["fixProperty"] = f.FixProperty, ["forReview"] = f.ForReview ? true : null,
                    ["teamToConfirm"] = f.Confirm, ["level"] = f.Level, ["justification"] = f.Justification, ["otherIds"] = f.OtherIds is null ? null : new JsonArray(f.OtherIds.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                    ["at"] = f.At is null ? null : new JsonArray(f.At.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                    ["explanation"] = f.Explanation is null ? null : new JsonArray(f.Explanation.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                });
            }
            results.Add(new JsonObject
            {
                ["rule"] = r.Rule.Id, ["ref"] = r.Rule.Source.Ref, ["title"] = r.Rule.Title, ["status"] = r.Status.ToString(),
                ["message"] = r.Message, ["expected"] = r.Expected, ["fix"] = r.FixInstruction,
                ["failCount"] = r.FailCount, ["checkedCount"] = r.CheckedCount, ["findings"] = findings,
            });
        }
        var counts = new JsonObject();
        foreach (ResultStatus s in Enum.GetValues(typeof(ResultStatus))) counts[s.ToString()] = report.Count(s);
        return new JsonObject
        {
            ["checkerVersion"] = ToolVersion.Number, ["tool"] = tool, ["toolName"] = BuiltInRules.ToolName(tool), ["ruleSet"] = report.RuleSetName, ["profile"] = report.ProfileName,
            ["model"] = report.Model.FileName, ["platform"] = report.Model.Platform, ["checkedAt"] = report.RunAt.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["score"] = report.Score, ["counts"] = counts, ["skipped"] = report.SkippedNote, ["results"] = results,
        };
    }

    public static string Write(CheckReport report, string? tool = null) =>
        Build(report, tool).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
}
