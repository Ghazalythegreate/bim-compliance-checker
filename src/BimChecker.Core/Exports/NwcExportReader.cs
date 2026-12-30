using System.Globalization;
using System.Text;

namespace BimChecker.Core.Exports;

/// <summary>
/// Reads the Civil 3D objects of an NWC and the values Civil 3D wrote for each of them: name, layer, a pipe's two ends
/// with their levels and its sizes, a structure's position, rim and sump. The NWC format is not published: the file is
/// a row of packed (zlib) blocks; in them every property is written as its number, its name the first time it is used,
/// a type and the value, and each object's properties end with its entity handle. The shapes themselves are not read.
/// A file that does not look as expected is refused, so nothing is concluded from a guess.
/// </summary>
public static class NwcExportReader
{
    /// <summary>Larger files are not read: reading holds the whole file in memory inside Civil 3D.</summary>
    public const long MaxBytes = 400L * 1024 * 1024;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    /// <summary>Marks a property that belongs to a property set, in the reader's own list.</summary>
    private const char SetMark = '\u0001';

    // "Entity handle" property: no name (-1), one value, type 0x73, flag, then the handle as 8 bytes (4 zero bytes before it when aligned).
    private static readonly byte[] Mark = { 0xff, 0xff, 0xff, 0xff, 0x01, 0x00, 0x00, 0x00, 0x73, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };

    public static ExportFile Read(string path)
    {
        byte[] data;
        try
        {
            long size = new FileInfo(path).Length;
            if (size > MaxBytes) return ExportFile.Failed(path, ExportFile.Nwc, $"The NWC is {size / 1024 / 1024} MB, more than the {MaxBytes / 1024 / 1024} MB this check reads inside Civil 3D.");
            data = File.ReadAllBytes(path);
        }
        catch (Exception ex) { return ExportFile.Failed(path, ExportFile.Nwc, "The NWC could not be opened: " + ex.Message); }
        var file = Read(data);
        file.Path = path;
        return file;
    }

    public static ExportFile Read(byte[] data)
    {
        var file = new ExportFile { Kind = ExportFile.Nwc };
        var names = new Dictionary<uint, string>();
        var sets = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>();
        var raw = new List<(string Handle, Dictionary<string, object> Props)>();
        int blocks = 0;
        // One packed block after the other; each is read and let go, so only one is held at a time.
        for (int i = 0; i + 6 < data.Length;)
        {
            if (data[i] == 0x78 && Inflate.Zlib(data, i, out int end) is { } block)
            {
                blocks++;
                Block(block, names, raw, sets);
                i = end;
            }
            else i++;
        }
        if (blocks == 0) { file.Error = "This NWC could not be read: it is not built the way Civil 3D's NWC export builds it."; return file; }

        // Metres per drawing unit: the unit Civil 3D printed after a pipe's point ("(247897.5866m,...").
        double unit = 1;
        foreach (var (_, p) in raw)
            if (p.TryGetValue("Geometry:Start Point", out var sp) && sp is string s && Point(s, out _, out double u)) { unit = u; break; }

        foreach (var (handle, p) in raw)
        {
            // The object's class ("AeccDbPipe") is among its properties. A layer has a handle too, but no class.
            var type = Text(p, "Information:General Object Type");
            if (type is null || !LooksLikeClass(type)) type = p.Values.OfType<string>().Select(x => x.Trim()).FirstOrDefault(LooksLikeClass);
            if (type is null) continue;
            if (!seen.Add(handle)) continue;
            var o = new ExportObject { Handle = handle, Type = type, Name = Text(p, "Information:Name"), Layer = Text(p, "General:Layer name") ?? Text(p, "Layer") };
            o.Values = Values(p, unit);
            // The fields of the property sets ("Classification Parameters|Uniclass_2015_Pr_Code").
            o.Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in p)
                if (kv.Key.Length > 1 && kv.Key[0] == SetMark) o.Data[kv.Key.Substring(1)] = kv.Value is double d ? d.ToString("0.######", Inv) : (kv.Value as string ?? "").Trim();
            file.Objects.Add(o);
        }
        if (file.Objects.Count == 0)
        {
            file.Error = "This NWC could not be read: no Civil 3D object ids were found in it. It may come from another program, or the export option that keeps entity handles (\"Convert entity handles\") was off.";
            return file;
        }
        file.HasHandles = true;
        return file;
    }

    private static bool LooksLikeClass(string s) => s.Length >= 6 && s.Contains("Db") && (s.StartsWith("Ae", StringComparison.Ordinal) || s.StartsWith("Ac", StringComparison.Ordinal)) && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string? Text(Dictionary<string, object> p, string name) => p.TryGetValue(name, out var v) && v is string s && s.Trim().Length > 0 ? s.Trim() : null;
    private static double? Number(Dictionary<string, object> p, string name) => p.TryGetValue(name, out var v) && v is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? d : null;

    /// <summary>The values of a pipe or a structure, in metres; null for any other object.</summary>
    private static PartValues? Values(Dictionary<string, object> p, double unit)
    {
        var v = new PartValues { PartSize = Text(p, "General:Part Size Name") };
        // A pipe: the ends as numbers (full precision) when they are there, else the printed points.
        double? sx = Number(p, "Geometry:Pipe Start Easting"), sy = Number(p, "Geometry:Pipe Start Northing"), sz = Number(p, "Geometry:Start Centerline Elevation");
        double? ex = Number(p, "Geometry:Pipe End Easting"), ey = Number(p, "Geometry:Pipe End Northing"), ez = Number(p, "Geometry:End Centerline Elevation");
        if (sx is not null && sy is not null && ex is not null && ey is not null)
        {
            v.Start = sz is null ? [sx.Value * unit, sy.Value * unit] : [sx.Value * unit, sy.Value * unit, sz.Value * unit];
            v.End = ez is null ? [ex.Value * unit, ey.Value * unit] : [ex.Value * unit, ey.Value * unit, ez.Value * unit];
        }
        else if (Text(p, "Geometry:Start Point") is { } a && Text(p, "Geometry:End Point") is { } b && Point(a, out var pa, out _) && Point(b, out var pb, out _))
        {
            v.Start = pa;
            v.End = pb;
        }
        if (v.IsPipe)
        {
            v.Outer = Length(Text(p, "General:Outer Diameter or Width"));
            v.Inner = Length(Text(p, "General:Inner Diameter or Width"));
            // A box section also carries its height; on a round pipe the property is not there or equals the diameter.
            if (Length(Text(p, "General:Outer Height")) is { } height && v.Outer is { } width && Math.Abs(height - width) > 0.0005) v.OuterHeight = height;
            return v;
        }
        double? x = Number(p, "Geometry:Structure Easting"), y = Number(p, "Geometry:Structure Northing");
        if (x is null || y is null) return null;
        v.At = [x.Value * unit, y.Value * unit];
        v.Rim = Number(p, "Insertion Rim Behavior:Insertion Rim Elevation") * unit;
        v.Sump = Number(p, "Sump Behavior:Sump Elevation") * unit;
        return v;
    }

    /// <summary>"(247897.5866m,2714466.2090m,3.1090m)" in metres, and the metres per unit of what was printed.</summary>
    public static bool Point(string s, out double[] point, out double unit)
    {
        point = [];
        unit = 1;
        s = s.Trim();
        if (s.Length < 5 || s[0] != '(' || s[s.Length - 1] != ')') return false;
        var parts = s.Substring(1, s.Length - 2).Split(',');
        if (parts.Length != 3) return false;
        var p = new double[3];
        for (int k = 0; k < 3; k++)
        {
            if (!Measure(parts[k], out double value, out double u)) return false;
            p[k] = value * u;
            unit = u;
        }
        point = p;
        return true;
    }

    /// <summary>"1600.000mm", "0.870m" in metres; null when the unit is not one this check knows.</summary>
    public static double? Length(string? s) => s is not null && Measure(s, out double v, out double u) ? v * u : null;

    private static bool Measure(string s, out double value, out double unit)
    {
        value = 0;
        unit = 1;
        s = s.Trim();
        int n = s.Length;
        while (n > 0 && !(char.IsDigit(s[n - 1]) || s[n - 1] == '.')) n--;
        var word = s.Substring(n).Trim().ToLowerInvariant();
        switch (word)
        {
            case "m": unit = 1; break;
            case "mm": unit = 0.001; break;
            case "cm": unit = 0.01; break;
            case "km": unit = 1000; break;
            case "ft": case "'": unit = 0.3048; break;
            case "in": case "\"": unit = 0.0254; break;
            default: return false;
        }
        return double.TryParse(s.Substring(0, n).Replace(",", ""), NumberStyles.Float, Inv, out value);
    }

    /// <summary>
    /// The properties of one block. A property is written as [number][0x34][name][inner name][type][value] the first
    /// time and as [1][number][type][value] after that; type 4 is text, type 1 a number (on an 8 byte boundary).
    /// </summary>
    private static void Block(byte[] d, Dictionary<uint, string> names, List<(string, Dictionary<string, object>)> objects, HashSet<string> sets)
    {
        var current = new Dictionary<string, object>(StringComparer.Ordinal);
        int n = d.Length, i = 0;
        // The group the next properties belong to ("Classification Parameters"), and whether a group's header comes next.
        string? category = null;
        bool header = false;
        while (i + 12 <= n)
        {
            if (d[i] == 0xff && Starts(d, i, Mark))
            {
                int at = i + Mark.Length;
                if (at + 12 <= n && BitConverter.ToUInt32(d, at) == 0) at += 4;
                if (at + 8 > n) break;
                ulong handle = BitConverter.ToUInt64(d, at);
                if (handle != 0 && handle <= 0xFFFFFFFFFFFF)
                {
                    objects.Add((handle.ToString("X"), current));
                    current = new Dictionary<string, object>(StringComparer.Ordinal);
                    category = null;
                }
                i = at + 8;
                continue;
            }
            uint a = BitConverter.ToUInt32(d, i), b = BitConverter.ToUInt32(d, i + 4), c = BitConverter.ToUInt32(d, i + 8);
            // A group of properties starts with [number]['V'][-1], then its name and class the first time
            // ([number][0x34][name][class][count]) or [1][number][0][count] after that. A property set's class is AecDbPropertySet.
            if (b == 0x56 && c == 0xffffffff) { header = true; category = null; i += 12; continue; }
            if (header)
            {
                header = false;
                if (b == 0x34 && c > 0 && c <= 120 && i + 12 + c <= n && Printable(d, i + 12, (int)c, false))
                {
                    int k = i + 12 + (((int)c + 3) & ~3);
                    if (k + 4 <= n)
                    {
                        uint c2 = BitConverter.ToUInt32(d, k);
                        if (c2 > 0 && c2 <= 120 && k + 4 + c2 <= n && Printable(d, k + 4, (int)c2, true))
                        {
                            category = Encoding.ASCII.GetString(d, i + 12, (int)c);
                            names[a] = category;
                            if (Encoding.ASCII.GetString(d, k + 4, (int)c2).TrimEnd('\0') == "AecDbPropertySet") sets.Add(category);
                            i = k + 4 + (((int)c2 + 3) & ~3) + 4;
                            continue;
                        }
                    }
                }
                else if (a == 1 && c == 0 && names.TryGetValue(b, out var again)) { category = again; i += 16; continue; }
            }
            string? name = null;
            int j = -1;
            if (b == 0x34 && c > 0 && c <= 120 && i + 12 + c <= n && Printable(d, i + 12, (int)c, false))
            {
                int k = i + 12 + (((int)c + 3) & ~3);
                if (k + 4 <= n)
                {
                    uint c2 = BitConverter.ToUInt32(d, k);
                    if (c2 > 0 && c2 <= 120 && k + 4 + c2 <= n && Printable(d, k + 4, (int)c2, true))
                    {
                        name = Encoding.ASCII.GetString(d, i + 12, (int)c);
                        names[a] = name;
                        j = k + 4 + (((int)c2 + 3) & ~3);
                    }
                }
            }
            else if (a == 1 && names.TryGetValue(b, out var known)) { name = known; j = i + 8; }
            if (name is null || j < 0 || j + 4 > n) { i++; continue; }

            uint type = BitConverter.ToUInt32(d, j);
            j += 4;
            object? value = null;
            if (type == 4 && j + 4 <= n)
            {
                uint len = BitConverter.ToUInt32(d, j);
                if (len <= 4000 && j + 4 + len <= n)
                {
                    value = Latin1(d, j + 4, (int)len).TrimEnd('\0');
                    j = j + 4 + (((int)len + 3) & ~3);
                }
            }
            else if (type == 1)
            {
                if (j % 8 != 0) j += 4;
                if (j + 8 <= n) { value = BitConverter.ToDouble(d, j); j += 8; }
            }
            if (value is null) { i++; continue; }
            if (!current.ContainsKey(name)) current[name] = value;
            if (category is not null && sets.Contains(category)) current[SetMark + category + "|" + name] = value;
            i = j;
        }
    }

    private static string Latin1(byte[] d, int at, int len)
    {
        var chars = new char[len];
        for (int k = 0; k < len; k++) chars[k] = (char)d[at + k];
        return new string(chars);
    }

    private static bool Printable(byte[] d, int at, int len, bool zeroEnd)
    {
        for (int k = 0; k < len; k++)
        {
            byte x = d[at + k];
            if (x >= 32 && x < 127) continue;
            if (zeroEnd && x == 0 && k == len - 1) continue;
            return false;
        }
        return true;
    }

    private static bool Starts(byte[] hay, int at, byte[] needle)
    {
        if (at + needle.Length > hay.Length) return false;
        for (int k = 0; k < needle.Length; k++) if (hay[at + k] != needle[k]) return false;
        return true;
    }
}
