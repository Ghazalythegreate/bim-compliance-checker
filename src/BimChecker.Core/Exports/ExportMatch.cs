using System.Globalization;

namespace BimChecker.Core.Exports;

public sealed class ExportOptions
{
    /// <summary>How far an exported shape may differ from the model before it counts as moved, in metres.</summary>
    public double ToleranceM { get; set; } = 0.05;
    /// <summary>The IFC version the project asks for ("IFC4X3"); null = not checked.</summary>
    public string? IfcSchema { get; set; }
    /// <summary>Where the project says so, for the finding ("BIM Execution Plan, Table 4").</summary>
    public string? IfcSchemaSource { get; set; }
}

/// <summary>One difference between the model and an export.</summary>
public sealed class ExportFinding
{
    public const string Missing = "missing", Extra = "extra", NotModel = "not-model", Flat = "2d", Surface = "surface", Moved = "moved",
        Shifted = "shifted", Older = "older", Version = "version", NoFile = "no-file", Unread = "unread";

    /// <summary>"IFC" or "NWC".</summary>
    public string Export { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>The finding for this one object, as a sentence.</summary>
    public string Text { get; set; } = "";
    /// <summary>The object in a few words, for a list of examples: "pipe CO-85 on layer C-STRM-PIPE (id 53015BF)".</summary>
    public string What { get; set; } = "";
    public string? Handle { get; set; }
    public string? Layer { get; set; }
    /// <summary>Where it is, [x, y] in metres, for the picture.</summary>
    public double[]? At { get; set; }
    public string? ModelBox { get; set; }
    public string? ExportBox { get; set; }
}

/// <summary>The comparison of one model with its exports.</summary>
public sealed class ExportReport
{
    public List<ExportFinding> Findings { get; set; } = [];
    /// <summary>What could not be compared, and how the comparison was made. Not findings.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>Physical objects of the model that an export should hold.</summary>
    public int ModelObjects { get; set; }
    /// <summary>Per export: how many of them were found in it, and how many of those were compared by position.</summary>
    public Dictionary<string, int> Found { get; set; } = [];
    public Dictionary<string, int> Placed { get; set; } = [];
    public List<string> Compared { get; set; } = [];

    /// <summary>The findings as lines for a summary: one per export and kind, with a count and up to three examples.</summary>
    public List<string> Lines()
    {
        var lines = new List<string>();
        foreach (var g in Findings.GroupBy(f => (f.Export, f.Kind)))
        {
            var list = g.ToList();
            if (list.Count == 1 || g.Key.Kind is ExportFinding.Older or ExportFinding.Version or ExportFinding.NoFile or ExportFinding.Shifted or ExportFinding.Unread)
            {
                lines.AddRange(list.Select(f => f.Text));
                continue;
            }
            int n = list.Count;
            string examples = string.Join("; ", list.Take(3).Select(f => f.What)) + (n > 3 ? $"; and {n - 3} more" : "");
            lines.Add(g.Key.Kind switch
            {
                ExportFinding.Missing => $"{g.Key.Export}: {n} objects of the model are not in the export: {examples}.{HiddenNote(list)}",
                ExportFinding.Extra => $"{g.Key.Export}: {n} objects in the export are not in the model: {examples}.",
                ExportFinding.NotModel => $"{g.Key.Export}: {n} objects in the export are not part of the 3D model and should not be exported: {examples}.",
                ExportFinding.Flat => $"{g.Key.Export}: {n} 2D objects are in the export: {examples}.",
                ExportFinding.Surface => $"{g.Key.Export}: {n} surfaces are in the export: {examples}. A network model is submitted without surfaces.",
                ExportFinding.Moved => $"{g.Key.Export}: {n} objects are not in the same place or not the same size as in the model: {examples}.",
                _ => string.Join(" ", list.Select(f => f.Text)),
            });
        }
        return lines;
    }

    private static string HiddenNote(List<ExportFinding> list)
    {
        int hidden = list.Count(f => f.Text.Contains("not shown"));
        return hidden == 0 ? "" : hidden == list.Count ? " They are not shown in the model (layer off or frozen, or hidden), and the export takes only what is shown." : $" {hidden} of them are not shown in the model (layer off or frozen, or hidden).";
    }
}

/// <summary>
/// Compares a model's objects with its NWC and IFC exports: nothing missing, nothing extra, nothing that should not be
/// exported, and (IFC) everything in the same place and of the same size. Objects are matched by their Civil 3D handle;
/// an IFC without handles is matched by position and size. No AI, no Autodesk API.
/// </summary>
public static class ExportMatch
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="modelSaved">When the model was last saved, on the same clock as the IFC's own date (local time).</param>
    /// <param name="ifc">The IFC as read, or null when there is none.</param>
    /// <param name="nwc">The NWC as read, or null when there is none.</param>
    public static ExportReport Compare(IReadOnlyList<ModelObject> objects, DateTime? modelSaved, ExportFile? ifc, ExportFile? nwc, ExportOptions? options = null)
    {
        options ??= new ExportOptions();
        var report = new ExportReport();
        var byHandle = new Dictionary<string, ModelObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in objects) byHandle[o.Handle] = o;
        bool network = objects.Any(ModelObjects.IsNetworkPart);
        var expected = objects.Where(o => ModelObjects.KindOf(o) == ModelObjectKind.Physical).ToList();
        report.ModelObjects = expected.Count;

        if (ifc is null && nwc is null) { report.Notes.Add("No NWC or IFC with this file name was found in the folder, so the exports were not compared."); return report; }
        foreach (var (file, kind) in new[] { (ifc, ExportFile.Ifc), (nwc, ExportFile.Nwc) })
        {
            if (file is null)
            {
                report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.NoFile, What = "no file", Text = $"{kind}: no {kind} export with this file name was found in the folder." });
                continue;
            }
            if (file.Error is not null)
            {
                report.Notes.Add($"{kind} ({Path.GetFileName(file.Path)}): not compared. {file.Error}");
                continue;
            }
            report.Compared.Add(kind);
            foreach (var n in file.Notes) report.Notes.Add($"{kind}: {n}");
            FileLevel(report, file, kind, modelSaved, options);
            if (file.HasHandles) ByHandle(report, file, kind, expected, byHandle, network, options);
            else ByPosition(report, file, kind, expected, network, options);
        }
        return report;
    }

    private static void FileLevel(ExportReport report, ExportFile file, string kind, DateTime? modelSaved, ExportOptions options)
    {
        if (kind == ExportFile.Ifc && options.IfcSchema is { Length: > 0 } want && file.Schema is { Length: > 0 } have && !SameSchema(want, have))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Version, What = have,
                Text = $"IFC: the file is {Pretty(have)}, and the project asks for {Pretty(want)}{(options.IfcSchemaSource is { Length: > 0 } s ? " (" + s + ")" : "")}. Export it again as {Pretty(want)}.",
            });
        if (modelSaved is { } saved && file.MadeAt is { } made && made < saved.AddMinutes(-5))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Older, What = "older than the model",
                Text = $"{kind}: the export was made on {made:d MMM yyyy HH:mm}, before the model was last saved ({saved:d MMM yyyy HH:mm}). Differences listed here may be changes made after the export: export again from the final model.",
            });
    }

    private static bool SameSchema(string want, string have)
    {
        static string N(string s) => s.ToUpperInvariant().Replace(" ", "").Replace(".", "").Replace("_", "").Replace("X", "");
        var w = N(want);
        var h = N(have);
        // "IFC4X3" also covers "IFC4X3_ADD2"; "IFC4" does not cover "IFC4X3".
        return h == w || (w.Length > 4 && h.StartsWith(w, StringComparison.Ordinal));
    }

    /// <summary>"IFC2X3" reads better as "IFC 2x3".</summary>
    private static string Pretty(string schema)
    {
        var s = schema.ToUpperInvariant().Replace(" ", "");
        if (!s.StartsWith("IFC", StringComparison.Ordinal)) return schema;
        var rest = s.Substring(3).Replace("_", " ").Replace("X", "x");
        if (rest.StartsWith("4x3", StringComparison.Ordinal)) rest = "4.3" + rest.Substring(3);
        return "IFC " + rest.Trim();
    }

    // ---------------- by handle ----------------

    private static void ByHandle(ExportReport report, ExportFile file, string kind, List<ModelObject> expected, Dictionary<string, ModelObject> byHandle, bool network, ExportOptions options)
    {
        var inExport = new Dictionary<string, ExportObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in file.Objects) if (e.Handle is not null) inExport[e.Handle] = e;

        int found = 0, placed = 0;
        var moved = new List<(ModelObject M, ExportObject E, double[] Shift, double By)>();
        foreach (var m in expected)
        {
            if (!inExport.TryGetValue(m.Handle, out var e))
            {
                report.Findings.Add(MissingOf(kind, m));
                continue;
            }
            found++;
            if (!e.ExactBox || e.Min is null || e.Max is null || m.Min is null || m.Max is null) continue;
            placed++;
            double by = Deviation(m, e, options.ToleranceM, out var shift);
            if (by > 0) moved.Add((m, e, shift, by));
        }
        report.Found[kind] = found;
        report.Placed[kind] = placed;

        // Everything off by the same amount is one finding (wrong origin or units), not one per object.
        if (moved.Count >= 3 && moved.Count >= placed * 0.8 && SameShift(moved.Select(x => x.Shift).ToList(), options.ToleranceM, out var common))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Shifted, What = "whole export shifted",
                Text = $"{kind}: the whole export sits {Vector(common)} away from the model ({moved.Count} of {placed} objects compared). Check the coordinates and units of the export.",
            });
        else
            foreach (var (m, e, _, by) in moved)
                report.Findings.Add(new ExportFinding
                {
                    Export = kind, Kind = ExportFinding.Moved, Handle = m.Handle, Layer = m.Layer, At = Centre(m.Min!, m.Max!),
                    What = $"{ModelObjects.Describe(m)}, different by {Metres(by)}",
                    Text = $"{kind}: {ModelObjects.Describe(m)} is not in the same place or not the same size as in the model: its exported shape differs by {Metres(by)}.",
                    ModelBox = BoxText(m.Min!, m.Max!), ExportBox = BoxText(e.Min!, e.Max!),
                });

        foreach (var e in file.Objects)
        {
            if (e.Handle is null) continue;
            if (!byHandle.TryGetValue(e.Handle, out var m))
            {
                var extra = ExtraOf(kind, e, null);
                if (e.Flat) { extra.Kind = ExportFinding.Flat; extra.Text = $"{kind}: {extra.What} is a 2D object in the export, and it is not in the model. Hide or remove 2D work before exporting."; }
                report.Findings.Add(extra);
                continue;
            }
            Unwanted(report, kind, e, m, network);
        }
    }

    private static void Unwanted(ExportReport report, string kind, ExportObject e, ModelObject m, bool network)
    {
        var k = ModelObjects.KindOf(m);
        var at = e.Min is not null && e.Max is not null ? Centre(e.Min, e.Max) : m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null;
        var what = ModelObjects.Describe(m);
        if (k == ModelObjectKind.Surface && network)
            report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.Surface, Handle = m.Handle, Layer = m.Layer, At = at, What = what, Text = $"{kind}: {what} is in the export. A network model is submitted without surfaces: remove it and export again." });
        else if (k == ModelObjectKind.Flat)
            report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.Flat, Handle = m.Handle, Layer = m.Layer, At = at, What = what, Text = $"{kind}: {what} is a 2D object and is in the export. Hide or remove 2D work before exporting." });
        else if (k == ModelObjectKind.NotModel)
            report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.NotModel, Handle = m.Handle, Layer = m.Layer, At = at, What = what, Text = $"{kind}: {what} is in the export, but it is not part of the 3D model. Hide it before exporting." });
    }

    private static ExportFinding MissingOf(string kind, ModelObject m) => new()
    {
        Export = kind, Kind = ExportFinding.Missing, Handle = m.Handle, Layer = m.Layer, At = m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null,
        What = ModelObjects.Describe(m), ModelBox = m.Min is not null && m.Max is not null ? BoxText(m.Min, m.Max) : null,
        Text = $"{kind}: {ModelObjects.Describe(m)} is in the model but not in the export." + (m.Hidden ? $" It is not shown in the model ({m.HiddenWhy ?? "hidden"}), and the export takes only what is shown." : ""),
    };

    private static ExportFinding ExtraOf(string kind, ExportObject e, string? matchedHow)
    {
        var what = Describe(e);
        return new ExportFinding
        {
            Export = kind, Kind = ExportFinding.Extra, Handle = e.Handle, Layer = e.Layer, At = e.Min is not null && e.Max is not null ? Centre(e.Min, e.Max) : null,
            What = what, ExportBox = e.Min is not null && e.Max is not null ? BoxText(e.Min, e.Max) : null,
            Text = $"{kind}: {what} is in the export but not in the model{matchedHow}.",
        };
    }

    /// <summary>"pipe (id 53015BF)", "object on layer C-STRM-PIPE, 4.4 x 8.6 x 1.4 m at E 246259.93, N 2715049.99 (id 53015BF)".</summary>
    public static string Describe(ExportObject e)
    {
        string word = e.Type is { } t && !t.StartsWith("IFC", StringComparison.OrdinalIgnoreCase) ? ModelObjects.Word(t) : e.Flat ? "2D object" : e.SurfaceOnly ? "surface shape" : "object";
        var s = word + (string.IsNullOrWhiteSpace(e.Name) ? "" : " " + e.Name) + (string.IsNullOrWhiteSpace(e.Layer) ? "" : " on layer " + e.Layer);
        if (e.Min is not null && e.Max is not null)
        {
            var c = Centre(e.Min, e.Max);
            s += string.Format(Inv, ", {0} x {1} x {2} m at E {3:0.00}, N {4:0.00}", Size(e.Max[0] - e.Min[0]), Size(e.Max[1] - e.Min[1]), Size(e.Max[2] - e.Min[2]), c[0], c[1]);
        }
        return s + (e.Handle is not null ? " (id " + e.Handle + ")" : "");
    }

    // ---------------- by position ----------------

    private static void ByPosition(ExportReport report, ExportFile file, string kind, List<ModelObject> expected, bool network, ExportOptions options)
    {
        var boxed = file.Objects.Where(e => e.ExactBox && e.Min is not null && e.Max is not null).ToList();
        if (boxed.Count == 0)
        {
            report.Compared.Remove(kind);
            report.Notes.Add($"{kind}: not compared. The file carries no Civil 3D object ids and no shapes that can be placed, so its objects cannot be matched with the model.");
            return;
        }
        report.Notes.Add($"{kind}: this file does not carry the Civil 3D object ids, so its objects were matched with the model by position and size. A moved object then shows as one missing and one extra.");
        var free = new List<ExportObject>(boxed);
        int found = 0;
        foreach (var m in expected)
        {
            if (m.Min is null || m.Max is null) continue;
            ExportObject? best = null;
            double bestD = double.MaxValue;
            var mc = Centre(m.Min, m.Max);
            foreach (var e in free)
            {
                if (Deviation(m, e, options.ToleranceM, out _) > 0) continue;
                var ec = Centre(e.Min!, e.Max!);
                double d = Math.Abs(ec[0] - mc[0]) + Math.Abs(ec[1] - mc[1]);
                if (d < bestD) { bestD = d; best = e; }
            }
            if (best is null) { report.Findings.Add(MissingOf(kind, m)); continue; }
            free.Remove(best);
            found++;
        }
        int unplaced = expected.Count(m => m.Min is null || m.Max is null);
        if (unplaced > 0) report.Notes.Add($"{kind}: {unplaced} model objects have no position that could be read, so they were not looked for.");
        report.Found[kind] = found;
        report.Placed[kind] = found;
        // With model objects that have no position, an unmatched export object may be one of them: nothing is concluded.
        if (unplaced > 0)
        {
            if (free.Count > unplaced) report.Notes.Add($"{kind}: {free.Count} objects of the export were not matched, against {unplaced} model objects without a position: about {free.Count - unplaced} may be extra.");
            return;
        }
        foreach (var e in free)
        {
            if (e.Flat) report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.Flat, Layer = e.Layer, At = Centre(e.Min!, e.Max!), What = Describe(e), ExportBox = BoxText(e.Min!, e.Max!), Text = $"{kind}: {Describe(e)} is a 2D object in the export. Hide or remove 2D work before exporting." });
            else report.Findings.Add(ExtraOf(kind, e, " at that place"));
        }
    }

    // ---------------- boxes ----------------

    /// <summary>
    /// How far the exported box is from where the model says the object is, beyond the tolerance; 0 = the same.
    /// The model's core (centre line, insertion point, own box) must lie inside the exported box, and the exported box
    /// may reach beyond the core by the object's slack (half its size) at most.
    /// </summary>
    public static double Deviation(ModelObject m, ExportObject e, double tol, out double[] shift)
    {
        int n = Math.Min(Math.Min(m.Min!.Length, m.Max!.Length), 3);
        shift = new double[3];
        double worst = 0;
        for (int k = 0; k < n; k++)
        {
            double lo = e.Min![k] - m.Min[k], hi = e.Max![k] - m.Max[k];
            shift[k] = (lo + hi) / 2;
            // lo must be within [-slack, 0], hi within [0, slack]
            double d = Math.Max(Math.Max(lo, -lo - m.Slack), Math.Max(-hi, hi - m.Slack)) - tol;
            if (d > worst) worst = d;
        }
        return worst > 0 ? worst + tol : 0;
    }

    private static bool SameShift(List<double[]> shifts, double tol, out double[] common)
    {
        common = new double[3];
        for (int k = 0; k < 3; k++) common[k] = Median(shifts.Select(s => s[k]).ToList());
        var c = common;
        if (Math.Abs(c[0]) + Math.Abs(c[1]) + Math.Abs(c[2]) < tol) return false;
        int same = shifts.Count(s => Math.Abs(s[0] - c[0]) <= 2 * tol + 0.02 * Math.Abs(c[0]) && Math.Abs(s[1] - c[1]) <= 2 * tol + 0.02 * Math.Abs(c[1]) && Math.Abs(s[2] - c[2]) <= 2 * tol + 0.02 * Math.Abs(c[2]));
        return same >= shifts.Count * 0.9;
    }

    private static double Median(List<double> v)
    {
        v.Sort();
        return v.Count == 0 ? 0 : v[v.Count / 2];
    }

    private static double[] Centre(double[] min, double[] max) => [(min[0] + max[0]) / 2, (min[1] + max[1]) / 2];
    private static string Size(double v) => Math.Abs(v).ToString(Math.Abs(v) < 10 ? "0.##" : "0.#", Inv);
    private static string Metres(double v) => v >= 1000 ? (v / 1000).ToString("0.#", Inv) + " km" : v >= 1 ? v.ToString("0.0", Inv) + " m" : (v * 100).ToString("0", Inv) + " cm";
    private static string Vector(double[] v) => string.Format(Inv, "{0} east, {1} north, {2} up", Signed(v[0]), Signed(v[1]), Signed(v[2]));
    private static string Signed(double v) => (v >= 0 ? "" : "-") + Metres(Math.Abs(v));

    private static string BoxText(double[] min, double[] max)
    {
        static string P(double[] p) => string.Join(", ", p.Select(x => x.ToString("0.###", Inv)));
        return P(min) + " to " + P(max);
    }
}
