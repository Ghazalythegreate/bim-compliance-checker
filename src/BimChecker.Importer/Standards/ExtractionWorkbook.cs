using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;
using ClosedXML.Excel;

namespace BimChecker.Importer.Standards;

/// <summary>
/// Human-in-the-loop step for standards: every value and naming scheme read from the client's documents is shown
/// with its document, location and quote. The BIM manager approves, rejects or edits each one; only approved items
/// are written to the project profile (with their source, so every check can say where its value came from).
/// </summary>
public static class ExtractionWorkbook
{
    private static readonly JsonSerializerOptions Compact = new(RuleSet.JsonOptions) { WriteIndented = false };

    private static readonly string[] ValueHeaders =
        ["Decision", "Key", "Value (edit if needed)", "Document", "Location", "Quote from the document", "Confidence", "Note", "Needed by rules", "Conflict", "_json", "_rev"];
    private static readonly string[] SchemeHeaders =
        ["Decision", "Scheme", "Name", "Applies to", "Template", "Fields", "Examples tested against the scheme", "Fills profile keys", "Document", "Location", "Quote", "Notes", "_scheme", "_targets", "_rev", "_tables"];

    public static void Write(StandardsMerge merge, IReadOnlyList<NeededKey> needed, string path)
    {
        using var wb = new XLWorkbook();
        WriteValues(wb.AddWorksheet("Values"), merge);
        WriteSchemes(wb.AddWorksheet("Naming schemes"), merge);
        WriteCodes(wb.AddWorksheet("Code lists"), merge);
        WriteGaps(wb.AddWorksheet("Not found"), merge);
        var notes = wb.AddWorksheet("Notes");
        notes.Cell(1, 1).Value = "Document"; notes.Cell(1, 2).Value = "What the reviewer should know";
        int n = 2;
        foreach (var (doc, note) in merge.Notes) { notes.Cell(n, 1).Value = doc; notes.Cell(n, 2).Value = note; n++; }
        Finish(notes, n, 2, [(1, 22), (2, 120)], [2]);
        WriteHowTo(wb.AddWorksheet("How to review"));
        wb.SaveAs(path);
    }

    private static void WriteValues(IXLWorksheet ws, StandardsMerge merge)
    {
        for (int c = 0; c < ValueHeaders.Length; c++) ws.Cell(1, c + 1).Value = ValueHeaders[c];
        int r = 2;
        foreach (var k in merge.Keys)
        {
            foreach (var cand in k.Candidates)
            {
                ws.Cell(r, 1).Value = "";
                ws.Cell(r, 2).Value = k.Key;
                ws.Cell(r, 3).Value = Display(cand.Value);
                ws.Cell(r, 4).Value = cand.Revision is null ? cand.Document : $"{cand.Document} rev {cand.Revision}";
                ws.Cell(r, 5).Value = cand.Source.Location;
                ws.Cell(r, 6).Value = cand.Source.Quote;
                ws.Cell(r, 7).Value = cand.Source.Confidence;
                ws.Cell(r, 8).Value = cand.Source.Note ?? "";
                ws.Cell(r, 9).Value = k.Needed is { RuleIds.Count: > 0 } nk ? string.Join(", ", nk.RuleIds) : "(not used by a rule yet)";
                ws.Cell(r, 10).Value = k.IsConflict ? "Documents disagree: approve one" : "";
                ws.Cell(r, 11).Value = cand.Value?.ToJsonString() ?? "null";
                ws.Cell(r, 12).Value = cand.Document + "|" + (cand.Revision ?? "");
                if (k.IsConflict) ws.Range(r, 2, r, 10).Style.Fill.BackgroundColor = XLColor.FromHtml("#FCE4D6");
                ws.Cell(r, 7).Style.Fill.BackgroundColor = cand.Source.Confidence switch
                {
                    "high" => XLColor.FromHtml("#E2F0D9"),
                    "low" => XLColor.FromHtml("#FCE4D6"),
                    _ => XLColor.FromHtml("#FFF2CC"),
                };
                r++;
            }
        }
        Finish(ws, r, ValueHeaders.Length, [(1, 11), (2, 30), (3, 40), (4, 18), (5, 40), (6, 60), (7, 11), (8, 40), (9, 26), (10, 18)], [3, 5, 6, 8, 9], approveCol: true);
        ws.Columns(11, 12).Hide();
    }

    private static void WriteSchemes(IXLWorksheet ws, StandardsMerge merge)
    {
        for (int c = 0; c < SchemeHeaders.Length; c++) ws.Cell(1, c + 1).Value = SchemeHeaders[c];
        var codes = merge.CodeListsView();
        int r = 2;
        foreach (var (doc, s) in merge.Schemes)
        {
            var scheme = merge.ToScheme(s);
            var targets = (s.Targets ?? []).Where(t => t.RegexKey.Length > 0).ToList();
            ws.Cell(r, 2).Value = s.Key;
            ws.Cell(r, 3).Value = s.Name;
            ws.Cell(r, 4).Value = string.Join(", ", s.AppliesTo ?? []);
            ws.Cell(r, 5).Value = scheme.ToTemplate();
            ws.Cell(r, 6).Value = string.Join("\n", scheme.Fields.Select(f => DescribeField(f, merge)));
            var tested = (s.Examples ?? []).Select(e =>
            {
                var d = scheme.Diagnose(e, codes);
                return d.Ok ? $"✓ {e}" : $"✗ {e}: {string.Join(" ", d.Problems)}{(d.SuggestedName is { } sug ? $" Suggested: {sug}" : "")}";
            }).ToList();
            ws.Cell(r, 7).Value = string.Join("\n", tested);
            if (tested.Any(t => t.StartsWith("✗"))) ws.Cell(r, 7).Style.Fill.BackgroundColor = XLColor.FromHtml("#FCE4D6");
            ws.Cell(r, 8).Value = string.Join(", ", targets.SelectMany(t => new[] { t.RegexKey, t.TemplateKey }).Where(k => !string.IsNullOrEmpty(k)));
            var rivals = merge.Schemes.Where(o => o.Scheme != s && (o.Scheme.Targets ?? []).Any(ot => targets.Any(t => t.RegexKey == ot.RegexKey)))
                                      .Select(o => $"{o.Scheme.Key} ({o.Doc.Document})").ToList();
            if (rivals.Count > 0)
            {
                ws.Cell(r, 8).Value += $"\nAlso filled by {string.Join(", ", rivals)}: approve only one.";
                ws.Cell(r, 8).Style.Fill.BackgroundColor = XLColor.FromHtml("#FCE4D6");
            }
            ws.Cell(r, 9).Value = doc.Revision is null ? doc.Document : $"{doc.Document} rev {doc.Revision}";
            ws.Cell(r, 10).Value = s.Location;
            ws.Cell(r, 11).Value = s.Quote;
            ws.Cell(r, 12).Value = s.Notes ?? "";
            ws.Cell(r, 13).Value = JsonSerializer.Serialize(scheme, Compact);
            ws.Cell(r, 14).Value = JsonSerializer.Serialize(targets, Compact);
            ws.Cell(r, 15).Value = doc.Document + "|" + (doc.Revision ?? "");
            ws.Cell(r, 16).Value = JsonSerializer.Serialize(merge.TablesFor(s).Select(t => new { t.Key, t.Title, t.Location, t.Codes }), Compact);
            r++;
        }
        Finish(ws, r, SchemeHeaders.Length, [(1, 11), (2, 16), (3, 26), (4, 22), (5, 40), (6, 60), (7, 70), (8, 26), (9, 18), (10, 30), (11, 50), (12, 40)], [4, 5, 6, 7, 10, 11, 12], approveCol: true);
        ws.Columns(13, 16).Hide();
    }

    private static string DescribeField(NamingField f, StandardsMerge merge)
    {
        string allowed;
        if (f.CodeListByValue is { Count: > 0 } map)
            allowed = $"code from the list for its {f.DependsOn} ({map.Count} lists)";
        else if (f.CodeLists is { Count: > 0 } lists)
            allowed = "code from " + string.Join(", ", lists.Select(l => merge.CodeTables.Values.FirstOrDefault(t => t.Key == l) is { } t ? $"{t.Title} ({t.Codes.Count})" : l));
        else if (f.Values is { Count: > 0 } v)
            allowed = "one of " + string.Join(", ", v.Take(12)) + (v.Count > 12 ? "…" : "");
        else allowed = f.Pattern is null ? "free text" : $"text matching {f.Pattern}";
        var sep = string.IsNullOrEmpty(f.Separator) ? "" : $"'{f.Separator}' then ";
        var opt = f.Optional ? $" (optional{(f.NotApplicable is { } na ? $"; '{na}' when not applicable" : "")})" : "";
        return $"{sep}{f.Name}: {allowed}{opt}";
    }

    private static void WriteCodes(IXLWorksheet ws, StandardsMerge merge)
    {
        string[] h = ["List key", "Title", "Found at", "Code", "Meaning"];
        for (int c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        int r = 2;
        var used = merge.Schemes.SelectMany(s => merge.TablesFor(s.Scheme)).Distinct().ToList();
        foreach (var t in used.Concat(merge.CodeTables.Values.Except(used)))
            foreach (var kv in t.Codes)
            {
                ws.Cell(r, 1).Value = t.Key; ws.Cell(r, 2).Value = t.Title; ws.Cell(r, 3).Value = t.Location;
                ws.Cell(r, 4).Value = kv.Key; ws.Cell(r, 5).Value = kv.Value;
                if (!used.Contains(t)) ws.Range(r, 1, r, 5).Style.Font.FontColor = XLColor.Gray;
                r++;
            }
        Finish(ws, r, h.Length, [(1, 16), (2, 30), (3, 26), (4, 12), (5, 60)], [5]);
    }

    private static void WriteGaps(IXLWorksheet ws, StandardsMerge merge)
    {
        string[] h = ["Profile key", "Needed by rules", "Why it was not found", "Document that may have it"];
        for (int c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        int r = 2;
        foreach (var g in merge.Gaps)
        {
            ws.Cell(r, 1).Value = g.Key;
            ws.Cell(r, 2).Value = g.RuleIds.Count > 0 ? string.Join(", ", g.RuleIds) : "";
            ws.Cell(r, 3).Value = g.Reason;
            ws.Cell(r, 4).Value = g.LikelyDocument ?? "";
            r++;
        }
        Finish(ws, r, h.Length, [(1, 30), (2, 30), (3, 70), (4, 40)], [2, 3, 4]);
    }

    private static void WriteHowTo(IXLWorksheet ws)
    {
        string[] lines =
        [
            "How to review what was read from the client's standards",
            "",
            "Values: each row is one value found in one document, with the exact quote and where it is.",
            "  - Decision: Approve to use it, Reject to ignore it. Leave blank to decide later.",
            "  - You can correct the Value column before approving; your edit is what gets saved.",
            "  - Orange rows: two documents disagree. Approve the one that governs (usually the higher-level or later document).",
            "  - Lists are written as JSON, e.g. [\"Ground Level\", \"Roof Level\"].",
            "Naming schemes: the structure of each naming convention. The tool builds the checking regex and the suggested-name",
            "  template from it. Examples from the document are tested against the scheme: a red cell means the document's own",
            "  example breaks its own rule, which is worth raising with the client.",
            "Code lists: the full code tables found (used by the schemes in black, others grey).",
            "Not found: values the rules need that no document gave. Send the named document, or type the value in the profile.",
            "",
            "Then run: bimcheck standards apply <this file> --profile <project-profile.json>",
            "Approved values are saved with their document, revision, location and quote, so every finding can cite its source.",
        ];
        for (int i = 0; i < lines.Length; i++) ws.Cell(i + 1, 1).Value = lines[i];
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Column(1).Width = 130;
    }

    private static void Finish(IXLWorksheet ws, int nextRow, int cols, (int Col, double Width)[] widths, int[] wrap, bool approveCol = false)
    {
        var range = ws.Range(1, 1, Math.Max(nextRow - 1, 2), cols);
        var table = range.CreateTable(ws.Name.Replace(" ", ""));
        table.Theme = XLTableTheme.TableStyleLight9;
        if (approveCol) ws.Range(2, 1, Math.Max(nextRow - 1, 2), 1).CreateDataValidation().List("\"Approve,Reject\"");
        foreach (var (c, w) in widths) ws.Column(c).Width = w;
        foreach (var c in wrap) ws.Column(c).Style.Alignment.WrapText = true;
        ws.Rows().Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);
    }

    private static string Display(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString(Compact) ?? "";

    // ---------------- Apply ----------------

    public sealed record ApplyResult(int ValuesSaved, int SchemesSaved, int CodeListsSaved, List<string> Conflicts, int Pending);

    public static ApplyResult Apply(string reviewPath, string profilePath)
    {
        var profile = File.Exists(profilePath) ? ProjectProfile.Load(profilePath) : new ProjectProfile(new JsonObject());
        using var wb = new XLWorkbook(reviewPath);
        int saved = 0, pending = 0, schemes = 0, lists = 0;
        var conflicts = new List<string>();

        // Values, grouped by key.
        var rows = wb.Worksheet("Values").RowsUsed().Skip(1).Select(row => new
        {
            Decision = row.Cell(1).GetString().Trim(),
            Key = row.Cell(2).GetString().Trim(),
            Shown = row.Cell(3).GetString(),
            Document = row.Cell(12).GetString().Split('|')[0],
            Revision = row.Cell(12).GetString().Split('|').ElementAtOrDefault(1),
            Location = row.Cell(5).GetString(),
            Quote = row.Cell(6).GetString(),
            Confidence = row.Cell(7).GetString(),
            Json = row.Cell(11).GetString(),
        }).Where(x => x.Key.Length > 0).ToList();

        foreach (var g in rows.GroupBy(x => x.Key))
        {
            var approved = g.Where(x => x.Decision.StartsWith("A", StringComparison.OrdinalIgnoreCase)).ToList();
            var values = approved.Select(x =>
            {
                var original = ParseOrString(x.Json);
                bool edited = x.Shown != Display(original);
                return (x, value: edited ? FromCell(x.Shown) : original, edited);
            }).ToList();
            var distinct = values.GroupBy(v => MergedKey.Normalize(v.value)).ToList();

            if (distinct.Count == 1)
            {
                var (x, value, edited) = values[0];
                profile.Set(g.Key, value?.DeepClone());
                profile.Sources[g.Key] = Source(x.Document, x.Revision, x.Location, x.Quote, x.Confidence, edited ? "approved (edited)" : "approved");
                profile.Conflicts.Remove(g.Key);
                saved++;
            }
            else if (distinct.Count > 1 || (approved.Count == 0 && g.Select(x => MergedKey.Normalize(ParseOrString(x.Json))).Distinct().Count() > 1
                                             && g.Any(x => x.Decision.Length == 0)))
            {
                // Two approved values that disagree, or an undecided disagreement: record it so the gap report shows it.
                var pool = approved.Count > 0 ? approved : g.Where(x => x.Decision.Length == 0).ToList();
                profile.Conflicts[g.Key] = new JsonArray(pool.Select(x => (JsonNode)new JsonObject
                {
                    ["value"] = ParseOrString(x.Json)?.DeepClone(),
                    ["document"] = x.Document,
                    ["revision"] = x.Revision,
                    ["location"] = x.Location,
                }).ToArray());
                conflicts.Add(g.Key);
            }
            else if (approved.Count == 0 && g.Any(x => x.Decision.Length == 0)) pending++;
        }

        // Naming schemes.
        if (wb.TryGetWorksheet("Naming schemes", out var sws))
        {
            var standards = new ProfileStandards(profile);
            var schemeRows = sws.RowsUsed().Skip(1).Where(r => r.Cell(2).GetString().Trim().Length > 0).Select(r => new
            {
                Row = r,
                Decision = r.Cell(1).GetString().Trim(),
                Key = r.Cell(2).GetString().Trim(),
                Doc = r.Cell(9).GetString(),
                Targets = JsonSerializer.Deserialize<List<SchemeTarget>>(r.Cell(14).GetString(), RuleSet.JsonOptions) ?? [],
            }).ToList();
            bool IsApproved(string d) => d.StartsWith("A", StringComparison.OrdinalIgnoreCase);

            // Two schemes filling the same key (e.g. the BEP's and the naming tool's object naming): both approved,
            // or neither decided, is a conflict for that key; nothing is written for it until one is chosen.
            var blocked = new HashSet<string>();
            foreach (var g in schemeRows.SelectMany(x => x.Targets.Select(t => (t.RegexKey, x))).GroupBy(t => t.RegexKey).Where(g => g.Count() > 1))
            {
                var approvedRivals = g.Where(t => IsApproved(t.x.Decision)).ToList();
                var undecided = g.Where(t => t.x.Decision.Length == 0).ToList();
                var pool = approvedRivals.Count > 1 ? approvedRivals : approvedRivals.Count == 0 && undecided.Count > 1 ? undecided : null;
                if (pool is null) continue;
                var keys = new[] { g.Key }.Concat(pool.SelectMany(t => t.x.Targets.Where(tt => tt.RegexKey == g.Key).Select(tt => tt.TemplateKey))).Where(k => !string.IsNullOrEmpty(k)).Distinct();
                foreach (var k in keys)
                {
                    profile.Conflicts[k!] = new JsonArray(pool.Select(t => (JsonNode)new JsonObject { ["scheme"] = t.x.Key, ["document"] = t.x.Doc }).ToArray());
                    conflicts.Add(k!);
                    blocked.Add(k!);
                }
            }

            foreach (var sr in schemeRows)
            {
                var row = sr.Row;
                if (!IsApproved(sr.Decision)) { if (sr.Decision.Length == 0) pending++; continue; }
                var key = sr.Key;
                var scheme = JsonSerializer.Deserialize<NamingScheme>(row.Cell(13).GetString(), RuleSet.JsonOptions)!;
                var targets = sr.Targets.Where(t => !blocked.Contains(t.RegexKey)).ToList();
                var docRev = row.Cell(15).GetString().Split('|');
                using (var tables = JsonDocument.Parse(row.Cell(16).GetString().Length > 0 ? row.Cell(16).GetString() : "[]"))
                    foreach (var t in tables.RootElement.EnumerateArray())
                    {
                        var codes = t.GetProperty("codes").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "");
                        standards.SetCodeList(t.GetProperty("key").GetString()!, t.GetProperty("title").GetString() ?? "", codes);
                        profile.Sources[$"codes.{t.GetProperty("key").GetString()}"] = Source(docRev[0], docRev.ElementAtOrDefault(1), t.GetProperty("location").GetString() ?? "", "", "high", "approved");
                        lists++;
                    }
                var src = Source(docRev[0], docRev.ElementAtOrDefault(1), row.Cell(10).GetString(), row.Cell(11).GetString(), "high", "approved");
                standards.SetScheme(key, scheme);
                profile.Sources[$"naming.schemes.{key}"] = src.DeepClone();
                foreach (var t in targets)
                {
                    standards.SetScheme(key, scheme, t.RegexKey, string.IsNullOrEmpty(t.TemplateKey) ? null : t.TemplateKey);
                    foreach (var k in new[] { t.RegexKey, t.TemplateKey }.Where(k => !string.IsNullOrEmpty(k)))
                    {
                        var s = (JsonObject)src.DeepClone();
                        s["note"] = $"generated from naming scheme '{key}'";
                        profile.Sources[k!] = s;
                        profile.Conflicts.Remove(k!);
                    }
                }
                schemes++;
            }
        }

        if (profile.Conflicts.Count == 0) profile.Root.Remove(ProjectProfile.ConflictsKey);
        profile.Save(profilePath);
        return new(saved, schemes, lists, conflicts, pending);
    }

    private static JsonObject Source(string document, string? revision, string location, string quote, string confidence, string status) => new()
    {
        ["document"] = document,
        ["revision"] = string.IsNullOrEmpty(revision) ? null : revision,
        ["location"] = location,
        ["quote"] = quote,
        ["confidence"] = confidence,
        ["status"] = status,
        ["date"] = DateTime.Today.ToString("yyyy-MM-dd"),
    };

    private static JsonNode? ParseOrString(string json)
    {
        try { return JsonNode.Parse(json); }
        catch (JsonException) { return JsonValue.Create(json); }
    }

    /// <summary>An edited cell: JSON when it looks like JSON (list, object, number, true/false), otherwise text.</summary>
    private static JsonNode? FromCell(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("[") || t.StartsWith("{") || t is "true" or "false" || double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            try { return JsonNode.Parse(t); } catch (JsonException) { }
        return JsonValue.Create(t);
    }
}
