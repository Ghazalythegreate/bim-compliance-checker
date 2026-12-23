using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BimRevizto;

/// <summary>The report as a web page, a CSV for Excel, and JSON for other tools.</summary>
public static class ReportFiles
{
    public static string Label(SetResult r) => r switch { SetResult.Empty => "Empty", SetResult.NotChecked => "Not checked", _ => "Finds objects" };

    public static string Html(SearchSetReport r)
    {
        static string H(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Search set check - ")
            .Append(H(r.Project)).Append("</title><style>")
            .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px auto;padding:0 16px;color:#1f2933;max-width:1100px}h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:24px 0 6px}")
            .Append(".meta{color:#52606d;font-size:13px}.tiles{display:flex;gap:10px;flex-wrap:wrap;margin:16px 0}.tile{border:1px solid #d9e2ec;border-radius:6px;padding:8px 14px;min-width:110px;font-size:13px}.tile b{display:block;font-size:22px}")
            .Append("table{border-collapse:collapse;width:100%;font-size:13px}th,td{border-bottom:1px solid #e4e7eb;padding:6px;text-align:left;vertical-align:top}th{background:#f5f7fa}")
            .Append(".Empty b{color:#b42318}.NotChecked b{color:#b54708}.FindsObjects b{color:#1f7a3a}.warn{background:#fff8e6;border:1px solid #f0d48a;border-radius:6px;padding:8px 12px;font-size:13px}summary{cursor:pointer;font-size:16px;font-weight:600;margin:24px 0 6px}")
            .Append("</style></head><body><h1>Revizto search set check</h1><div class=\"meta\">Project: ").Append(H(r.Project))
            .Append(" · Folder: ").Append(H(r.Folder)).Append(" · Project version ").Append(r.ProjectVersion)
            .Append(" · ").Append(r.RunAt.ToString("yyyy-MM-dd HH:mm")).Append("</div>");
        foreach (var w in r.Warnings) sb.Append("<p class=\"warn\">").Append(H(w)).Append("</p>");
        sb.Append("<div class=\"tiles\"><div class=\"tile\"><b>").Append(r.Sets.Count).Append("</b>Search sets</div>");
        foreach (var s in Enum.GetValues<SetResult>())
            sb.Append("<div class=\"tile ").Append(s).Append("\"><b>").Append(r.Count(s)).Append("</b>").Append(Label(s)).Append("</div>");
        sb.Append("</div>");
        if (r.Sets.Count == 0) sb.Append("<p>There are no search sets in this folder.</p>");
        else if (r.Count(SetResult.Empty) == 0) sb.Append("<p>No empty search sets were found").Append(r.Count(SetResult.NotChecked) > 0 ? " among those that could be checked" : "").Append(".</p>");
        Table(SetResult.Empty, "Empty search sets", true);
        Table(SetResult.NotChecked, "Not checked: look at these in Revizto", true);
        Table(SetResult.FindsObjects, "Search sets that find objects", false);
        return sb.Append("</body></html>").ToString();

        void Table(SetResult which, string title, bool open)
        {
            var rows = r.Sets.Where(s => s.Result == which).ToList();
            if (rows.Count == 0) return;
            bool notes = which == SetResult.NotChecked;
            sb.Append(open ? $"<h2>{title} ({rows.Count})</h2>" : $"<details><summary>{title} ({rows.Count})</summary>");
            sb.Append("<table><tr><th>Search set</th><th>Folder</th>").Append(notes ? "<th>Reason</th>" : "").Append("</tr>");
            foreach (var s in rows)
                sb.Append("<tr><td>").Append(H(s.Name)).Append("</td><td>").Append(H(s.Folder)).Append("</td>")
                  .Append(notes ? $"<td>{H(s.Note)}</td>" : "").Append("</tr>");
            sb.Append("</table>").Append(open ? "" : "</details>");
        }
    }

    public static string Csv(SearchSetReport r)
    {
        // Excel runs text that starts with = + - @ as a formula, so such names get a leading apostrophe.
        static string C(string s) => "\"" + (s.Length > 0 && "=+-@\t\r".Contains(s[0]) ? "'" : "") + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("\uFEFFResult,Search set,Folder,Note\r\n");
        foreach (var s in r.Sets) sb.Append(string.Join(",", C(Label(s.Result)), C(s.Name), C(s.Folder), C(s.Note))).Append("\r\n");
        return sb.ToString();
    }

    public static string Json(SearchSetReport r) => JsonSerializer.Serialize(r, new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    });
}
