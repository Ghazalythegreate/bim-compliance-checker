using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Engine;
using BimChecker.Core.Fixes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;

namespace BimChecker.Core.Review;

/// <summary>
/// The sheet "Fixes to apply": every finding a tool can solve, one row per value, for the modeler to check and tick.
/// The add-in "BIM Fix" reads it back. Civil 3D models only.
/// </summary>
public static class FixSheet
{
    public static FixRules RulesOf(ProjectProfile profile, ModelSnapshot model)
    {
        var r = new FixRules { Model = model.FileName };
        if (profile.HasValue("$profile.naming.c3dObject")) r.NamePattern = profile.ResolveString("$profile.naming.c3dObject");
        if (profile.Get("$profile.naming.civil3d") is JsonObject c)
        {
            if (c["source"]?.ToString() is { Length: > 0 } s) r.NameSource = s;
            foreach (var kv in c["typesByKind"] as JsonObject ?? []) r.Types[kv.Key] = (kv.Value as JsonArray ?? []).Select(x => x!.ToString()).ToList();
        }
        void Codes(string list, List<string> into)
        {
            if ((profile.Get("$profile.codes") as JsonObject)?[list]?["codes"] is JsonObject codes) into.AddRange(codes.Select(k => k.Key));
        }
        Codes("disciplineDesignator", r.Disciplines);
        Codes("status", r.Statuses);
        foreach (var l in profile.Get("$profile.naming.layerList") as JsonArray ?? []) r.Layers.Add(l!.ToString());
        foreach (var kv in profile.Get("$profile.uniclass.loinCodes") as JsonObject ?? []) r.Codes[kv.Key] = kv.Value?.ToString() ?? "";
        return r;
    }

    /// <summary>The visible sheet and the hidden one with the rules; empty when there is nothing to apply.</summary>
    public static List<XlsxSheet> Of(string title, IEnumerable<CheckReport> reports)
    {
        var all = reports.Where(r => r.Model.Platform.Equals("civil3D", StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.Select(r => r.FixRules).FirstOrDefault(x => x is not null) is not { } rules) return [];
        var x = new XlsxSheet
        {
            Name = FixWorkbook.SheetName, Title = title + ": fixes to apply",
            Columns = [("No", 6), ("What", 13), ("Object", 15), ("Name", 32), ("Network", 26), ("Field", 25), ("Value now", 34), ("New value", 38), ("Apply?", 9), ("Why", 60), ("To check or fill in", 60), ("Id in Civil 3D", 13)],
            Editable = [7, 8], YesNo = 8,
        };
        x.Notes.Add("For the modeler: check the new value, correct it if needed, and choose Yes under 'Apply?'. Then open the model in Civil 3D, type BIMFIX and pick this Excel.");
        x.Notes.Add("Only rows with Yes are changed. Yellow: check it, or fill in the new value. Tip: filter the column 'Field' or 'New value', then fill Yes down.");

        var rows = new List<(int Order, object?[] Cells, bool Mark)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(int order, string what, string kind, string? name, string network, string field, string now, bool absent, string? to, string why, string? ask, string? id)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(what + "|" + id + "|" + field)) return;
            rows.Add((order, [0, what, kind, name, network, field, absent ? FixWorkbook.Absent : now.Length == 0 ? FixWorkbook.Empty : now, to ?? "", "", why, ask ?? (to is null ? "Fill in the new value." : ""), id], ask is not null || to is null));
        }
        foreach (var report in all)
        {
            var network = report.Model.Elements.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First().Get("NetworkName") ?? "");
            foreach (var r in report.Results.Where(r => r.Status is ResultStatus.Fail or ResultStatus.Review))
                foreach (var f in r.Findings)
                {
                    var kind = Regex.Replace(f.Category ?? "", "(?<=[a-z])(?=[A-Z])", " ");
                    var net = f.ElementId is not null && network.TryGetValue(f.ElementId, out var n) ? n : "";
                    if (r.Rule.Id.EndsWith("1.7.5-NAME", StringComparison.OrdinalIgnoreCase))
                    {
                        // A surface to remove before submission is not renamed.
                        if (f.Suggested is null && f.Action?.StartsWith("Remove", StringComparison.Ordinal) == true) continue;
                        Add(0, FixKinds.Name, kind, f.ElementName, "", "Name", f.Found ?? f.ElementName ?? "", false, f.Suggested, f.Problem, f.Confirm ?? (f.ForReview ? "Accept the name as it is, or change it?" : null), f.ElementId);
                    }
                    else if (f.Fixes is not null)
                        foreach (var c in f.Fixes)
                        {
                            bool layer = c.Field == "Layer name";
                            var what = layer ? FixKinds.Layer : FixKinds.OfField(c.Field);
                            int order = layer ? 1 : what == FixKinds.Uniclass ? 2 : what == FixKinds.Ifc ? 3 : what == FixKinds.Cobie ? 4 : 5;
                            var why = layer || f.ForReview ? f.Problem : c.Absent ? "The object does not have this field." : c.Now.Length == 0 ? "The field is empty." : "Still a placeholder.";
                            Add(order, what, layer ? "Layer" : kind, f.ElementName, net, c.Field, c.Now, c.Absent, c.To, why, c.Ask, f.ElementId);
                        }
                }
        }
        if (rows.Count == 0) return [];
        foreach (var (_, cells, mark) in rows.OrderBy(r => r.Order))
        {
            cells[0] = x.Rows.Count + 1;
            x.Add(cells);
            if (mark) x.Mark(cells[7] is "" ? 7 : 10);
        }
        var data = new XlsxSheet { Name = FixWorkbook.DataSheet, Title = "", Columns = [("Key", 20), ("Value", 60)], Hidden = true };
        foreach (var (k, v) in rules.Lines()) data.Add(k, v);
        return [x, data];
    }
}
