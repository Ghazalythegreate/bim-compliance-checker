namespace BimChecker.Core.Exports;

/// <summary>
/// The values that say where a network part is and how big it is, in metres. The model gives them from Civil 3D itself,
/// the NWC carries them as properties of each object, and from an IFC the ends and the outer size of a pipe are measured
/// on its body. A value that is not known is null and is then not compared.
/// </summary>
public sealed class PartValues
{
    /// <summary>A pipe's two ends on its centre line, [x, y, z] (or [x, y] when the level is not known).</summary>
    public double[]? Start { get; set; }
    public double[]? End { get; set; }
    /// <summary>Outer and inner diameter or width.</summary>
    public double? Outer { get; set; }
    public double? Inner { get; set; }
    /// <summary>A box section (rectangular pipe or duct): its outer height; then <see cref="Outer"/> is its outer width. Null on a round part.</summary>
    public double? OuterHeight { get; set; }
    /// <summary>A structure's position, [x, y].</summary>
    public double[]? At { get; set; }
    public double? Rim { get; set; }
    public double? Sump { get; set; }
    /// <summary>The part size as Civil 3D names it ("1,200 mm Concrete Pipe").</summary>
    public string? PartSize { get; set; }

    public bool IsPipe => Start is { Length: >= 2 } && End is { Length: >= 2 };
    public bool IsStructure => At is { Length: >= 2 };
}

/// <summary>One object found in an exported file (IFC or NWC). Boxes are in metres, [x, y, z].</summary>
public sealed class ExportObject
{
    /// <summary>The Civil 3D handle the export kept for this object, in capital hex ("52FF698"); null when it holds none.</summary>
    public string? Handle { get; set; }
    public string? Name { get; set; }
    /// <summary>IFC entity ("IFCBUILDINGELEMENTPROXY") or the Civil 3D class the NWC names ("AeccDbPipe").</summary>
    public string? Type { get; set; }
    public string? Layer { get; set; }
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }
    /// <summary>The box is the true box of the shape (made of points), not an estimate.</summary>
    public bool ExactBox { get; set; }
    /// <summary>No height at all, or only lines: a 2D object.</summary>
    public bool Flat { get; set; }
    /// <summary>Open faces only (no closed body).</summary>
    public bool SurfaceOnly { get; set; }
    /// <summary>Where it is and how big, when the export says so (NWC) or it could be measured (IFC pipe).</summary>
    public PartValues? Values { get; set; }
    /// <summary>
    /// The data fields the export carries for this object, by "property set:field" as the export names them
    /// ("Uniclass:Pr_Code" -> "Pr_65_52_63"). Null when the reader does not read them.
    /// </summary>
    public Dictionary<string, string>? Data { get; set; }
    /// <summary>Id in the export file itself (IFC GlobalId), for the Excel.</summary>
    public string? FileId { get; set; }
}

/// <summary>What was read from one exported file.</summary>
public sealed class ExportFile
{
    public const string Ifc = "IFC", Nwc = "NWC";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>"IFC2X3", "IFC4X3"... (IFC only).</summary>
    public string? Schema { get; set; }
    /// <summary>When the file says it was made (IFC header); else null.</summary>
    public DateTime? MadeAt { get; set; }
    /// <summary>The objects carry Civil 3D handles, so they can be matched one to one.</summary>
    public bool HasHandles { get; set; }
    /// <summary>The objects have boxes that can be compared with the model.</summary>
    public bool HasBoxes { get; set; }
    public List<ExportObject> Objects { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    /// <summary>Why the file could not be read; then there are no objects and nothing is concluded from it.</summary>
    public string? Error { get; set; }

    public static ExportFile Failed(string path, string kind, string why) => new() { Path = path, Kind = kind, Error = why };
}
