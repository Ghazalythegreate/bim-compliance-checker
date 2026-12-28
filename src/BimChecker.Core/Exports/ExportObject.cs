namespace BimChecker.Core.Exports;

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
