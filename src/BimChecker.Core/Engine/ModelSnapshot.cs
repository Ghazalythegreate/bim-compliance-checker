using System.Text.Json;
using System.Text.Json.Serialization;

namespace BimChecker.Core.Engine;

/// <summary>
/// Everything the checks need from one model, read by the Revit or Civil 3D add-in.
/// The engine never touches the Autodesk API: the add-in fills this snapshot, the engine checks it.
/// A snapshot can also be saved as JSON ("Save model data") so checks can be re-run or debugged outside Revit / Civil 3D.
/// </summary>
public sealed class ModelSnapshot
{
    /// <summary>"revit" or "civil3D".</summary>
    public string Platform { get; set; } = "";
    public string FileName { get; set; } = "";
    public string? FilePath { get; set; }
    /// <summary>Product and version that read the model, e.g. "Revit 2026".</summary>
    public string? ReadBy { get; set; }
    public DateTime ReadAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Model-level values: FileName, FileSizeMb, SoftwareVersion, LengthUnit, CoordinateSystem, ModelKind (3D / 2D),
    /// SurveyPoint, ProjectBasePoint, StartingView, WarningCount, IsWorkshared, GenericModelCount, Revision...
    /// A value that could not be read is left out; checks on it report "Not checked" with the reason.
    /// </summary>
    public Dictionary<string, string?> Document { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Named lists: views, levels, sharedParameters, schedules, exportSetups.dwg, layouts, warnings, importedCad,
    /// viewsNotOnSheets, purgeable... Each item has a name and, when it is an element, its id.
    /// A collection the add-in could not read is left out (not empty).
    /// </summary>
    public Dictionary<string, List<SnapshotItem>> Collections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a person must know about a collection: parts left out and why, or why it could not be made at all.</summary>
    public Dictionary<string, string> CollectionNotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Collections where some parts could not be judged: finding nothing in them is not a pass.</summary>
    public HashSet<string> CollectionsIncomplete { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Elements and named objects: families, family instances, views, sheets, worksets, layers, pipes, surfaces...</summary>
    public List<SnapshotElement> Elements { get; set; } = [];

    /// <summary>
    /// The objects of model space (handle, class, layer, shown or not, box), for comparing the NWC and IFC exports
    /// with the model. Null when the add-in did not list them.
    /// </summary>
    public List<Exports.ModelObject>? Objects { get; set; }

    /// <summary>When the model file was last saved (the drawing's own date, local time of whoever saved it).</summary>
    public DateTime? SavedAt { get; set; }

    /// <summary>Things the add-in could not read, with the reason (shown in the report).</summary>
    public List<string> ReadNotes { get; set; } = [];
    /// <summary>The geometry of the model's parts and alignments, when the reader collected it (for the drawing against model check). Not saved with the snapshot.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Reference.ReferenceModel? Reference { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
    public static ModelSnapshot FromJson(string json)
    {
        var m = JsonSerializer.Deserialize<ModelSnapshot>(json, JsonOptions) ?? new ModelSnapshot();
        // JSON gives plain dictionaries; names are matched without regard to case.
        m.Document = new Dictionary<string, string?>(m.Document, StringComparer.OrdinalIgnoreCase);
        m.Collections = new Dictionary<string, List<SnapshotItem>>(m.Collections, StringComparer.OrdinalIgnoreCase);
        m.CollectionNotes = new Dictionary<string, string>(m.CollectionNotes, StringComparer.OrdinalIgnoreCase);
        foreach (var e in m.Elements) e.Props = new Dictionary<string, string?>(e.Props, StringComparer.OrdinalIgnoreCase);
        return m;
    }

    /// <summary>Tolerances the add-in used for the geometry checks (from the project profile or the defaults).</summary>
    public Dictionary<string, double>? Tolerances { get; set; }

    public void Add(string collection, string name, string? id = null)
    {
        if (!Collections.TryGetValue(collection, out var list)) Collections[collection] = list = [];
        list.Add(new SnapshotItem { Name = name, Id = id });
    }

    /// <summary>Marks a collection as read (even when it ends up empty).</summary>
    public List<SnapshotItem> Collection(string collection)
    {
        if (!Collections.TryGetValue(collection, out var list)) Collections[collection] = list = [];
        return list;
    }
}

public sealed class SnapshotItem
{
    /// <summary>The item's name, or for a problem list (open connectors, invert jumps...) the problem in plain words.</summary>
    public string Name { get; set; } = "";
    public string? Id { get; set; }
    /// <summary>Element the problem is on, when Name describes a problem.</summary>
    public string? ElementName { get; set; }
    public string? Category { get; set; }
    /// <summary>Suggested fix, when the add-in can work one out (e.g. "Connect to MH-12", "Set start invert to 12.345").</summary>
    public string? Suggested { get; set; }
    /// <summary>"issue", "minor" or "ignore" (geometry checks, see FindingLevels); null = the rule decides.</summary>
    public string? Level { get; set; }
    /// <summary>Where the problem is, [x, y, z] in drawing units.</summary>
    public double[]? At { get; set; }
    /// <summary>The other parts of the same problem, shown together with this one.</summary>
    public List<string>? OtherIds { get; set; }
    /// <summary>A small picture of the problem (geometry checks).</summary>
    public Reference.GeometryPicture? Picture { get; set; }
}

public sealed class SnapshotElement
{
    /// <summary>Element id (Revit ElementId value or AutoCAD handle).</summary>
    public string Id { get; set; } = "";
    /// <summary>
    /// What it is: Family, FamilyInstance, View, ViewTemplate, Sheet, Room, Workset, LineStyle, LinkInstance,
    /// ProjectInformation, Layer, Pipe, Structure, PressurePipe, PressureFitting, Surface, Alignment, Profile, Corridor...
    /// </summary>
    public string Kind { get; set; } = "";
    /// <summary>Revit category or Civil 3D object type, e.g. "Walls", "Pipes".</summary>
    public string? Category { get; set; }
    public string? Name { get; set; }
    /// <summary>Other kinds this element also counts as, e.g. a structural column is also a "StructuralElement".</summary>
    public List<string>? AlsoKinds { get; set; }
    /// <summary>Parameters and properties by name. Null or "" = empty.</summary>
    public Dictionary<string, string?> Props { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string property)
    {
        if (string.Equals(property, "Name", StringComparison.OrdinalIgnoreCase) && !Props.ContainsKey("Name")) return Name;
        if (string.Equals(property, "Category", StringComparison.OrdinalIgnoreCase) && !Props.ContainsKey("Category")) return Category;
        return Props.TryGetValue(property, out var v) ? v : null;
    }

    public bool Has(string property) =>
        Props.ContainsKey(property) ||
        string.Equals(property, "Name", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(property, "Category", StringComparison.OrdinalIgnoreCase);

    public string Label => string.IsNullOrEmpty(Name) ? $"{Kind} {Id}" : Name!;

    /// <summary>
    /// Where each field sits on this element (title block attributes): field name → box, as fractions of the element's
    /// extents from its top-left corner. Used to circle wrong fields on the splash screen picture and for review markups.
    /// </summary>
    public Dictionary<string, FieldBox>? FieldBoxes { get; set; }

    /// <summary>
    /// Title block fields whose value may not be what people see on the sheet, with the reason: field name → reason.
    /// Null: every value is sure.
    /// </summary>
    public Dictionary<string, string>? Unsure { get; set; }
}

/// <summary>
/// A rectangle on a sheet or title block, as fractions (0-1) of its width and height measured from the top-left corner.
/// </summary>
public sealed class FieldBox
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    /// <summary>True when the position comes from the profile (typical template layout), not from the model itself.</summary>
    public bool Approximate { get; set; }

    public static FieldBox? From(System.Text.Json.Nodes.JsonNode? node, bool approximate)
    {
        if (node is not System.Text.Json.Nodes.JsonArray a || a.Count < 4) return null;
        try { return new FieldBox { X = (double)a[0]!, Y = (double)a[1]!, W = (double)a[2]!, H = (double)a[3]!, Approximate = approximate }; }
        catch (Exception) { return null; }
    }
}
