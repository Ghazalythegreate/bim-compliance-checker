using System.Globalization;

namespace BimChecker.Core.Exports;

public sealed partial class ExportRow
{
    /// <summary>The kind of the findings in this row (<see cref="ExportFinding.Missing"/>...).</summary>
    public string Kind { get; set; } = "";
    /// <summary>Several findings that are one fact were joined in this row.</summary>
    public bool Joined { get; set; }
    /// <summary>The object in the fewest words, for a list of examples.</summary>
    public string Short { get; set; } = "";
}

public sealed partial class ExportReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>One object with what each export says about it.</summary>
    private sealed class Obj
    {
        public string Kind = "";
        public List<ExportFinding> Parts = [];
        public List<string> Exports = [];
        public List<double[]> Points = [];
        public string What = "", Short = "";
        public string? Handle;
        public bool Used;
    }

    /// <summary>
    /// The findings as the reviewer reads them: one row per fact. An object that the NWC and the IFC both show wrong is said
    /// once; a changed pipe, the deleted structure it still ends at in the exports and the deleted pipe behind it are one
    /// row; objects that differ at the same point are one row. Each row says what is different with the real values, why,
    /// and what to do.
    /// </summary>
    public List<ExportRow> Rows()
    {
        var rows = new List<ExportRow>();
        bool older = Findings.Any(f => f.Kind == ExportFinding.Older);
        var objects = Findings.Where(f => f.Kind is ExportFinding.Moved or ExportFinding.Extra or ExportFinding.Missing or ExportFinding.Surface || (f.Kind == ExportFinding.Data && f.Handle is not null))
            .GroupBy(f => f.Kind + "|" + (f.Handle ?? f.What), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var parts = g.OrderBy(f => f.Export == ExportFile.Nwc ? 0 : 1).ToList();
                var best = parts.OrderBy(f => f.Short.StartsWith("3D shape", StringComparison.Ordinal) ? 1 : 0).ThenBy(f => -f.What.Length).First();
                return new Obj
                {
                    Kind = parts[0].Kind, Parts = parts, Exports = parts.Select(f => f.Export).Distinct().ToList(), Handle = parts[0].Handle,
                    Points = parts.SelectMany(f => f.Points).ToList(), What = best.What.Split([": "], 2, StringSplitOptions.None)[0], Short = best.Short.Length > 0 ? best.Short : best.What,
                };
            }).ToList();

        // 1. Findings that belong together: around every changed object, whatever else differs or is extra at the same point.
        foreach (var start in objects.Where(o => o.Kind == ExportFinding.Moved).ToList())
        {
            if (start.Used) continue;
            var members = new List<Obj> { start };
            for (int i = 0; i < members.Count && members.Count <= 8; i++)
                foreach (var o in objects)
                    if (!o.Used && !members.Contains(o) && o.Kind is ExportFinding.Moved or ExportFinding.Extra && o.Kind is not null && Touch(members[i], o) && members.Count <= 8) members.Add(o);
            if (members.Count == 1 || members.Count > 8) continue;
            foreach (var m in members) m.Used = true;
            rows.Add(JoinedRow(members, older));
        }

        // 2. Changed objects on their own.
        foreach (var o in objects.Where(o => !o.Used && o.Kind == ExportFinding.Moved))
        {
            o.Used = true;
            string files = The(o.Exports);
            rows.Add(Row(o, "Not the same as the model", $"{Cap(o.What)} is not the same in {files} as in the model: {Diffs(o)}.{Elsewhere(o)} {Why(older, o.Exports)} If the model is right, export {files} again from it."));
        }

        // 3. Missing from an export.
        foreach (var o in objects.Where(o => !o.Used && o.Kind == ExportFinding.Missing))
        {
            o.Used = true;
            string text = $"{Cap(o.What)} is in the model but not in {The(o.Exports)}.{Others(o, "holds it")}";
            var hidden = o.Parts[0].Text.IndexOf(" It is not shown", StringComparison.Ordinal);
            text += hidden >= 0 ? o.Parts[0].Text.Substring(hidden) + " Show it and export again." : " Either it was added to the model after the export was made, or it was left out when exporting. Export again and check that it is there.";
            rows.Add(Row(o, "Missing from the export", text));
        }

        // 4. In an export, not in the model. Shapes the export gives no name are said together, per layer.
        var extras = objects.Where(o => !o.Used && o.Kind == ExportFinding.Extra).ToList();
        foreach (var g in extras.Where(o => o.Short.StartsWith("3D shape", StringComparison.Ordinal)).GroupBy(o => (o.Parts[0].Layer ?? "") + "|" + string.Join("+", o.Exports)).Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            foreach (var o in list) o.Used = true;
            string files = The(list[0].Exports);
            string layer = string.IsNullOrWhiteSpace(list[0].Parts[0].Layer) ? "" : " on layer " + list[0].Parts[0].Layer;
            rows.Add(new ExportRow
            {
                Kind = ExportFinding.Extra, Joined = true, SeenIn = Seen(list[0].Exports), Result = "Not in the model", Layer = list[0].Parts[0].Layer ?? "",
                Short = $"{list.Count} 3D shapes{layer}",
                Handles = list.Where(o => o.Handle is not null).Select(o => o.Handle!).ToList(),
                InExport = string.Join("\n", list.Select(o => (o.Handle ?? "shape") + ": " + (o.Parts[0].ExportBox ?? ""))),
                Text = $"{list.Count} 3D shapes{layer} are in {files} but not in the model (ids {string.Join(", ", list.Select(o => o.Handle))}).{Others(list[0], "does not hold them")} {files.Substring(0, 1).ToUpperInvariant() + files.Substring(1)} {(list[0].Exports.Count == 1 ? "gives" : "give")} them no name, so we cannot say what they are: " +
                       $"look at them in the export by their ids. No object with these ids is in the model. If they should not be submitted, export {files} again from the current model.",
            });
        }
        foreach (var o in extras.Where(o => !o.Used))
        {
            o.Used = true;
            string files = The(o.Exports);
            bool unnamed = o.Short.StartsWith("3D shape", StringComparison.Ordinal);
            rows.Add(Row(o, "Not in the model", $"{Cap(o.What)} is in {files} but not in the model.{Others(o, "does not hold it")} " +
                (unnamed ? "The export gives it no name, so we cannot say what it is: look at it in the export by its id. " : "") +
                $"{(older ? "The model was saved after the export was made, so it was most likely deleted from the model after the export." : "It was most likely deleted from the model after the export was made.")} Export {files} again from the current model."));
        }

        // 4b. Data fields that are not the same.
        foreach (var o in objects.Where(o => !o.Used && o.Kind == ExportFinding.Data))
        {
            o.Used = true;
            string files = The(o.Exports);
            rows.Add(Row(o, "Data not the same as the model", $"{Cap(o.What)} does not carry the same data in {files} as in the model: {Diffs(o)}.{Elsewhere(o)} " +
                $"Others search and classify the object by these fields. If the model is right, export {files} again from it."));
        }

        // 5. A surface in the export of a network model.
        foreach (var o in objects.Where(o => !o.Used && o.Kind == ExportFinding.Surface))
        {
            o.Used = true;
            rows.Add(Row(o, "Surface", $"{Cap(o.What)} is in {The(o.Exports)}. A network model is submitted without surfaces: remove it from the model and export again."));
        }

        // 6. What is about a whole file.
        foreach (var kind in new[] { ExportFinding.Shifted, ExportFinding.Data, ExportFinding.NoFile, ExportFinding.Version, ExportFinding.Older, ExportFinding.Unread })
            foreach (var f in Findings.Where(f => f.Kind == kind && (kind != ExportFinding.Data || f.Handle is null)))
                rows.Add(new ExportRow
                {
                    Kind = kind, SeenIn = f.Export, Text = f.Text, Short = f.What,
                    Result = kind switch { ExportFinding.Shifted => "Not the same as the model", ExportFinding.Older => "Older than the model (a hint)", ExportFinding.Version => "IFC version", ExportFinding.NoFile => "No file", ExportFinding.Data => "Data not exported", _ => kind },
                });
        return rows;
    }

    /// <summary>
    /// The rows as plain lines for a summary. Many objects of one kind (more than three missing, or extra) are one line
    /// with a count and three examples; the Excel sheet lists each.
    /// </summary>
    public List<string> Lines()
    {
        var lines = new List<string>();
        var rows = Rows();
        var many = rows.Where(r => !r.Joined && r.Handles.Count > 0 && r.Kind is ExportFinding.Missing or ExportFinding.Extra or ExportFinding.Surface or ExportFinding.Data)
            .GroupBy(r => r.Kind + "|" + r.SeenIn).Where(g => g.Count() > 3).ToDictionary(g => g.Key, g => g.ToList());
        var said = new HashSet<string>();
        foreach (var r in rows)
        {
            string key = r.Kind + "|" + r.SeenIn;
            if (r.Joined || !many.TryGetValue(key, out var list)) { lines.Add(r.Text); continue; }
            if (!said.Add(key)) continue;
            int n = list.Count;
            string files = "the " + r.SeenIn.Replace(" and ", " and the ");
            string examples = string.Join("; ", list.Take(3).Select(x => x.Short)) + $"; and {n - 3} more";
            lines.Add(r.Kind switch
            {
                ExportFinding.Missing => $"{n} objects of the model are not in {files}: {examples}. Either they were added to the model after the export was made, or they were left out when exporting (a layer that is off or frozen is not exported). Export again and check that they are there. The Excel sheet 'Exports' lists each one.",
                ExportFinding.Extra => $"{n} objects are in {files} but not in the model: {examples}. They were most likely deleted from the model after the export was made. Export {files} again from the current model. The Excel sheet 'Exports' lists each one.",
                ExportFinding.Data => $"{n} objects do not carry the same data in {files} as in the model, e.g. {list[0].Text.Split(new[] { " Others search" }, 2, StringSplitOptions.None)[0]} The others: {string.Join("; ", list.Skip(1).Take(3).Select(x => x.Short))}{(n > 4 ? $"; and {n - 4} more" : "")}. If the model is right, export {files} again from it. The Excel sheet 'Exports' lists each one.",
                _ => $"{n} surfaces are in {files}: {examples}. A network model is submitted without surfaces: remove them from the model and export again.",
            });
        }
        return lines;
    }

    private ExportRow JoinedRow(List<Obj> members, bool older)
    {
        var moved = members.Where(o => o.Kind == ExportFinding.Moved).ToList();
        var extra = members.Where(o => o.Kind == ExportFinding.Extra).ToList();
        var exports = members.SelectMany(o => o.Exports).Distinct().OrderBy(x => x == ExportFile.Nwc ? 0 : 1).ToList();
        string files = The(exports);
        string text;
        if (moved.Count == 1)
            text = $"{Cap(moved[0].What)} is not the same in {The(moved[0].Exports)} as in the model: {Diffs(moved[0])}.{Elsewhere(moved[0])}";
        else
        {
            var p = moved[0].Points.FirstOrDefault(q => moved.Skip(1).All(o => o.Points.Any(r => Near(q, r)))) ?? moved[0].Points[0];
            text = $"{moved.Count} objects that meet at one point (E {p[0].ToString("0.00", Inv)}, N {p[1].ToString("0.00", Inv)}) are not the same in {files} as in the model. " +
                   string.Join(" ", moved.Select((o, i) => $"({i + 1}) {Cap(o.Short)}: {Diffs(o)}.{Elsewhere(o)}")) + $" This is one change at one point, said once.";
        }
        if (extra.Count > 0)
        {
            string list = string.Join(" and ", extra.Select(o => o.Short));
            string where = The(extra.SelectMany(o => o.Exports).Distinct().OrderBy(x => x == ExportFile.Nwc ? 0 : 1).ToList());
            text += $" At the same place {where} still {(where.Contains(" and ") ? "hold" : "holds")} {list}, which {(extra.Count == 1 ? "is" : "are")} not in the model any more." +
                    " So this part of the network was changed in the model after the export was made.";
        }
        else text += " " + Why(older, exports);
        text += $" If the model is right, export {files} again from it.";
        static string Lines(IEnumerable<(string Name, string? Value)> v) => string.Join("\n", v.Where(x => !string.IsNullOrEmpty(x.Value)).Select(x => x.Name + ": " + x.Value));
        return new ExportRow
        {
            Kind = ExportFinding.Moved, Joined = true, SeenIn = Seen(exports), Result = extra.Count > 0 ? "Not the same as the model; objects no longer in the model" : "Not the same as the model",
            Text = text, Short = moved[0].Short, Handles = members.Where(o => o.Handle is not null).Select(o => o.Handle!).ToList(),
            Layer = string.Join(", ", members.Select(o => o.Parts[0].Layer).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct()),
            InModel = Lines(moved.Select(o => (o.Short, o.Parts[0].ModelBox))),
            InExport = Lines(members.Select(o => (o.Short, (string?)ExportValues(o)))),
        };
    }

    private static ExportRow Row(Obj o, string result, string text) => new()
    {
        Kind = o.Kind, SeenIn = Seen(o.Exports), Result = result, Text = text, Short = o.Short, Handles = o.Handle is null ? [] : [o.Handle], Layer = o.Parts[0].Layer ?? "",
        InModel = o.Parts.Select(p => p.ModelBox).FirstOrDefault(b => !string.IsNullOrEmpty(b)) ?? "", InExport = ExportValues(o),
    };

    /// <summary>What the exports hold: once when they say the same, else one line per export.</summary>
    private static string ExportValues(Obj o)
    {
        var v = o.Parts.Where(p => !string.IsNullOrEmpty(p.ExportBox)).Select(p => (p.Export, Box: p.ExportBox!)).ToList();
        if (v.Count == 0) return "";
        if (v.Count == 1) return o.Exports.Count > 1 ? v[0].Export + ": " + v[0].Box : v[0].Box;
        // The NWC carries more values than can be measured on an IFC body; when the IFC's are all among them, the NWC's line says it all.
        var first = v[0].Box.Split([" | ", "; "], StringSplitOptions.None);
        return v.Skip(1).All(x => x.Box.Split([" | ", "; "], StringSplitOptions.None).All(first.Contains)) ? v[0].Box : string.Join(" | ", v.Select(x => x.Export + ": " + x.Box));
    }

    /// <summary>The differences of one object; what the NWC and the IFC both say is said once.</summary>
    private static string Diffs(Obj o)
    {
        var order = new List<string>();
        var who = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var f in o.Parts)
            foreach (var d in f.Diffs)
            {
                string key = d.Text.Replace("the " + f.Export, "\u0001").Replace("; " + f.Export + " E ", "; \u0002 E ");
                if (!who.TryGetValue(key, out var list)) { who[key] = list = []; order.Add(key); }
                if (!list.Contains(f.Export)) list.Add(f.Export);
            }
        return string.Join("; ", order.Select(k => k.Replace("\u0001", The(who[k])).Replace("\u0002", Seen(who[k]))));
    }

    /// <summary>For a point that differs in one export only: what the other export says, or that it is not compared there.</summary>
    private string Elsewhere(Obj o)
    {
        var s = "";
        foreach (var other in Compared.Where(k => o.Handle is not null && ComparedOn.TryGetValue(k, out var on) && on.ContainsKey(o.Handle)))
        {
            var mine = o.Parts.Where(p => p.Export == other).SelectMany(p => p.Diffs).Select(d => d.Label).ToHashSet();
            var labels = o.Parts.Where(p => p.Export != other).SelectMany(p => p.Diffs).Select(d => d.Label).Distinct().Where(l => !mine.Contains(l)).ToList();
            if (labels.Count == 0) continue;
            var on = ComparedOn[other][o.Handle!];
            var same = labels.Where(on.Contains).Select(Noun).ToList();
            var not = labels.Where(l => !on.Contains(l)).Select(Noun).ToList();
            if (same.Count > 0) s += $" In the {other} the {string.Join(" and the ", same)} {(same.Count == 1 && !same[0].EndsWith("s", StringComparison.Ordinal) ? "is" : "are")} as in the model.";
            if (not.Count > 0) s += $" The {string.Join(" and the ", not)} cannot be compared in the {other}: {(other == ExportFile.Ifc ? "an IFC holds the shape of the object, not this value" : "the NWC does not carry it")}.";
        }
        return s;
    }

    /// <summary>For an object that only one export misses or adds: what the other compared export does.</summary>
    private string Others(Obj o, string does)
    {
        var rest = Compared.Where(k => !o.Exports.Contains(k)).ToList();
        return rest.Count == 0 ? "" : $" The {string.Join(" and the ", rest)} {does}.";
    }

    private static string Noun(string label) => label switch { "both ends" => "position of its ends", "levels" => "levels of its ends", _ => label };

    private static string Why(bool older, List<string> exports) =>
        older ? "The model was saved after the export was made, so the export most likely shows the model before this change."
              : $"So {The(exports)} {(exports.Count == 1 ? "does" : "do")} not show this as the model has it now.";

    private static bool Touch(Obj a, Obj b) => a.Points.Any(p => b.Points.Any(q => Near(p, q)));
    private static bool Near(double[] p, double[] q) => Math.Abs(p[0] - q[0]) < 0.5 && Math.Abs(p[1] - q[1]) < 0.5;
    private static string The(List<string> exports) => "the " + string.Join(" and the ", exports.OrderBy(x => x == ExportFile.Nwc ? 0 : 1));
    private static string Seen(List<string> exports) => string.Join(" and ", exports.OrderBy(x => x == ExportFile.Nwc ? 0 : 1));
    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
}
