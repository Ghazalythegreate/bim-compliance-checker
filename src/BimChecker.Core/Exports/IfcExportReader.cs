using System.Globalization;
using System.Text;

namespace BimChecker.Core.Exports;

/// <summary>
/// Reads the objects of an IFC file: id, name, layer and the box of each shape in world coordinates (metres).
/// It reads the text of the file itself, so no IFC library and no Autodesk product is needed.
/// Civil 3D writes the object's handle into the last 64 bits of the IFC GlobalId; when all GlobalIds of a file share
/// the first 64 bits, the handles are taken from there.
/// </summary>
public static class IfcExportReader
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Shapes whose points are the shape itself: the box of the points is the box of the object.
    private static readonly HashSet<string> PointShapes = new(StringComparer.Ordinal)
    {
        "IFCFACETEDBREP", "IFCFACETEDBREPWITHVOIDS", "IFCSHELLBASEDSURFACEMODEL", "IFCFACEBASEDSURFACEMODEL", "IFCPOLYLINE",
        "IFCGEOMETRICSET", "IFCGEOMETRICCURVESET", "IFCTRIANGULATEDFACESET", "IFCPOLYGONALFACESET", "IFCCARTESIANPOINT",
        "IFCTRIANGULATEDIRREGULARNETWORK", "IFCBOUNDINGBOX",
    };
    private static readonly HashSet<string> OpenShapes = new(StringComparer.Ordinal) { "IFCSHELLBASEDSURFACEMODEL", "IFCFACEBASEDSURFACEMODEL", "IFCTRIANGULATEDIRREGULARNETWORK" };
    private static readonly HashSet<string> LineShapes = new(StringComparer.Ordinal) { "IFCPOLYLINE", "IFCGEOMETRICCURVESET", "IFCCARTESIANPOINT", "IFCLINE", "IFCTRIMMEDCURVE", "IFCCOMPOSITECURVE", "IFCCIRCLE", "IFCINDEXEDPOLYCURVE" };
    private static readonly HashSet<string> NoWalk = new(StringComparer.Ordinal) { "IFCGEOMETRICREPRESENTATIONCONTEXT", "IFCGEOMETRICREPRESENTATIONSUBCONTEXT", "IFCSTYLEDITEM", "IFCPRESENTATIONSTYLEASSIGNMENT", "IFCSURFACESTYLE" };

    /// <summary>One statement of the file. Its arguments stay in the file's text and are cut out only when asked for, so the file is held once.</summary>
    private sealed class Entity
    {
        public string Type = "";
        public string Text = "";
        public int At, Length;
        public string Args => Text.Substring(At, Length);
    }

    /// <summary>Larger files are not read: reading holds the whole file in memory inside Civil 3D.</summary>
    public const long MaxBytes = 400L * 1024 * 1024;

    public static ExportFile Read(string path)
    {
        string text;
        try
        {
            long size = new FileInfo(path).Length;
            if (size > MaxBytes) return ExportFile.Failed(path, ExportFile.Ifc, $"The IFC is {size / 1024 / 1024} MB, more than the {MaxBytes / 1024 / 1024} MB this check reads inside Civil 3D.");
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) { return ExportFile.Failed(path, ExportFile.Ifc, "The IFC could not be opened: " + ex.Message); }
        ExportFile file;
        try { file = ReadText(text); }
        catch (Exception ex) { return ExportFile.Failed(path, ExportFile.Ifc, "The IFC could not be read: " + ex.Message); }
        file.Path = path;
        return file;
    }

    public static ExportFile ReadText(string text)
    {
        var file = new ExportFile { Kind = ExportFile.Ifc };
        if (!text.TrimStart().StartsWith("ISO-10303-21", StringComparison.Ordinal)) { file.Error = "This is not an IFC text file (it does not start with ISO-10303-21). A zipped IFC (.ifczip) must be unpacked first."; return file; }
        var all = new Dictionary<int, Entity>();
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, head, at, length) in Statements(text))
        {
            if (id >= 0)
            {
                // The same type name is kept once for all its statements.
                if (!types.TryGetValue(head, out var type)) types[head] = type = head;
                all[id] = new Entity { Type = type, Text = text, At = at, Length = length };
                continue;
            }
            var args = text.Substring(at, length);
            if (head == "FILE_SCHEMA") file.Schema = Strings(args).FirstOrDefault()?.ToUpperInvariant();
            else if (head == "FILE_NAME")
            {
                var parts = Split(args);
                if (parts.Count > 1 && DateTime.TryParse(Unquote(parts[1]), Inv, DateTimeStyles.AssumeLocal, out var t)) file.MadeAt = t;
            }
        }
        double unit = LengthUnit(all);

        // Layers: a layer assignment lists representations or their items.
        var layerOf = new Dictionary<int, string>();
        foreach (var e in all.Values)
            if (e.Type is "IFCPRESENTATIONLAYERASSIGNMENT" or "IFCPRESENTATIONLAYERWITHSTYLE")
            {
                var a = Split(e.Args);
                if (a.Count < 3) continue;
                var name = Unquote(a[0]);
                foreach (var r in Refs(a[2])) layerOf[r] = name;
            }

        // Property sets: which sets belong to which object.
        var setsOf = new Dictionary<int, List<int>>();
        foreach (var e in all.Values)
            if (e.Type == "IFCRELDEFINESBYPROPERTIES")
            {
                var a = Split(e.Args);
                if (a.Count < 6) continue;
                int set = Ref(a[5]);
                if (set < 0) continue;
                foreach (var r in Refs(a[4]))
                {
                    if (!setsOf.TryGetValue(r, out var list)) setsOf[r] = list = [];
                    list.Add(set);
                }
            }

        var placements = new Dictionary<int, double[]>();
        foreach (var kv in all)
        {
            var e = kv.Value;
            if (!e.Args.StartsWith("'", StringComparison.Ordinal) || e.Type.StartsWith("IFCREL", StringComparison.Ordinal)) continue;
            var a = Split(e.Args);
            if (a.Count < 7) continue;
            int shape = Ref(a[6]);
            if (shape < 0 || !all.TryGetValue(shape, out var ps) || ps.Type != "IFCPRODUCTDEFINITIONSHAPE") continue;

            var o = new ExportObject { FileId = Unquote(a[0]), Type = e.Type, Name = Named(Unquote(a[2]), e.Type) };
            o.Data = Data(all, setsOf.TryGetValue(kv.Key, out var own) ? own : null);
            var m = Placement(all, Ref(a[5]), placements, 0);
            var kinds = new HashSet<string>(StringComparer.Ordinal);
            var items = new List<int>();
            var reps = Refs(Split(ps.Args).ElementAtOrDefault(2) ?? "").ToList();
            foreach (var rep in reps)
            {
                if (!all.TryGetValue(rep, out var r)) continue;
                if (layerOf.TryGetValue(rep, out var l)) o.Layer ??= l;
                foreach (var item in Refs(Split(r.Args).ElementAtOrDefault(3) ?? ""))
                {
                    items.Add(item);
                    if (layerOf.TryGetValue(item, out l)) o.Layer ??= l;
                    if (all.TryGetValue(item, out var it)) kinds.Add(it.Type);
                }
            }
            double[]? min = null, max = null;
            var seen = new HashSet<int>();
            bool body = kinds.Count > 0 && kinds.All(PointShapes.Contains) && !kinds.All(LineShapes.Contains);
            var points = body ? new List<double[]>() : null;
            foreach (var item in items) Walk(all, item, seen, p =>
            {
                var w = Apply(m, p);
                if (points is not null && points.Count < 20000) points.Add([w[0] * unit, w[1] * unit, w[2] * unit]);
                min ??= [w[0], w[1], w[2]];
                max ??= [w[0], w[1], w[2]];
                for (int k = 0; k < 3; k++) { if (w[k] < min[k]) min[k] = w[k]; if (w[k] > max[k]) max[k] = w[k]; }
            });
            if (min is not null && max is not null)
            {
                o.Min = [min[0] * unit, min[1] * unit, min[2] * unit];
                o.Max = [max[0] * unit, max[1] * unit, max[2] * unit];
                o.ExactBox = kinds.Count > 0 && kinds.All(PointShapes.Contains);
                bool lines = kinds.Count > 0 && kinds.All(LineShapes.Contains);
                o.Flat = lines || (o.ExactBox && o.Max[2] - o.Min[2] < 0.001);
                o.SurfaceOnly = !o.Flat && kinds.Count > 0 && kinds.All(OpenShapes.Contains);
                // A straight pipe's body: its two ends and its outer size are measured on it.
                if (points is not null && points.Count < 20000 && !o.Flat) o.Values = PipeBody.Measure(points);
                // An object placed at its own point (a structure): that point is its position.
                if (Math.Abs(m[9]) + Math.Abs(m[10]) > 1e-9)
                {
                    o.Values ??= new PartValues();
                    o.Values.At = [m[9] * unit, m[10] * unit];
                }
            }
            file.Objects.Add(o);
        }

        // Handles: Civil 3D keeps the first 64 bits of the GlobalId the same for the whole file and puts the handle in the rest.
        var ids = file.Objects.Select(o => Decode(o.FileId)).ToList();
        if (ids.Count >= 2 && ids.All(i => i is not null) && ids.Select(i => i!.Value.High).Distinct().Count() == 1 && ids.Select(i => i!.Value.Low).Distinct().Count() == ids.Count)
        {
            file.HasHandles = true;
            for (int i = 0; i < ids.Count; i++) file.Objects[i].Handle = ids[i]!.Value.Low.ToString("X");
        }
        file.HasBoxes = file.Objects.Any(o => o.ExactBox);
        return file;
    }

    /// <summary>The fields of an object's property sets, "set|field" -> value as text. Sets Civil 3D adds for display are left out.</summary>
    private static Dictionary<string, string> Data(Dictionary<int, Entity> all, List<int>? sets)
    {
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in sets ?? [])
        {
            if (!all.TryGetValue(id, out var set) || set.Type != "IFCPROPERTYSET") continue;
            var a = Split(set.Args);
            if (a.Count < 5) continue;
            var name = Text(Unquote(a[2]) ?? "");
            if (name.StartsWith("ADT_Pset", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var pid in Refs(a[4]))
            {
                if (!all.TryGetValue(pid, out var p) || p.Type != "IFCPROPERTYSINGLEVALUE") continue;
                var pa = Split(p.Args);
                if (pa.Count < 3 || Unquote(pa[0]) is not { } field) continue;
                data[name + "|" + Text(field)] = Value(pa[2]);
            }
        }
        return data;
    }

    /// <summary>"IFCLABEL('Pr_65_52')" -> "Pr_65_52"; "IFCREAL(1.5)" -> "1.5"; "IFCBOOLEAN(.T.)" -> "True"; "$" -> "".</summary>
    private static string Value(string s)
    {
        s = s.Trim();
        if (s == "$" || s.Length == 0) return "";
        int open = s.IndexOf('(');
        if (open > 0 && s.EndsWith(")", StringComparison.Ordinal)) s = s.Substring(open + 1, s.Length - open - 2).Trim();
        if (Unquote(s) is { } text) return Text(text).Trim();
        return s switch { ".T." => "True", ".F." => "False", ".U." => "", _ => s };
    }

    /// <summary>The text of an IFC string: \X2\00E9\X0\ and \X\E9 are the letters they stand for.</summary>
    private static string Text(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') { sb.Append(s[i]); continue; }
            if (string.CompareOrdinal(s, i, "\\X2\\", 0, 4) == 0)
            {
                int end = s.IndexOf("\\X0\\", i + 4, StringComparison.Ordinal);
                if (end < 0) { sb.Append(s[i]); continue; }
                for (int k = i + 4; k + 4 <= end; k += 4)
                    if (int.TryParse(s.Substring(k, 4), NumberStyles.HexNumber, Inv, out int code)) sb.Append((char)code);
                i = end + 3;
            }
            else if (string.CompareOrdinal(s, i, "\\X\\", 0, 3) == 0 && i + 5 <= s.Length && int.TryParse(s.Substring(i + 3, 2), NumberStyles.HexNumber, Inv, out int one)) { sb.Append((char)one); i += 4; }
            else if (i + 1 < s.Length && s[i + 1] == '\\') { sb.Append('\\'); i++; }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>Civil 3D names objects "BUILDINGELEMENTPROXY(12)" when it has no name: that is not a name.</summary>
    private static string? Named(string? name, string type)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name!.Trim();
        int p = n.IndexOf('(');
        if (p > 0 && n.EndsWith(")", StringComparison.Ordinal) && ("IFC" + n.Substring(0, p)).Equals(type, StringComparison.OrdinalIgnoreCase)) return null;
        return n;
    }

    public static (ulong High, ulong Low)? Decode(string? globalId)
    {
        if (globalId is null || globalId.Length != 22) return null;
        ulong high = 0, low = 0;
        for (int i = 0; i < 22; i++)
        {
            int v = Alphabet.IndexOf(globalId[i]);
            if (v < 0 || (i == 0 && v > 3)) return null;
            // 128 bits: shift the pair left by 6 and add.
            high = (high << 6) | (low >> 58);
            low = (low << 6) | (uint)v;
        }
        return (high, low);
    }

    // ---------------- geometry ----------------

    private static void Walk(Dictionary<int, Entity> all, int id, HashSet<int> seen, Action<double[]> point)
    {
        var todo = new Stack<int>();
        todo.Push(id);
        while (todo.Count > 0)
        {
            int at = todo.Pop();
            if (!seen.Add(at) || !all.TryGetValue(at, out var e) || NoWalk.Contains(e.Type)) continue;
            if (e.Type == "IFCCARTESIANPOINT")
            {
                var n = Numbers(e.Args);
                if (n.Count >= 2) point([n[0], n[1], n.Count > 2 ? n[2] : 0]);
                continue;
            }
            if (e.Type == "IFCCARTESIANPOINTLIST3D" || e.Type == "IFCCARTESIANPOINTLIST2D")
            {
                int step = e.Type.EndsWith("3D", StringComparison.Ordinal) ? 3 : 2;
                var n = Numbers(Split(e.Args)[0]);
                for (int i = 0; i + step <= n.Count; i += step) point([n[i], n[i + 1], step == 3 ? n[i + 2] : 0]);
                continue;
            }
            if (e.Type == "IFCBOUNDINGBOX")
            {
                var a = Split(e.Args);
                var c = all.TryGetValue(Ref(a[0]), out var corner) ? Numbers(corner.Args) : [];
                if (c.Count >= 3 && a.Count >= 4)
                {
                    double dx = Number(a[1]), dy = Number(a[2]), dz = Number(a[3]);
                    point([c[0], c[1], c[2]]);
                    point([c[0] + dx, c[1] + dy, c[2] + dz]);
                }
                continue;
            }
            foreach (var r in Refs(e.Args)) todo.Push(r);
        }
    }

    /// <summary>A placement as 12 numbers: the three axes and the origin.</summary>
    private static double[] Placement(Dictionary<int, Entity> all, int id, Dictionary<int, double[]> known, int depth)
    {
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        if (id < 0 || depth > 50 || !all.TryGetValue(id, out var e) || e.Type != "IFCLOCALPLACEMENT") return identity;
        if (known.TryGetValue(id, out var done)) return done;
        var a = Split(e.Args);
        var parent = Placement(all, Ref(a[0]), known, depth + 1);
        var own = a.Count > 1 ? Axis(all, Ref(a[1])) : identity;
        // parent * own
        var m = new double[12];
        for (int c = 0; c < 3; c++)
            for (int r = 0; r < 3; r++)
                m[c * 3 + r] = parent[r] * own[c * 3] + parent[3 + r] * own[c * 3 + 1] + parent[6 + r] * own[c * 3 + 2];
        var o = Apply(parent, [own[9], own[10], own[11]]);
        m[9] = o[0]; m[10] = o[1]; m[11] = o[2];
        known[id] = m;
        return m;
    }

    private static double[] Axis(Dictionary<int, Entity> all, int id)
    {
        double[] m = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        if (id < 0 || !all.TryGetValue(id, out var e) || !e.Type.StartsWith("IFCAXIS2PLACEMENT", StringComparison.Ordinal)) return m;
        var a = Split(e.Args);
        double[] V(int i, double[] fallback)
        {
            if (i >= a.Count || Ref(a[i]) < 0 || !all.TryGetValue(Ref(a[i]), out var d)) return fallback;
            var n = Numbers(d.Args);
            return n.Count >= 2 ? [n[0], n[1], n.Count > 2 ? n[2] : 0] : fallback;
        }
        var o = V(0, [0, 0, 0]);
        double[] z, x;
        if (e.Type == "IFCAXIS2PLACEMENT2D") { z = [0, 0, 1]; x = V(1, [1, 0, 0]); }
        else { z = Unit(V(1, [0, 0, 1])); x = V(2, [1, 0, 0]); }
        // x made square to z, y = z cross x
        double dot = x[0] * z[0] + x[1] * z[1] + x[2] * z[2];
        x = Unit([x[0] - dot * z[0], x[1] - dot * z[1], x[2] - dot * z[2]]);
        double[] y = [z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0]];
        return [x[0], x[1], x[2], y[0], y[1], y[2], z[0], z[1], z[2], o[0], o[1], o[2]];
    }

    private static double[] Unit(double[] v)
    {
        double n = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        return n < 1e-12 ? [1, 0, 0] : [v[0] / n, v[1] / n, v[2] / n];
    }

    private static double[] Apply(double[] m, double[] p) =>
    [
        m[0] * p[0] + m[3] * p[1] + m[6] * p[2] + m[9],
        m[1] * p[0] + m[4] * p[1] + m[7] * p[2] + m[10],
        m[2] * p[0] + m[5] * p[1] + m[8] * p[2] + m[11],
    ];

    /// <summary>Metres per length unit of the file.</summary>
    private static double LengthUnit(Dictionary<int, Entity> all)
    {
        var assignment = all.Values.FirstOrDefault(e => e.Type == "IFCUNITASSIGNMENT");
        if (assignment is null) return 1;
        foreach (var id in Refs(assignment.Args))
        {
            if (!all.TryGetValue(id, out var u) || !u.Args.Contains(".LENGTHUNIT.")) continue;
            if (u.Type == "IFCSIUNIT") return Si(u.Args);
            if (u.Type == "IFCCONVERSIONBASEDUNIT")
            {
                // (Dimensions, UnitType, Name, ConversionFactor -> IFCMEASUREWITHUNIT(value, unit))
                var a = Split(u.Args);
                if (a.Count > 3 && all.TryGetValue(Ref(a[3]), out var mw))
                {
                    var b = Split(mw.Args);
                    double value = Numbers(b[0]).FirstOrDefault();
                    double basis = b.Count > 1 && all.TryGetValue(Ref(b[1]), out var si) && si.Type == "IFCSIUNIT" ? Si(si.Args) : 1;
                    if (value > 0) return value * basis;
                }
            }
        }
        return 1;
    }

    private static double Si(string args)
    {
        if (args.Contains(".MILLI.")) return 0.001;
        if (args.Contains(".CENTI.")) return 0.01;
        if (args.Contains(".DECI.")) return 0.1;
        if (args.Contains(".KILO.")) return 1000;
        return 1;
    }

    // ---------------- the text ----------------

    /// <summary>Every statement of the file: "#12= IFCWALL(...);" gives (12, "IFCWALL", "..."); header lines give id -1.</summary>
    private static IEnumerable<(int Id, string Type, int At, int Length)> Statements(string text)
    {
        int i = 0, n = text.Length;
        while (i < n)
        {
            // one statement: up to the ';' outside quotes
            int start = i;
            bool quote = false;
            while (i < n)
            {
                char c = text[i];
                if (c == '\'') quote = !quote;
                else if (c == ';' && !quote) break;
                else if (!quote && c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = close < 0 ? n : close + 1;
                }
                i++;
            }
            if (i >= n) yield break;
            int end = i++;
            int open = text.IndexOf('(', start, end - start);
            if (open < 0) continue;
            int close2 = text.LastIndexOf(')', end, end - open);
            if (close2 < 0) continue;
            var head = text.Substring(start, open - start);
            int cut = head.LastIndexOf("*/", StringComparison.Ordinal);
            if (cut >= 0) head = head.Substring(cut + 2);
            head = head.Trim();
            int id = -1;
            if (head.StartsWith("#", StringComparison.Ordinal))
            {
                int eq = head.IndexOf('=');
                if (eq < 0 || !int.TryParse(head.Substring(1, eq - 1).Trim(), NumberStyles.None, Inv, out id)) continue;
                head = head.Substring(eq + 1).Trim();
            }
            yield return (id, head.ToUpperInvariant(), open + 1, close2 - open - 1);
        }
    }

    /// <summary>The arguments at the top level, split at commas outside quotes and brackets.</summary>
    private static List<string> Split(string args)
    {
        var list = new List<string>();
        int depth = 0, start = 0;
        bool quote = false;
        for (int i = 0; i < args.Length; i++)
        {
            char c = args[i];
            if (c == '\'') quote = !quote;
            else if (quote) continue;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0) { list.Add(args.Substring(start, i - start).Trim()); start = i + 1; }
        }
        list.Add(args.Substring(start).Trim());
        return list;
    }

    private static string? Unquote(string s)
    {
        s = s.Trim();
        return s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'' ? s.Substring(1, s.Length - 2).Replace("''", "'") : null;
    }

    private static IEnumerable<string> Strings(string args)
    {
        int i = 0;
        while ((i = args.IndexOf('\'', i)) >= 0)
        {
            int j = args.IndexOf('\'', i + 1);
            if (j < 0) yield break;
            yield return args.Substring(i + 1, j - i - 1);
            i = j + 1;
        }
    }

    private static int Ref(string s)
    {
        s = s.Trim();
        return s.Length > 1 && s[0] == '#' && int.TryParse(s.Substring(1), NumberStyles.None, Inv, out int id) ? id : -1;
    }

    private static IEnumerable<int> Refs(string s)
    {
        bool quote = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\'') quote = !quote;
            if (quote || s[i] != '#') continue;
            int j = i + 1, v = 0;
            while (j < s.Length && s[j] >= '0' && s[j] <= '9') { v = v * 10 + (s[j] - '0'); j++; }
            if (j > i + 1) yield return v;
            i = j - 1;
        }
    }

    private static double Number(string s)
    {
        var n = Numbers(s);
        return n.Count > 0 ? n[0] : 0;
    }

    /// <summary>The numbers of an argument list such as "((1.,2.5E-3,0.))".</summary>
    private static List<double> Numbers(string s)
    {
        var list = new List<double>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\'') { int q = s.IndexOf('\'', i + 1); i = q < 0 ? s.Length : q + 1; continue; }
            if (c == '#') { i++; while (i < s.Length && char.IsDigit(s[i])) i++; continue; }
            if (char.IsLetter(c) || c == '_') { while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++; continue; }
            if (char.IsDigit(c) || c == '-' || c == '+' || c == '.')
            {
                int j = i + 1;
                while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '.' || s[j] == 'E' || s[j] == 'e' || ((s[j] == '-' || s[j] == '+') && (s[j - 1] == 'E' || s[j - 1] == 'e')))) j++;
                if (double.TryParse(s.Substring(i, j - i), NumberStyles.Float, Inv, out double v)) list.Add(v);
                i = j;
                continue;
            }
            i++;
        }
        return list;
    }
}
