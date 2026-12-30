using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BimChecker.Core.Drawings;

/// <summary>
/// AutoCAD fields in title blocks. A field keeps the text it had when it was last updated; AutoCAD updates it when the
/// drawing is opened on screen, not when a program reads the file. A sheet copied from another one therefore still holds
/// the other sheet's number in the file, while people see the right one. This works the field out again from its code.
/// The drawing is never changed.
/// </summary>
public static class FieldText
{
    public sealed class Result
    {
        public string Text = "";
        /// <summary>False: a field could not be worked out, so <see cref="Text"/> is the saved text, which may be old.</summary>
        public bool Sure;
    }

    /// <param name="code">The text with its field codes, such as <c>%&lt;\AcVar ctab \f "%tc1"&gt;%-3</c>.</param>
    /// <param name="saved">The text saved in the file, used when a field cannot be worked out.</param>
    /// <param name="layout">The layout the title block is on.</param>
    /// <param name="path">The drawing file.</param>
    /// <param name="other">Works out any other field: gets its place among the fields of the text (from 0) and its code; null = cannot.</param>
    public static Result Resolve(string? code, string? saved, string layout, string path, Func<int, string, string?>? other = null)
    {
        var kept = new Result { Text = saved ?? "" };
        if (string.IsNullOrEmpty(code)) return kept;
        var sb = new StringBuilder();
        int at = 0, n = 0;
        while (true)
        {
            int start = code!.IndexOf("%<", at, StringComparison.Ordinal);
            if (start < 0) break;
            int end = End(code, start);
            if (end < 0) return kept;
            sb.Append(code, at, start - at);
            var inner = code.Substring(start + 2, end - start - 2);
            var value = Known(inner, layout, path) ?? other?.Invoke(n, inner);
            if (value is null || value.Contains("####")) return kept;
            sb.Append(value);
            n++;
            at = end + 2;
        }
        if (n == 0) return kept;
        sb.Append(code, at, code.Length - at);
        return new Result { Text = sb.ToString(), Sure = true };
    }

    /// <summary>Puts the codes of the inner fields in the place of their markers: <c>%&lt;\_FldIdx 0&gt;%-3</c> with its first child.</summary>
    public static string Expand(string code, IReadOnlyList<string> children) =>
        Regex.Replace(code, @"%<\\_FldIdx\s+(\d+)>%", m => int.TryParse(m.Groups[1].Value, out var i) && i < children.Count ? "%<" + children[i] + ">%" : m.Value);

    /// <summary>The place of the ">%" that closes the field opened at <paramref name="start"/>, or -1.</summary>
    private static int End(string s, int start)
    {
        int depth = 0;
        for (int i = start; i < s.Length - 1; i++)
        {
            if (s[i] == '%' && s[i + 1] == '<') { depth++; i++; }
            else if (s[i] == '>' && s[i + 1] == '%') { if (--depth == 0) return i; i++; }
        }
        return -1;
    }

    /// <summary>The fields a title block uses for its own number: the layout name, the file name, and DIESEL sums on them.</summary>
    private static string? Known(string code, string layout, string path)
    {
        code = code.Trim();
        var diesel = Regex.Match(code, @"^\\AcDiesel(?:\.[\d.]+)?\s+(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (diesel.Success) return Diesel(diesel.Groups[1].Value, layout, path);
        var m = Regex.Match(code, @"^\\AcVar(?:\.[\d.]+)?\s+(\w+)\s*(?:\\f\s+""([^""]*)"")?\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var format = m.Groups[2].Value;
        // Only the two formats we know exactly: letter case and the parts of a file name.
        if (Regex.Replace(format, @"%(tc|fn)\d", "").Length > 0) return null;
        string? text;
        switch (m.Groups[1].Value.ToLowerInvariant())
        {
            case "ctab": text = layout; break;
            case "filename":
                var parts = Regex.Match(format, @"%fn(\d)");
                text = parts.Success ? FileParts(path, parts.Groups[1].Value[0] - '0') : null;
                break;
            default: return null;
        }
        if (text is null) return null;
        var letters = Regex.Match(format, @"%tc(\d)");
        if (!letters.Success) return text;
        return letters.Groups[1].Value switch { "1" => text.ToUpperInvariant(), "2" => text.ToLowerInvariant(), _ => null };
    }

    /// <summary>1 = folder, 2 = name, 4 = extension, added up.</summary>
    private static string? FileParts(string path, int which)
    {
        int slash = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        var folder = slash < 0 ? "" : path.Substring(0, slash);
        var file = path.Substring(slash + 1);
        int dot = file.LastIndexOf('.');
        string name = dot < 0 ? file : file.Substring(0, dot), ext = dot < 0 ? "" : file.Substring(dot);
        return which switch { 1 => folder, 2 => name, 3 => path.Substring(0, slash + 1) + name, 6 => name + ext, 7 => path, _ => null };
    }

    // ---------------- DIESEL ----------------

    private static string? Diesel(string text, string layout, string path)
    {
        try { int i = 0; return Part(text, ref i, inCall: false, layout, path); }
        catch (FormatException) { return null; }
    }

    private static string Part(string s, ref int i, bool inCall, string layout, string path)
    {
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            if (s[i] == '$' && i + 1 < s.Length && s[i + 1] == '(') { i += 2; sb.Append(Call(s, ref i, layout, path)); continue; }
            if (s[i] == '"') { for (i++; i < s.Length && s[i] != '"'; i++) sb.Append(s[i]); i++; continue; }
            if (inCall && (s[i] == ',' || s[i] == ')')) break;
            sb.Append(s[i++]);
        }
        return sb.ToString();
    }

    private static string Call(string s, ref int i, string layout, string path)
    {
        var args = new List<string>();
        while (true)
        {
            args.Add(Part(s, ref i, inCall: true, layout, path).Trim());
            if (i >= s.Length) throw new FormatException();
            if (s[i++] == ')') break;
        }
        // Like AutoCAD: a text that starts with a number counts as that number ("19-2" is 19).
        double Number(string v) => Regex.Match(v, @"^\s*[-+]?\d+(\.\d+)?") is { Success: true } m ? double.Parse(m.Value, CultureInfo.InvariantCulture) : throw new FormatException();
        string Text(double v) => v == Math.Floor(v) && Math.Abs(v) < 1e9 ? ((long)v).ToString(CultureInfo.InvariantCulture) : throw new FormatException();
        switch (args[0].ToLowerInvariant())
        {
            case "getvar" when args.Count == 2:
                return args[1].ToLowerInvariant() switch
                {
                    "ctab" => layout, "dwgname" => FileParts(path, 6)!, "dwgprefix" => path.Substring(0, path.Length - FileParts(path, 6)!.Length), _ => throw new FormatException(),
                };
            case "substr" when args.Count is 3 or 4:
                int from = (int)Number(args[2]) - 1;
                if (from < 0) throw new FormatException();
                if (from >= args[1].Length) return "";
                return args[1].Substring(from, Math.Min(args.Count == 4 ? Math.Max(0, (int)Number(args[3])) : int.MaxValue, args[1].Length - from));
            case "strlen" when args.Count == 2: return Text(args[1].Length);
            case "upper" when args.Count == 2: return args[1].ToUpperInvariant();
            case "+" when args.Count > 1: return Text(args.Skip(1).Sum(Number));
            case "-" when args.Count > 1: return Text(args.Skip(2).Aggregate(Number(args[1]), (a, b) => a - Number(b)));
            default: throw new FormatException();
        }
    }
}
