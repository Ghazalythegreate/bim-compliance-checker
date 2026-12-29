using System.Globalization;

namespace BimChecker.Core.Exports;

public sealed class ExportOptions
{
    /// <summary>How far a value in an export may differ from the model before it counts as different, in metres.</summary>
    public double ToleranceM { get; set; } = 0.005;
    /// <summary>The IFC version the project asks for ("IFC4X3"); null = not checked.</summary>
    public string? IfcSchema { get; set; }
    /// <summary>Where the project says so, for the finding ("BIM Execution Plan, Table 4").</summary>
    public string? IfcSchemaSource { get; set; }
}

/// <summary>One difference between the model and an export.</summary>
public sealed class ExportFinding
{
    public const string Missing = "missing", Extra = "extra", Surface = "surface", Moved = "moved",
        Shifted = "shifted", Older = "older", Version = "version", NoFile = "no-file", Unread = "unread", Data = "data";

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
    /// <summary>The object in the fewest words: "pipe CO-86 (id 530159E)".</summary>
    public string Short { get; set; } = "";
    /// <summary>Each difference of this object on its own, with the point it is about ("levels", "outer size").</summary>
    public List<ExportDiff> Diffs { get; set; } = [];
    /// <summary>The places in plan this finding is about: where the model and the export differ, or where an extra object sits.</summary>
    public List<double[]> Points { get; set; } = [];
}

/// <summary>One difference of one object: the point compared ("levels") and the sentence part that says it.</summary>
public sealed record ExportDiff(string Label, string Text);

/// <summary>One row for the reviewer: one fact, said once, with why and what to do. Related findings are joined in it.</summary>
public sealed partial class ExportRow
{
    /// <summary>"NWC and IFC", "NWC" or "IFC".</summary>
    public string SeenIn { get; set; } = "";
    public string Result { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Handles { get; set; } = [];
    public string Layer { get; set; } = "";
    public string InModel { get; set; } = "";
    public string InExport { get; set; } = "";
}

/// <summary>The comparison of one model with its exports.</summary>
public sealed partial class ExportReport
{
    public List<ExportFinding> Findings { get; set; } = [];
    /// <summary>What could not be compared, and how the comparison was made. Not findings.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>Physical objects of the model that an export should hold.</summary>
    public int ModelObjects { get; set; }
    /// <summary>Per export: how many of them were found in it, and on how many of those position and size were checked.</summary>
    public Dictionary<string, int> Found { get; set; } = [];
    public Dictionary<string, int> Placed { get; set; } = [];
    /// <summary>Per export, in words: what was checked on which objects, and which objects are there but were not checked.</summary>
    public Dictionary<string, string> Checked { get; set; } = [];
    public Dictionary<string, string> NotChecked { get; set; } = [];
    public List<string> Compared { get; set; } = [];
    /// <summary>Per export and object id: the points that were compared on that object ("levels", "sump level").</summary>
    public Dictionary<string, Dictionary<string, SortedSet<string>>> ComparedOn { get; set; } = [];

    /// <summary>Per export, what was checked and what was not: "NWC: checked on 20 pipes (...). Not checked: 3 blocks."</summary>
    public List<string> Coverage()
    {
        var lines = new List<string>();
        foreach (var kind in Compared)
        {
            Checked.TryGetValue(kind, out var did);
            NotChecked.TryGetValue(kind, out var not);
            if (string.IsNullOrEmpty(did) && string.IsNullOrEmpty(not)) continue;
            lines.Add($"{kind}: " + (string.IsNullOrEmpty(did) ? "position and size were not checked on any object." : "checked on " + did + ".") + (string.IsNullOrEmpty(not) ? "" : " There, but not checked: " + not + "."));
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
/// Compares a model's objects with its NWC and IFC exports. Every 3D object must be there and nothing extra, matched by
/// its Civil 3D handle. For pipes and structures the real values are compared: both ends with their levels, the sizes,
/// the position, rim and sump, as the model has them, as the NWC carries them and as they are measured on the IFC body.
/// Whatever could not be compared is said as "not checked", never shown as fine. No AI, no Autodesk API.
/// </summary>
public static class ExportMatch
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="objects">Every object of the model's model space.</param>
    /// <param name="modelSaved">When the model was last saved, on the same clock as the IFC's own date (local time).</param>
    /// <param name="ifc">The IFC, or null when the folder holds none.</param>
    /// <param name="nwc">The NWC, or null when the folder holds none.</param>
    public static ExportReport Compare(IReadOnlyList<ModelObject> objects, DateTime? modelSaved, ExportFile? ifc, ExportFile? nwc, ExportOptions? options = null)
    {
        options ??= new ExportOptions();
        var report = new ExportReport();
        var byHandle = new Dictionary<string, ModelObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in objects) byHandle[o.Handle] = o;
        bool road = IsRoadModel(objects);
        bool parts = objects.Any(ModelObjects.IsNetworkPart);
        // A network model: network parts and no corridor. Only there a surface in an export is a finding.
        bool network = !objects.Any(ModelObjects.IsCorridor) && parts;
        // 3D against 3D only. A corridor is left out: its exports are solids made from it, which are not compared yet.
        var expected = objects.Where(o => ModelObjects.KindOf(o) == ModelObjectKind.Physical && !ModelObjects.IsCorridor(o)).ToList();
        report.ModelObjects = expected.Count;
        // The NWC names the kind of each object ("pipe", "structure"); the IFC of the same object often does not.
        var words = new Dictionary<string, ExportObject>(StringComparer.OrdinalIgnoreCase);
        if (nwc is { Error: null })
            foreach (var e in nwc.Objects) if (e.Handle is not null) words[e.Handle] = e;

        if (ifc is null && nwc is null) { report.Notes.Add("No NWC or IFC with this file name was found in the folder, so the exports were not compared."); return report; }
        if (road)
        {
            report.Notes.Add("This is a road model (it holds a corridor). The exports of road models are not compared yet, so nothing is said about its NWC and IFC.");
            return report;
        }
        if (objects.Any(ModelObjects.IsCorridor)) report.Notes.Add("This model also holds a corridor. The corridor and the solids exported from it are not compared yet; only the other 3D objects were.");
        foreach (var (file, kind) in new[] { (nwc, ExportFile.Nwc), (ifc, ExportFile.Ifc) })
        {
            if (file is null)
            {
                report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.NoFile, What = "no file", Text = $"No {kind} with this file name was found in the folder, so only the {(kind == ExportFile.Ifc ? ExportFile.Nwc : ExportFile.Ifc)} was compared." });
                continue;
            }
            if (file.Error is not null)
            {
                report.Notes.Add($"{kind} ({Path.GetFileName(file.Path)}): not compared. {file.Error}");
                continue;
            }
            foreach (var n in file.Notes) report.Notes.Add($"{kind}: {n}");
            FileLevel(report, file, kind, modelSaved, options);
            if (!file.HasHandles)
            {
                int shapes = file.Objects.Count(e => !e.Flat);
                report.Notes.Add($"{kind}: not compared. The file does not carry the Civil 3D object ids, so its objects cannot be matched with the model one to one. It holds {shapes} 3D {(shapes == 1 ? "shape" : "shapes")}; the model has {expected.Count} 3D {(expected.Count == 1 ? "object" : "objects")}." + (kind == ExportFile.Nwc ? " Export the NWC with the option \"Convert entity handles\" on." : ""));
                continue;
            }
            report.Compared.Add(kind);
            ByHandle(report, file, kind, expected, byHandle, network, options, words);
        }
        Related(report, ifc, nwc);
        return report;
    }

    /// <summary>A model that holds a corridor and no network part: its exports are not compared yet, and need not be read.</summary>
    public static bool IsRoadModel(IReadOnlyList<ModelObject> objects) => objects.Any(ModelObjects.IsCorridor) && !objects.Any(ModelObjects.IsNetworkPart);

    private static void FileLevel(ExportReport report, ExportFile file, string kind, DateTime? modelSaved, ExportOptions options)
    {
        if (kind == ExportFile.Ifc && options.IfcSchema is { Length: > 0 } want && file.Schema is { Length: > 0 } have && !SameSchema(want, have))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Version, What = have,
                Text = $"The IFC is version {Pretty(have).Substring(4)}. The project asks for {Pretty(want)}{(options.IfcSchemaSource is { Length: > 0 } s ? " (" + s + ")" : "")}. Export it again as {Pretty(want)}.",
            });
        if (modelSaved is { } saved && file.MadeAt is { } made && made < saved.AddMinutes(-5))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Older, What = "older than the model",
                Text = $"The {kind} was exported on {made:d MMM yyyy HH:mm}. The model was saved after that, on {saved:d MMM yyyy HH:mm}. A save alone changes nothing, so this is only a hint: if the model was changed in between, export again.",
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

    private static void ByHandle(ExportReport report, ExportFile file, string kind, List<ModelObject> expected, Dictionary<string, ModelObject> byHandle, bool network, ExportOptions options, Dictionary<string, ExportObject> words)
    {
        var inExport = new Dictionary<string, ExportObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in file.Objects) if (e.Handle is not null) inExport[e.Handle] = e;

        int found = 0, placed = 0;
        // What was checked, per kind of object: "pipe" -> (how many, the points checked).
        var did = new Dictionary<string, (int Count, SortedSet<string> What)>(StringComparer.Ordinal);
        var not = new Dictionary<string, int>(StringComparer.Ordinal);
        var different = new List<(ModelObject M, ExportObject E, List<ExportDiff> Texts, double[]? Shift, double[]? At, List<double[]> Points)>();
        var on = report.ComparedOn[kind] = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var dataDiffs = new List<(ModelObject M, List<ExportDiff> Diffs)>();
        int dataCompared = 0;
        foreach (var m in expected)
        {
            if (!inExport.TryGetValue(m.Handle, out var e))
            {
                report.Findings.Add(MissingOf(kind, m));
                continue;
            }
            found++;
            string word = ModelObjects.Word(m.Class);
            var texts = new List<ExportDiff>();
            var what = new SortedSet<string>(StringComparer.Ordinal);
            var points = new List<double[]>();
            double[]? shift = null, at = null;
            Values(m, e, kind, options.ToleranceM, texts, what, ref shift, ref at, points);
            // The data fields (property sets): filled in the model, so they must be in the export with the same value.
            var data = new List<ExportDiff>();
            if (ExportData.Compare(m, e, kind, data) > 0) { what.Add("data fields"); dataCompared++; }
            if (data.Count > 0) dataDiffs.Add((m, data));
            on[m.Handle] = what;
            if (what.Count == 0) { not[word] = not.TryGetValue(word, out int c) ? c + 1 : 1; continue; }
            placed++;
            if (!did.TryGetValue(word, out var d)) d = (0, new SortedSet<string>(Order));
            foreach (var w in what) d.What.Add(w);
            did[word] = (d.Count + 1, d.What);
            if (texts.Count > 0) different.Add((m, e, texts, shift, at, points));
        }
        report.Found[kind] = found;
        report.Placed[kind] = placed;
        report.Checked[kind] = string.Join("; ", did.OrderByDescending(x => x.Value.Count).Select(x => $"{x.Value.Count} {Plural(x.Key, x.Value.Count)} ({string.Join(", ", x.Value.What)})"));
        report.NotChecked[kind] = string.Join(", ", not.OrderByDescending(x => x.Value).Select(x => $"{x.Value} {Plural(x.Key, x.Value)}"));

        // Everything off by the same amount is one finding (wrong origin or units), not one per object.
        var shifts = different.Where(x => x.Shift is not null).Select(x => x.Shift!).ToList();
        if (shifts.Count >= 3 && shifts.Count >= placed * 0.8 && SameShift(shifts, options.ToleranceM, out var common))
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Shifted, What = "whole export shifted",
                Text = $"The whole {kind} sits {Vector(common)} away from the model ({shifts.Count} of {placed} objects checked). Check the coordinates and units of the export.",
            });
        else
            foreach (var (m, e, texts, _, at, points) in different)
            {
                string all = string.Join("; ", texts.Select(t => t.Text));
                report.Findings.Add(new ExportFinding
                {
                    Export = kind, Kind = ExportFinding.Moved, Handle = m.Handle, Layer = m.Layer, At = at ?? (m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null),
                    What = $"{ModelObjects.Describe(m)}: {all}",
                    Text = $"{Cap(ModelObjects.Describe(m))} is not the same in the {kind} as in the model: {all}.",
                    ModelBox = ValuesText(m.Values), ExportBox = ValuesText(e.Values),
                    Short = ModelObjects.Short(m), Diffs = texts, Points = points,
                });
            }

        DataFindings(report, kind, dataDiffs, dataCompared, expected, file);

        foreach (var e in file.Objects)
        {
            if (e.Handle is null) continue;
            if (!byHandle.TryGetValue(e.Handle, out var m))
            {
                // 3D against 3D only: nothing is said about a 2D object in an export.
                if (!e.Flat) report.Findings.Add(ExtraOf(kind, e, words));
                continue;
            }
            Unwanted(report, kind, e, m, network);
        }
    }

    /// <summary>
    /// Data fields that differ. A field that every object misses in the export is one finding for the file (the property
    /// set was not exported); the rest is one finding per object.
    /// </summary>
    private static void DataFindings(ExportReport report, string kind, List<(ModelObject M, List<ExportDiff> Diffs)> diffs, int compared, List<ModelObject> expected, ExportFile file)
    {
        if (expected.Any(m => m.Data is { Count: > 0 }) && file.Objects.All(o => o.Data is null))
            report.Notes.Add($"{kind}: the data fields (property sets) were not compared, because they could not be read from this {kind}.");
        if (compared == 0) return;
        const string missing = " in the model and missing in the ";
        // Field -> on how many objects it is missing from the export.
        var gone = diffs.SelectMany(d => d.Diffs.Where(x => x.Text.Contains(missing)).Select(x => x.Text.Substring("its field ".Length).Split([" is \""], 2, StringSplitOptions.None)[0]))
            .GroupBy(f => f, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == compared && compared > 1).Select(g => g.Key).ToList();
        if (gone.Count > 0)
        {
            string list = gone.Count <= 8 ? string.Join(", ", gone) : string.Join(", ", gone.Take(8)) + $" and {gone.Count - 8} more";
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Data, What = $"{gone.Count} data {(gone.Count == 1 ? "field" : "fields")} not exported",
                Text = $"The {kind} does not carry {(gone.Count == 1 ? "a data field" : gone.Count + " data fields")} that the model fills in on all {compared} objects: {list}. " +
                       $"The property sets were not included when the {kind} was made. Others search and classify the objects by these fields, so include the property sets and export the {kind} again.",
            });
        }
        foreach (var (m, all) in diffs)
        {
            var own = all.Where(x => !gone.Any(g => x.Text.StartsWith("its field " + g + " is \"", StringComparison.OrdinalIgnoreCase) && x.Text.Contains(missing))).ToList();
            if (own.Count == 0) continue;
            report.Findings.Add(new ExportFinding
            {
                Export = kind, Kind = ExportFinding.Data, Handle = m.Handle, Layer = m.Layer, At = PlaceOf(m.Values) ?? (m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null),
                What = ModelObjects.Describe(m), Short = ModelObjects.Short(m), Diffs = own,
                Text = $"{Cap(ModelObjects.Describe(m))} does not carry the same data in the {kind} as in the model: {string.Join("; ", own.Select(x => x.Text))}.",
            });
        }
    }

    private static readonly IComparer<string> Order = Comparer<string>.Create((a, b) =>
    {
        string[] order = ["both ends", "position", "levels", "rim level", "sump level", "outer size", "inner size", "part size", "name", "layer", "data fields"];
        int ia = Array.IndexOf(order, a), ib = Array.IndexOf(order, b);
        return ia != ib ? ia.CompareTo(ib) : string.CompareOrdinal(a, b);
    });

    private static string Plural(string word, int n) => n == 1 ? word : word.EndsWith("s", StringComparison.Ordinal) ? word + "es" : word + "s";

    /// <summary>
    /// Compares the values the model and the export both have for one object. Each compared point is noted in
    /// <paramref name="what"/>, each difference as a part of a sentence in <paramref name="texts"/>.
    /// </summary>
    public static void Values(ModelObject m, ExportObject e, string kind, double tol, List<ExportDiff> texts, SortedSet<string> what, ref double[]? shift, ref double[]? at, List<double[]>? points = null)
    {
        var mv = m.Values;
        var ev = e.Values;
        if (mv is null || ev is null) return;
        if (mv.IsPipe)
        {
            if (ev.IsPipe)
            {
                double[] ms = mv.Start!, me = mv.End!, es = ev.Start!, ee = ev.End!;
                // The body of an IFC pipe does not say which end is the start: the nearer pairing is taken.
                if (kind == ExportFile.Ifc && Plan(ms, ee) + Plan(me, es) < Plan(ms, es) + Plan(me, ee))
                {
                    (es, ee) = (ee, es);
                    (ev.Start, ev.End) = (es, ee); // so the Excel shows its ends in the same order as the model's
                }
                what.Add("both ends");
                bool levels = ms.Length > 2 && me.Length > 2 && es.Length > 2 && ee.Length > 2;
                if (levels) what.Add("levels");
                double ds = Plan(ms, es), de = Plan(me, ee);
                if (ds > tol || de > tol)
                {
                    double lm = levels ? Dist3(ms, me) : Plan(ms, me), le = levels ? Dist3(es, ee) : Plan(es, ee);
                    if (Math.Abs(lm - le) > tol) texts.Add(new("both ends", $"it is {Len(lm)} long in the model and {Len(le)} in the {kind}"));
                    if (ds > tol) { points?.Add([ms[0], ms[1]]); points?.Add([es[0], es[1]]); }
                    if (de > tol) { points?.Add([me[0], me[1]]); points?.Add([ee[0], ee[1]]); }
                    if (ds > tol) texts.Add(new("both ends", $"its start is {Dist(ds)} away in plan (model E {F3(ms[0])}, N {F3(ms[1])}; {kind} E {F3(es[0])}, N {F3(es[1])})"));
                    if (de > tol) texts.Add(new("both ends", $"its end is {Dist(de)} away in plan (model E {F3(me[0])}, N {F3(me[1])}; {kind} E {F3(ee[0])}, N {F3(ee[1])})"));
                    at = ds >= de ? [es[0], es[1]] : [ee[0], ee[1]];
                }
                if (levels)
                {
                    if (Math.Abs(ms[2] - es[2]) > tol) { texts.Add(new("levels", $"its start level is {F3(ms[2])} in the model and {F3(es[2])} in the {kind}")); points?.Add([ms[0], ms[1]]); }
                    if (Math.Abs(me[2] - ee[2]) > tol) { texts.Add(new("levels", $"its end level is {F3(me[2])} in the model and {F3(ee[2])} in the {kind}")); points?.Add([me[0], me[1]]); }
                }
                shift = [((es[0] - ms[0]) + (ee[0] - me[0])) / 2, ((es[1] - ms[1]) + (ee[1] - me[1])) / 2, levels ? ((es[2] - ms[2]) + (ee[2] - me[2])) / 2 : 0];
            }
            // A box section has a width and a height; the two are only compared with each other when both sides give both.
            bool box = mv.OuterHeight is not null || ev.OuterHeight is not null;
            bool boxBoth = mv.OuterHeight is not null && ev.OuterHeight is not null;
            if (!box || boxBoth) Size(mv.Outer, ev.Outer, box ? "outer width" : "outer size", kind, tol, texts, what);
            if (boxBoth) Size(mv.OuterHeight, ev.OuterHeight, "outer height", kind, tol, texts, what);
            Size(mv.Inner, ev.Inner, "inner size", kind, tol, texts, what);
        }
        else if (mv.IsStructure)
        {
            if (ev.IsStructure)
            {
                what.Add("position");
                double d = Plan(mv.At!, ev.At!);
                if (d > tol)
                {
                    texts.Add(new("position", $"it is {Dist(d)} away in plan (model E {F3(mv.At![0])}, N {F3(mv.At[1])}; {kind} E {F3(ev.At![0])}, N {F3(ev.At[1])})"));
                    at = [ev.At[0], ev.At[1]];
                    points?.Add([ev.At[0], ev.At[1]]);
                }
                shift = [ev.At![0] - mv.At![0], ev.At[1] - mv.At[1], 0];
            }
            int before = texts.Count;
            Level(mv.Rim, ev.Rim, "rim level", kind, tol, texts, what);
            Level(mv.Sump, ev.Sump, "sump level", kind, tol, texts, what);
            if (texts.Count > before && mv.At is { Length: >= 2 } here) points?.Add([here[0], here[1]]);
        }
        else return;
        if (what.Count == 0) return;
        // The words of the object, where the export carries them (the NWC does).
        Word(mv.PartSize, ev.PartSize, "part size", kind, texts, what);
        if (kind == ExportFile.Nwc)
        {
            Word(m.Name, e.Name, "name", kind, texts, what);
            Word(m.Layer, e.Layer, "layer", kind, texts, what);
        }
    }

    private static void Size(double? model, double? export, string name, string kind, double tol, List<ExportDiff> texts, SortedSet<string> what)
    {
        if (model is not { } a || export is not { } b || a <= 0) return;
        what.Add(name);
        if (Math.Abs(a - b) > tol) texts.Add(new(name, $"its {name} is {Mm(a)} mm in the model and {Mm(b)} mm in the {kind}"));
    }

    private static void Level(double? model, double? export, string name, string kind, double tol, List<ExportDiff> texts, SortedSet<string> what)
    {
        if (model is not { } a || export is not { } b) return;
        what.Add(name);
        if (Math.Abs(a - b) > tol) texts.Add(new(name, $"its {name} is {F3(a)} in the model and {F3(b)} in the {kind}"));
    }

    private static void Word(string? model, string? export, string name, string kind, List<ExportDiff> texts, SortedSet<string> what)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(export)) return;
        what.Add(name);
        if (!string.Equals(model!.Trim(), export!.Trim(), StringComparison.OrdinalIgnoreCase)) texts.Add(new(name, $"its {name} is \"{model.Trim()}\" in the model and \"{export.Trim()}\" in the {kind}"));
    }

    /// <summary>
    /// A pipe that changed and an object that is only in the export often belong together: the pipe still ends at a
    /// structure that was deleted from the model. The pipe's finding then says so.
    /// </summary>
    private static void Related(ExportReport report, ExportFile? ifc, ExportFile? nwc)
    {
        foreach (var f in report.Findings.Where(f => f.Kind == ExportFinding.Moved && f.At is not null))
        {
            var file = f.Export == ExportFile.Nwc ? nwc : ifc;
            var extra = report.Findings.Where(x => x.Kind == ExportFinding.Extra && x.Export == f.Export && x.Handle is not null)
                .Select(x => file?.Objects.FirstOrDefault(o => string.Equals(o.Handle, x.Handle, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(o => o?.Values?.At is { } p && Plan(p, f.At!) < 0.5);
            if (extra is null) continue;
            string add = $" In the {f.Export} it still ends at {Short(extra, nwc)}, which is no longer in the model";
            f.Text = f.Text.TrimEnd('.') + "." + add + ".";
            f.What += "." + add;
        }
    }

    private static string Short(ExportObject e, ExportFile? nwc) =>
        ShortOf(e, nwc?.Objects.FirstOrDefault(o => string.Equals(o.Handle, e.Handle, StringComparison.OrdinalIgnoreCase)));

    /// <summary>"pipe CO-85 (id 53015BF)"; what it is called comes from the export itself or from the NWC's entry of the same object.</summary>
    private static string ShortOf(ExportObject e, ExportObject? known)
    {
        string? cls = e.Type is { } t && !t.StartsWith("IFC", StringComparison.OrdinalIgnoreCase) ? t : known?.Type is { } kt && !kt.StartsWith("IFC", StringComparison.OrdinalIgnoreCase) ? kt : null;
        string word = cls is not null ? ModelObjects.Word(cls) : "3D shape";
        return ModelObjects.Named(word, !string.IsNullOrWhiteSpace(e.Name) ? e.Name : known?.Name) + (e.Handle is not null ? " (id " + e.Handle + ")" : "");
    }

    private static void Unwanted(ExportReport report, string kind, ExportObject e, ModelObject m, bool network)
    {
        var k = ModelObjects.KindOf(m);
        var at = e.Min is not null && e.Max is not null ? Centre(e.Min, e.Max) : m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null;
        var what = ModelObjects.Describe(m);
        // Only a surface in a network model is said. 2D objects and design aids (assemblies, labels) in an export are not compared.
        if (k == ModelObjectKind.Surface && network)
            report.Findings.Add(new ExportFinding { Export = kind, Kind = ExportFinding.Surface, Handle = m.Handle, Layer = m.Layer, At = at, What = what, Short = ModelObjects.Short(m), Text = $"{Cap(what)} is in the {kind}. A network model is submitted without surfaces: remove it and export again." });
    }

    private static ExportFinding MissingOf(string kind, ModelObject m) => new()
    {
        Export = kind, Kind = ExportFinding.Missing, Handle = m.Handle, Layer = m.Layer, At = PlaceOf(m.Values) ?? (m.Min is not null && m.Max is not null ? Centre(m.Min, m.Max) : null),
        What = ModelObjects.Describe(m), ModelBox = ValuesText(m.Values), Short = ModelObjects.Short(m),
        Text = $"{Cap(ModelObjects.Describe(m))} is in the model but missing from the {kind}." + (m.Hidden ? $" It is not shown in the model ({m.HiddenWhy ?? "hidden"}), and the export takes only what is shown." : ""),
    };

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    private static ExportFinding ExtraOf(string kind, ExportObject e, Dictionary<string, ExportObject>? words = null)
    {
        var what = Describe(e, e.Handle is not null && words is not null && words.TryGetValue(e.Handle, out var w) ? w : null);
        return new ExportFinding
        {
            Export = kind, Kind = ExportFinding.Extra, Handle = e.Handle, Layer = e.Layer, At = PlaceOf(e.Values, kind == ExportFile.Nwc || (words?.ContainsKey(e.Handle ?? "") ?? false)) ?? (e.Min is not null && e.Max is not null ? Centre(e.Min, e.Max) : null),
            What = what, ExportBox = ValuesText(e.Values) ?? (e.Min is not null && e.Max is not null ? BoxText(e.Min, e.Max) : null),
            Text = $"{Cap(what)} is in the {kind} but not in the model.",
            Short = ShortOf(e, e.Handle is not null && words is not null && words.TryGetValue(e.Handle, out var k) ? k : null),
            Points = e.Values is { IsPipe: true } pv ? [[pv.Start![0], pv.Start[1]], [pv.End![0], pv.End[1]]] : e.Values is { IsStructure: true } sv ? [[sv.At![0], sv.At[1]]] : [],
        };
    }

    /// <summary>
    /// "pipe CO-88 on layer C-STRM-PIPE, 8.68 m long, outer size 1350 mm, from E 246257.73, N 2715045.70 (id 53015BF)".
    /// What the object is called comes from the export itself, or from the NWC's entry of the same object.
    /// </summary>
    public static string Describe(ExportObject e, ExportObject? known = null)
    {
        string? cls = e.Type is { } t && !t.StartsWith("IFC", StringComparison.OrdinalIgnoreCase) ? t : known?.Type;
        string word = cls is not null ? ModelObjects.Word(cls) : e.Flat ? "2D object" : "3D shape";
        string? name = !string.IsNullOrWhiteSpace(e.Name) ? e.Name : known?.Name;
        string? layer = !string.IsNullOrWhiteSpace(e.Layer) ? e.Layer : known?.Layer;
        var s = ModelObjects.Named(word, name) + (string.IsNullOrWhiteSpace(layer) ? "" : " on layer " + layer);
        var v = e.Values;
        bool pipe = word.Contains("pipe"), structure = word == "structure";
        if (pipe && v is { IsPipe: true })
        {
            bool levels = v.Start!.Length > 2 && v.End!.Length > 2;
            s += $", {Len(levels ? Dist3(v.Start, v.End!) : Plan(v.Start, v.End!))} long" + (v.Outer is { } o ? $", outer size {Mm(o)}{(v.OuterHeight is { } oh ? " x " + Mm(oh) : "")} mm" : "")
                + string.Format(Inv, ", from E {0:0.00}, N {1:0.00} to E {2:0.00}, N {3:0.00}", v.Start[0], v.Start[1], v.End![0], v.End[1]);
        }
        else if ((structure || cls is null) && v is { IsStructure: true } && (structure || e.Min is null))
            s += string.Format(Inv, ", at E {0:0.00}, N {1:0.00}", v.At![0], v.At[1]);
        else if (e.Min is not null && e.Max is not null)
        {
            var c = Centre(e.Min, e.Max);
            s += string.Format(Inv, ", inside a box of {0} x {1} x {2} m around E {3:0.00}, N {4:0.00}", Size(e.Max[0] - e.Min[0]), Size(e.Max[1] - e.Min[1]), Size(e.Max[2] - e.Min[2]), c[0], c[1]);
        }
        return s + (e.Handle is not null ? " (id " + e.Handle + ")" : "");
    }

    // ---------------- numbers and words ----------------

    private static double[]? PlaceOf(PartValues? v, bool pipeOk = true) =>
        v is null ? null : v.IsPipe && pipeOk ? [(v.Start![0] + v.End![0]) / 2, (v.Start[1] + v.End[1]) / 2] : v.IsStructure ? [v.At![0], v.At[1]] : null;

    /// <summary>The values in one line, for the Excel: "start E 1.000, N 2.000, level 3.000; end ...; outer 1350 mm".</summary>
    public static string? ValuesText(PartValues? v)
    {
        if (v is null) return null;
        var parts = new List<string>();
        static string P(double[] p) => string.Format(Inv, "E {0:0.000}, N {1:0.000}", p[0], p[1]) + (p.Length > 2 ? string.Format(Inv, ", level {0:0.000}", p[2]) : "");
        if (v.IsPipe) { parts.Add("start " + P(v.Start!)); parts.Add("end " + P(v.End!)); }
        else if (v.IsStructure) parts.Add("at " + P(v.At!));
        if (v.Outer is { } o) parts.Add(v.OuterHeight is { } oh ? string.Format(Inv, "outer {0:0} x {1:0} mm", o * 1000, oh * 1000) : string.Format(Inv, "outer {0:0} mm", o * 1000));
        if (v.Inner is { } i) parts.Add(string.Format(Inv, "inner {0:0} mm", i * 1000));
        if (v.Rim is { } r) parts.Add(string.Format(Inv, "rim {0:0.000}", r));
        if (v.Sump is { } s) parts.Add(string.Format(Inv, "sump {0:0.000}", s));
        if (!string.IsNullOrWhiteSpace(v.PartSize)) parts.Add(v.PartSize!);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string F3(double v) => v.ToString("0.000", Inv);
    private static string Mm(double metres) => (metres * 1000).ToString("0", Inv);
    private static double Plan(double[] a, double[] b) => Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
    private static double Dist3(double[] a, double[] b) => Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));
    /// <summary>A length: "42.61 m".</summary>
    private static string Len(double v) => v.ToString("0.00", Inv) + " m";
    /// <summary>A difference: "20 mm" below a metre, "8.67 m" above.</summary>
    private static string Dist(double v) => v < 1 ? (v * 1000).ToString("0", Inv) + " mm" : v.ToString("0.00", Inv) + " m";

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
    private static string Metres(double v) => v >= 1000 ? (v / 1000).ToString("0.#", Inv) + " km" : v >= 1 ? v.ToString("0.00", Inv) + " m" : (v * 1000).ToString("0", Inv) + " mm";
    private static string Vector(double[] v) => string.Format(Inv, "{0} east, {1} north, {2} up", Signed(v[0]), Signed(v[1]), Signed(v[2]));
    private static string Signed(double v) => (v >= 0 ? "" : "-") + Metres(Math.Abs(v));

    private static string BoxText(double[] min, double[] max)
    {
        static string P(double[] p) => string.Join(", ", p.Select(x => x.ToString("0.###", Inv)));
        return P(min) + " to " + P(max);
    }
}
