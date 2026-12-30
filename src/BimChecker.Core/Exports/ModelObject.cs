namespace BimChecker.Core.Exports;

/// <summary>
/// One object of the model's model space, listed by the add-in so the exports can be compared with it.
/// Boxes are in metres, [x, y] or [x, y, z].
/// </summary>
public sealed class ModelObject
{
    /// <summary>AutoCAD handle in capital hex.</summary>
    public string Handle { get; set; } = "";
    /// <summary>The object's class as AutoCAD names it: "AECC_PIPE", "3DSOLID", "INSERT" (or "AeccDbPipe").</summary>
    public string Class { get; set; } = "";
    public string? Name { get; set; }
    public string? Layer { get; set; }
    /// <summary>Not shown: the object is invisible, or its layer is off or frozen. Exports take what is shown.</summary>
    public bool Hidden { get; set; }
    /// <summary>"layer C-STRM-PIPE is frozen".</summary>
    public string? HiddenWhy { get; set; }
    /// <summary>The part of the object that must lie inside its exported shape: a pipe's centre line, a structure's insertion point from sump to rim, a solid's own box.</summary>
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }
    /// <summary>How far the exported shape may reach beyond Min and Max: half the pipe's outer size, the structure's size. 0 for a true box.</summary>
    public double Slack { get; set; }
    /// <summary>The part's own values in Civil 3D: a pipe's ends, levels and sizes, a structure's position, rim and sump.</summary>
    public PartValues? Values { get; set; }
    /// <summary>
    /// The fields of the object's property sets as the model has them, "set|field" -> value
    /// ("Classification Parameters|Uniclass_2015_Pr_Code" -> "Pr_65_52"). Null when they were not read.
    /// </summary>
    public Dictionary<string, string>? Data { get; set; }
    /// <summary>For a pipe: its centre line in plan, [x1, y1, x2, y2], for the picture.</summary>
    public double[]? Line { get; set; }
}

public enum ModelObjectKind
{
    /// <summary>A real 3D object: expected in the exports.</summary>
    Physical,
    /// <summary>A Civil 3D surface.</summary>
    Surface,
    /// <summary>Lines, polylines, flat blocks: 2D work.</summary>
    Flat,
    /// <summary>Alignments, profiles, labels, views, assemblies: design aids, not model objects.</summary>
    NotModel,
    /// <summary>Not an object at all (a layer or another table entry).</summary>
    NotGraphic,
}

public static class ModelObjects
{
    private static readonly string[] NotModelWords =
    {
        "LABEL", "TABLE", "VIEW", "BAND", "PROFILE", "ALIGNMENT", "SAMPLE", "SECTION", "PARCEL", "ASSEMBLY", "CONNECTOR", "INTERFERENCE",
        "CATCHMENT", "TEXT", "DIMENSION", "LEADER", "HATCH", "IMAGE", "WIPEOUT", "POINT", "GRADING", "SITE", "MATCHLINE", "SHEET", "LEGEND",
        "ATTDEF", "TOLERANCE", "OLE2FRAME", "UNDERLAY", "CAMERA", "XLINE", "VIEWPORT",
    };
    private static readonly string[] PhysicalWords = { "PIPE", "STRUCTURE", "FITTING", "APPURTENANCE", "3DSOLID", "SOLID3D", "BODY", "CORRIDOR", "MESH", "SURFACE", "FACE", "BRIDGE" };
    private static readonly string[] FlatWords = { "LINE", "ARC", "CIRCLE", "ELLIPSE", "SOLID", "TRACE", "SHAPE", "REGION", "RAY" };

    public static string Normal(string cls) => (cls ?? "").ToUpperInvariant().Replace("_", "").Replace(" ", "");

    public static ModelObjectKind KindOf(ModelObject o)
    {
        var c = Normal(o.Class);
        if (c is "LAYER" or "BLOCKRECORD" or "BLOCKTABLERECORD" or "LAYERTABLERECORD" or "ACDBLAYERTABLERECORD" or "ACDBBLOCKTABLERECORD" or "") return ModelObjectKind.NotGraphic;
        bool civil = c.StartsWith("AECC", StringComparison.Ordinal);
        // "AECC_NETWORK" is the network itself (a container); its parts are pipes and structures.
        // Whatever Civil 3D calls it: a class that ends with "NETWORK" is the container, never a part.
        if (civil && c.EndsWith("NETWORK", StringComparison.Ordinal)) return ModelObjectKind.NotModel;
        if (NotModelWords.Any(c.Contains)) return ModelObjectKind.NotModel;
        if (civil && c.Contains("SURFACE")) return ModelObjectKind.Surface;
        if (civil && c.Contains("FEATURELINE")) return ModelObjectKind.Flat;
        if (PhysicalWords.Any(c.Contains)) return ModelObjectKind.Physical;
        if (c is "INSERT" or "BLOCKREFERENCE" or "ACDBBLOCKREFERENCE" or "MINSERTBLOCK")
            return Height(o) > 0.01 ? ModelObjectKind.Physical : ModelObjectKind.Flat;
        if (FlatWords.Any(c.Contains)) return ModelObjectKind.Flat;
        return ModelObjectKind.NotModel;
    }

    public static bool IsNetworkPart(ModelObject o)
    {
        var c = Normal(o.Class);
        return KindOf(o) == ModelObjectKind.Physical && (c.Contains("PIPE") || c.Contains("STRUCTURE") || c.Contains("FITTING") || c.Contains("APPURTENANCE"));
    }

    /// <summary>A corridor: its exports are solids made from it, so it is not compared one to one.</summary>
    public static bool IsCorridor(ModelObject o) => Normal(o.Class).Contains("CORRIDOR") && KindOf(o) == ModelObjectKind.Physical;

    private static double Height(ModelObject o) => o.Min is { Length: > 2 } && o.Max is { Length: > 2 } ? o.Max[2] - o.Min[2] : 0;

    /// <summary>"pipe", "structure", "road subassembly", "3D solid"...</summary>
    public static string Word(string cls)
    {
        var c = Normal(cls);
        foreach (var p in new[] { "AECCDB", "AECC", "AECDB", "AEC", "ACDB" })
            if (c.StartsWith(p, StringComparison.Ordinal)) { c = c.Substring(p.Length); break; }
        return c switch
        {
            "PIPE" => "pipe",
            "STRUCTURE" => "structure",
            "PRESSUREPIPE" => "pressure pipe",
            "PRESSUREFITTING" => "pressure fitting",
            "PRESSUREAPPURTENANCE" => "pressure appurtenance",
            "3DSOLID" or "SOLID3D" => "3D solid",
            "SUBASSEMBLY" => "road subassembly",
            "ASSEMBLY" => "road assembly",
            "TINSURFACE" or "SURFACETIN" or "GRIDSURFACE" or "SURFACEGRID" or "TINVOLUMESURFACE" => "surface",
            "INSERT" or "BLOCKREFERENCE" => "block",
            "LWPOLYLINE" or "POLYLINE" or "POLYLINE2D" or "POLYLINE3D" => "polyline",
            "CORRIDOR" => "corridor",
            "" => "object",
            _ => c.ToLowerInvariant(),
        };
    }

    /// <summary>"pipe CO-85 on layer C-STRM-PIPE (id 53015BF)".</summary>
    public static string Describe(ModelObject o) =>
        Named(Word(o.Class), o.Name) + (string.IsNullOrWhiteSpace(o.Layer) ? "" : " on layer " + o.Layer) + " (id " + o.Handle + ")";

    /// <summary>The object without its layer: "pipe CO-86 (id 530159E)".</summary>
    public static string Short(ModelObject o) => Named(Word(o.Class), o.Name) + " (id " + o.Handle + ")";

    /// <summary>
    /// "pipe CO-86"; a name that itself starts with the word ("Pipe - (3498)", Civil 3D's default) is put in quotes, so it
    /// does not read "pipe Pipe - (3498)".
    /// </summary>
    public static string Named(string word, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return word;
        name = name!.Trim();
        return name.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? $"{word} \"{name}\"" : word + " " + name;
    }
}
