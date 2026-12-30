using System.Text.RegularExpressions;
using BimChecker.Core.Registers;

// The files in this folder are also compiled into the add-in that applies the fixes (src/BimFix.Civil3D), which has no
// other DLL beside it: nothing here may use the rest of the checker, except the small Excel reader and writer.
namespace BimChecker.Core.Fixes;

/// <summary>The kinds of fix the tool can make, as written in the Excel.</summary>
public static class FixKinds
{
    public const string Name = "Object name", Layer = "Layer", Uniclass = "Uniclass", Ifc = "IFC", Cobie = "COBie", Other = "Parameter";
    public static string OfField(string field) =>
        field.StartsWith("Uniclass", StringComparison.OrdinalIgnoreCase) ? Uniclass
        : field.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase) || field.StartsWith("Clash", StringComparison.OrdinalIgnoreCase) ? Ifc
        : field.StartsWith("COBie", StringComparison.OrdinalIgnoreCase) ? Cobie : Other;
}

/// <summary>What a new value has to follow. Written by the checker in a hidden sheet, so the tool needs no rule files.</summary>
public sealed class FixRules
{
    public string Model { get; set; } = "";
    public string? NamePattern { get; set; }
    public string NameSource { get; set; } = "the object naming convention";
    /// <summary>Type codes allowed per kind of object: "Alignment" -> M, FL, FR.</summary>
    public Dictionary<string, List<string>> Types { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Disciplines { get; } = [];
    public List<string> Statuses { get; } = [];
    public HashSet<string> Layers { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The Uniclass codes of the project LOIN Matrix with their titles.</summary>
    public Dictionary<string, string> Codes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<(string Key, string Value)> Lines()
    {
        yield return ("format", "1");
        yield return ("model", Model);
        if (NamePattern is not null) yield return ("namePattern", NamePattern);
        yield return ("nameSource", NameSource);
        foreach (var t in Types) yield return ("type", t.Key + "=" + string.Join(",", t.Value));
        foreach (var d in Disciplines) yield return ("discipline", d);
        foreach (var s in Statuses) yield return ("status", s);
        foreach (var l in Layers) yield return ("layer", l);
        foreach (var c in Codes) yield return ("code", c.Key + "=" + c.Value);
    }

    public void Read(string key, string value)
    {
        int cut = value.IndexOf('=');
        switch (key)
        {
            case "format": if (value != "1") throw new InvalidDataException("This Excel was made by a newer version of the checker. Install the newer version of this tool."); break;
            case "model": Model = value; break;
            case "namePattern": NamePattern = value; break;
            case "nameSource": NameSource = value; break;
            case "type" when cut > 0: Types[value.Substring(0, cut)] = [.. value.Substring(cut + 1).Split(',')]; break;
            case "discipline": Disciplines.Add(value); break;
            case "status": Statuses.Add(value); break;
            case "layer": Layers.Add(value); break;
            case "code" when cut > 0: Codes[value.Substring(0, cut)] = value.Substring(cut + 1); break;
        }
    }

    /// <summary>Why this object name cannot be given; null when it can.</summary>
    public string? NameProblem(string kind, string name)
    {
        if (name.IndexOfAny("<>/\\\":;?*|,=`".ToCharArray()) >= 0) return "The name has a character Civil 3D does not allow.";
        if (NamePattern is null) return null;
        if (!Regex.IsMatch(name, NamePattern)) return $"The name does not follow {NameSource}.";
        if (Types.TryGetValue(kind, out var types) && name.Split('_') is { Length: > 2 } p && !types.Contains(p[2]))
            return $"'{p[2]}' is not the type code of this kind of object (use {string.Join(" or ", types)}).";
        return null;
    }

    // The structure of the layer guide, as in LayerAdvisor.
    private static readonly Regex LayerName = new(@"^[A-Z0-9]{1,2}-[A-Z0-9~&]{3,4}(-[A-Z0-9~&]{1,8}){0,3}$", RegexOptions.IgnoreCase);

    public string? LayerProblem(string name)
    {
        if (name.IndexOfAny("<>/\\\":;?*|,=`".ToCharArray()) >= 0) return "The layer name has a character AutoCAD does not allow.";
        if (Layers.Contains(name) || Disciplines.Count == 0) return null;
        if (!LayerName.IsMatch(name)) return "The layer name is not built as in the layer guide: Discipline-Major-Minor-Minor-Status.";
        var p = name.Split('-');
        if (!Disciplines.Contains(p[0], StringComparer.OrdinalIgnoreCase)) return $"'{p[0]}' is not a discipline of the layer guide.";
        var last = p[p.Length - 1];
        if (p.Length > 2 && last.Length == 1 && Statuses.Count > 0 && !Statuses.Contains(last, StringComparer.OrdinalIgnoreCase)) return $"'{last}' is not a status of the layer guide ({string.Join(", ", Statuses)}).";
        return null;
    }

    public string? ValueProblem(string field, string value)
    {
        if (Codes.Count == 0 || !field.StartsWith("Uniclass", StringComparison.OrdinalIgnoreCase)) return null;
        if (field.IndexOf("_SL_", StringComparison.OrdinalIgnoreCase) >= 0) return null;
        if (field.EndsWith("Code", StringComparison.OrdinalIgnoreCase)) return Codes.ContainsKey(value) ? null : $"The code {value} is not in the project LOIN Matrix.";
        if (field.EndsWith("Title", StringComparison.OrdinalIgnoreCase)) return Codes.Values.Any(t => Same(t, value)) ? null : "The title is not one of the project LOIN Matrix.";
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(Regex.Replace(a.Trim(), @"\s+", " "), Regex.Replace(b.Trim(), @"\s+", " "), StringComparison.OrdinalIgnoreCase);
}

/// <summary>One row of the sheet "Fixes to apply".</summary>
public sealed class FixRow
{
    public int No { get; set; }
    public string What { get; set; } = "";
    /// <summary>Kind of object in plain words ("Alignment", "Pipe").</summary>
    public string Object { get; set; } = "";
    public string Name { get; set; } = "";
    public string Field { get; set; } = "";
    public string Now { get; set; } = "";
    public string New { get; set; } = "";
    public string Tick { get; set; } = "";
    public string Id { get; set; } = "";
    public bool Ticked => FixWorkbook.IsYes(Tick);
}

/// <summary>Reads the sheet "Fixes to apply" that the modeler ticked.</summary>
public sealed class FixWorkbook
{
    public const string SheetName = "Fixes to apply", DataSheet = "Fix data";
    public const string Empty = "(empty)", Absent = "(not there)";
    public static readonly string[] Headers = ["No", "What", "Object", "Name", "Network", "Field", "Value now", "New value", "Apply?", "Why", "To check or fill in", "Id in Civil 3D"];

    public FixRules Rules { get; } = new();
    public List<FixRow> Rows { get; } = [];
    /// <summary>Ticks that are neither yes nor no, so nobody thinks they were taken.</summary>
    public List<FixRow> Unclear => Rows.Where(r => !r.Ticked && !IsNo(r.Tick)).ToList();

    public static bool IsYes(string s) => s.Trim().ToLowerInvariant() is "yes" or "y" or "x" or "ok" or "true" or "1" or "\u2713" or "\u2714" or "\u2611" or "\u2705";
    private static bool IsNo(string s) => s.Trim().ToLowerInvariant() is "" or "no" or "n" or "false" or "0" or "-" or "\u2610" or "\u2717" or "\u2718";

    public static FixWorkbook Read(string path)
    {
        var sheets = XlsxTable.SheetNames(path);
        if (!sheets.Contains(SheetName)) throw new InvalidDataException($"This Excel has no sheet '{SheetName}'. Use the findings Excel of checker version 10.7 or later, of a model with something to fix.");
        if (!sheets.Contains(DataSheet)) throw new InvalidDataException($"The hidden sheet '{DataSheet}' is missing from this Excel, so the tool cannot see which model it belongs to. Use the Excel as the checker made it.");
        var w = new FixWorkbook();
        foreach (var r in XlsxTable.Read(path, DataSheet)) if (r.Count >= 2) w.Rules.Read(r[0], r[1]);
        if (w.Rules.Model.Length == 0) throw new InvalidDataException("The Excel does not say which model it belongs to.");

        var table = XlsxTable.Read(path, SheetName);
        int head = table.FindIndex(r => r.Contains("New value") && r.Contains("Apply?"));
        if (head < 0) throw new InvalidDataException($"The header row of the sheet '{SheetName}' is missing.");
        // By the header text: columns may have been moved or hidden, or a column added.
        var at = Headers.ToDictionary(h => h, h => table[head].FindIndex(c => c.Trim() == h));
        foreach (var need in new[] { "What", "Field", "Value now", "New value", "Apply?", "Id in Civil 3D" })
            if (at[need] < 0) throw new InvalidDataException($"The column '{need}' is missing from the sheet '{SheetName}'.");
        for (int i = head + 1; i < table.Count; i++)
        {
            string Cell(string h) => at[h] >= 0 && at[h] < table[i].Count ? table[i][at[h]].Trim() : "";
            if (Cell("Id in Civil 3D").Length == 0) continue;
            var now = Cell("Value now");
            w.Rows.Add(new FixRow
            {
                No = int.TryParse(Cell("No"), out var n) ? n : i - head, What = Cell("What"), Object = Cell("Object"), Name = Cell("Name"), Field = Cell("Field"),
                Now = now is Empty or Absent ? "" : now, New = Cell("New value"), Tick = Cell("Apply?"), Id = Cell("Id in Civil 3D"),
            });
        }
        return w;
    }

    /// <summary>The Excel belongs to this drawing: the same file name, whatever a download added to it (" (1)").</summary>
    public bool IsFor(string drawingFile) => string.Equals(Bare(drawingFile), Bare(Rules.Model), StringComparison.OrdinalIgnoreCase);

    private static string Bare(string file)
    {
        var name = file.Substring(file.LastIndexOfAny(['/', '\\']) + 1);
        return Regex.Replace(Regex.Replace(name, @"\.dwg$", "", RegexOptions.IgnoreCase), @"\s*\(\d+\)$", "").Trim();
    }
}
