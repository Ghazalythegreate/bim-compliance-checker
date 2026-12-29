using BimChecker.Core.Engine;

namespace BimChecker.Core.Drawings;

/// <summary>
/// One DWG or PDF read for the drawing check: its sheets (title blocks), and for a DWG its layers and xrefs.
/// Readers fill it (Civil 3D for DWG, BimChecker.Pdf for PDF); <see cref="DrawingCheck"/> checks it.
/// </summary>
public sealed class DrawingFile
{
    public string Path { get; set; } = "";
    public bool IsPdf { get; set; }
    public List<DrawingSheet> Sheets { get; set; } = [];
    /// <summary>DWG only: the "Layer" elements (xref layers left out).</summary>
    public List<SnapshotElement> Layers { get; set; } = [];
    /// <summary>DWG only: attached drawings.</summary>
    public List<DrawingXref> Xrefs { get; set; } = [];
    /// <summary>Why the file (or its title block) could not be read, or null.</summary>
    public string? Error { get; set; }

    /// <summary>PDF only: reads the linework and text of the first page, for the drawing against model check. Read when asked, not kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Func<DrawingMatch.SheetGeometry>? ReadGeometry { get; set; }

    public string Kind => IsPdf ? "PDF" : "DWG";
    public string Name => NameOf(Path);

    /// <summary>File name without folder and extension, with either kind of slash.</summary>
    public static string NameOf(string path)
    {
        var n = path.Substring(Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1);
        return n.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
    }
}

/// <summary>One sheet: a DWG layout or a PDF page.</summary>
public sealed class DrawingSheet
{
    /// <summary>Layout name, or "page 2".</summary>
    public string Name { get; set; } = "";
    /// <summary>The title block, its fields named as the attributes of the DWG title block (DRAWINGNUMBER, NR1...).</summary>
    public SnapshotElement? TitleBlock { get; set; }
    /// <summary>DWG only: the viewports of the layout, without the paper space one.</summary>
    public List<DrawingViewport> Viewports { get; set; } = [];
    /// <summary>PDF only: file paths printed on the sheet (the plot stamp).</summary>
    public List<string> StampPaths { get; set; } = [];
    /// <summary>Why the title block could not be read, or null.</summary>
    public string? Note { get; set; }
}

public sealed class DrawingViewport
{
    /// <summary>Paper area, only used to find the main viewport.</summary>
    public double Area { get; set; }
    /// <summary>The n of 1:n (possible values when the drawing has no units set).</summary>
    public List<double> Scales { get; set; } = [];
}

public sealed class DrawingXref
{
    public string Name { get; set; } = "";
    /// <summary>The saved path, absolute or relative to the drawing.</summary>
    public string SavedPath { get; set; } = "";
    public bool Found { get; set; }

    /// <summary>Looks where AutoCAD looks first: the saved path, the drawing's folder, and the name alone in that folder.</summary>
    public static bool Exists(string drawingPath, string savedPath)
    {
        if (string.IsNullOrWhiteSpace(savedPath)) return false;
        try
        {
            var folder = System.IO.Path.GetDirectoryName(drawingPath) ?? "";
            var rel = System.IO.Path.DirectorySeparatorChar == '/' ? savedPath.Replace('\\', '/') : savedPath;
            var file = savedPath.Substring(Math.Max(savedPath.LastIndexOf('\\'), savedPath.LastIndexOf('/')) + 1);
            return File.Exists(System.IO.Path.Combine(folder, rel)) || File.Exists(System.IO.Path.Combine(folder, file));
        }
        catch (Exception) { return false; }
    }
}
