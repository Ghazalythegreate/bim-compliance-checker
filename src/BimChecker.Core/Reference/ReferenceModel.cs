using System.Text.Json;

namespace BimChecker.Core.Reference;

/// <summary>
/// The geometry of one model, collected by the Civil 3D add-in ("Collect reference model") so the graphical check can
/// learn what good networks of each type look like. Read-only: collecting never changes the model.
/// Coordinates are drawing units (metres on HSR). Points are [x, y, z].
/// </summary>
public sealed class ReferenceModel
{
    public const string Format = "bim-reference-model";
    public const int CurrentVersion = 1;

    public string FormatName { get; set; } = Format;
    public int Version { get; set; } = CurrentVersion;
    public string FileName { get; set; } = "";
    public string? FilePath { get; set; }
    public string? ReadBy { get; set; }
    public DateTime ReadAt { get; set; } = DateTime.Now;
    /// <summary>When the model file was last saved, when known.</summary>
    public DateTime? SavedAt { get; set; }
    /// <summary>Drawing length unit, e.g. "Meters".</summary>
    public string? Units { get; set; }
    public string? CoordinateSystem { get; set; }

    /// <summary>What the person said about this model when saving it.</summary>
    public ReferenceExample Example { get; set; } = new();

    public List<RefNetwork> Networks { get; set; } = [];
    public List<RefPart> Parts { get; set; } = [];
    public List<RefAlignment> Alignments { get; set; } = [];
    public List<RefSurface> Surfaces { get; set; } = [];
    public List<RefBlock> Blocks { get; set; } = [];
    /// <summary>Plain linework in model space (lines, polylines, 3D polylines, feature lines), e.g. kerbs and road edges.</summary>
    public List<RefLine> Lines { get; set; } = [];
    /// <summary>Other 3D objects with only their extents (corridors, 3D solids).</summary>
    public List<RefBox> Boxes { get; set; } = [];
    /// <summary>Data references (objects that live in another drawing) and whether their source was found.</summary>
    public List<RefReference> References { get; set; } = [];
    /// <summary>What could not be read, or was cut short, in plain words.</summary>
    public List<string> Notes { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, Engine.ModelSnapshot.JsonOptions);
    public static ReferenceModel FromJson(string json) =>
        JsonSerializer.Deserialize<ReferenceModel>(json, Engine.ModelSnapshot.JsonOptions) ?? new ReferenceModel();

    public IEnumerable<RefPart> PartsOf(RefNetwork n) => Parts.Where(p => p.Network == n.Name && p.NetworkKind == n.Kind);
}

public sealed class ReferenceExample
{
    /// <summary>Nobody said whether the model is a good example: it is not used for learning.</summary>
    public const string NotSaid = "not-said";

    /// <summary>"approved" (a good example to learn from), "problems" (an example with known problems) or "not-said".</summary>
    public string Status { get; set; } = "approved";
    public string? Comment { get; set; }
    public string? CollectedBy { get; set; }
}

public sealed class RefReference
{
    /// <summary>Surface, Alignment, Profile, Pipe network, Pressure network or Corridor.</summary>
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The source drawing or object was not found, so what was read may be old or empty.</summary>
    public bool Broken { get; set; }
    /// <summary>The source has changed since the reference was last synchronised.</summary>
    public bool OutOfDate { get; set; }
}

public sealed class RefNetwork
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"gravity" (pipe network) or "pressure" (pressure network).</summary>
    public string Kind { get; set; } = "gravity";
    public int PartCount { get; set; }
    public string? ReferenceSurface { get; set; }
    public string? PartsList { get; set; }
    /// <summary>Network type id the checker suggested (see <see cref="NetworkTypes"/>), or null when it could not tell.</summary>
    public string? SuggestedType { get; set; }
    /// <summary>Why it suggested that type, or why it could not tell, in plain words.</summary>
    public string? SuggestedReason { get; set; }
    /// <summary>Power networks: "LV", "MV" or "HV" when a clue says so (one type for all; kept in case cover depth differs).</summary>
    public string? Voltage { get; set; }
    /// <summary>Network type confirmed by the person (the one that counts).</summary>
    public string? Type { get; set; }
}

public sealed class RefPart
{
    public string Id { get; set; } = "";
    /// <summary>Pipe, Structure, PressurePipe, PressureFitting or PressureAppurtenance.</summary>
    public string Kind { get; set; } = "";
    public string? Name { get; set; }
    public string? Layer { get; set; }
    public string Network { get; set; } = "";
    public string NetworkKind { get; set; } = "gravity";
    public string? Family { get; set; }
    public string? Size { get; set; }
    public string? Description { get; set; }
    public string? Material { get; set; }

    /// <summary>Pipe centreline start and end, [x, y, z] (z = centre level).</summary>
    public double[]? Start { get; set; }
    public double[]? End { get; set; }
    /// <summary>
    /// The true centreline [x, y, z] of a pipe that bends between its ends, when it could be read. Empty on a straight pipe.
    /// See <see cref="PipePath"/>: a pipe with no path whose recorded length is longer than start to end is not straight.
    /// </summary>
    public List<double[]>? Path { get; set; }
    /// <summary>Structure, fitting or appurtenance insertion point.</summary>
    public double[]? Location { get; set; }

    /// <summary>Pipes: inner and outer diameter (or width), outer height; structures: diameter or width, length, height.</summary>
    public double? InnerSize { get; set; }
    public double? OuterSize { get; set; }
    public double? OuterHeight { get; set; }
    public double? Length { get; set; }
    public double? Height { get; set; }
    /// <summary>Structure rotation in degrees.</summary>
    public double? Rotation { get; set; }
    public string? Shape { get; set; }
    public double? Rim { get; set; }
    public double? Sump { get; set; }
    /// <summary>Pipe cover at its start and end to its reference surface, as Civil 3D reports it.</summary>
    public double? CoverStart { get; set; }
    public double? CoverEnd { get; set; }
    public double? Slope { get; set; }

    /// <summary>Outer box of the part's 3D body (extents), [x, y, z].</summary>
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }

    /// <summary>Ids of the parts it is connected to in Civil 3D (often none on dry utilities).</summary>
    public List<string>? Connected { get; set; }
    /// <summary>Ground level under the part from each surface: surface name to levels at [start, middle, end] or [location].</summary>
    public Dictionary<string, double?[]>? Ground { get; set; }
    /// <summary>Uniclass and other property set values on the part (name to value).</summary>
    public Dictionary<string, string?>? Props { get; set; }
}

public sealed class RefAlignment
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Layer { get; set; }
    public double StartStation { get; set; }
    public double EndStation { get; set; }
    /// <summary>Centreline points, [station, x, y].</summary>
    public List<double[]> Points { get; set; } = [];
    public List<RefProfile> Profiles { get; set; } = [];
}

public sealed class RefProfile
{
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
    /// <summary>[station, level].</summary>
    public List<double[]> Points { get; set; } = [];
}

public sealed class RefSurface
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }
}

public sealed class RefBlock
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Layer { get; set; }
    public double[] Position { get; set; } = [0, 0, 0];
    /// <summary>Degrees.</summary>
    public double Rotation { get; set; }
    public double Scale { get; set; } = 1;
    public Dictionary<string, string>? Attributes { get; set; }
    /// <summary>Outer box of the block's drawing, [x, y, z] (a block can be drawn far from its insertion point).</summary>
    public double[]? Min { get; set; }
    public double[]? Max { get; set; }
    /// <summary>Ground level under the block from each surface.</summary>
    public Dictionary<string, double?>? Ground { get; set; }
}

public sealed class RefLine
{
    public string Id { get; set; } = "";
    /// <summary>Line, Polyline, Polyline3d, Polyline2d or FeatureLine.</summary>
    public string Kind { get; set; } = "";
    public string? Name { get; set; }
    public string? Layer { get; set; }
    public List<double[]> Points { get; set; } = [];
}

public sealed class RefBox
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Name { get; set; }
    public string? Layer { get; set; }
    public double[] Min { get; set; } = [0, 0, 0];
    public double[] Max { get; set; } = [0, 0, 0];
}
