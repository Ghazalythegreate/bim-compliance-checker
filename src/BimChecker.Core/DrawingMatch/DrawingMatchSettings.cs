using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.DrawingMatch;

/// <summary>
/// How a project draws its layout plans: which layers and colours mean what. It lives in the project profile under
/// "drawingMatch", because layer names and legend colours belong to the project, not to the checker.
/// </summary>
public sealed class DrawingMatchSettings
{
    /// <summary>The sheet model that a 3D model is drawn from: in the model's file name this text ...</summary>
    public string ModelNamePart = "-DD-";
    /// <summary>... is this text in the name of the attached file on the sheet (DD-55001 is drawn through DM-55001).</summary>
    public string SheetFilePart = "-DM-";
    public string GridLayer = "Grid line";
    public List<(string Layer, SheetColour Colour, string What)> Symbols = [];
    public List<string> PipeLayers = [];
    /// <summary>Layers of the sheet itself (not of an attached file) on which a pipe may also be drawn.</summary>
    public List<string> PipeLayersOnSheet = [];
    /// <summary>Pipe colour of the legend to the pipe's inner diameter in millimetres.</summary>
    public List<(SheetColour Colour, int Diameter)> PipeColours = [];
    public List<string> ChannelLayers = [];
    public List<(string Layer, SheetColour Colour)> Outlines = [];
    /// <summary>Structure families that are a plain box (tanks): drawn by their outline, and their bottom is the top minus the height.</summary>
    public List<string> BoxFamilies = [];
    /// <summary>Layers whose drawn objects must have a model object at the same place, with what to call them.</summary>
    public List<(string Layer, string What)> Others = [];
    public string SectionLayer = "", LeaderLayer = "";
    public Regex SectionLabel = new(@"^CS-\d+", RegexOptions.IgnoreCase);
    public Regex InvertProfile = new(@"IL|inv", RegexOptions.IgnoreCase);
    /// <summary>Printed values that are on the sheet and are not compared, in plain words.</summary>
    public List<string> NotCompared = [];

    /// <summary>Metres.</summary>
    public double Position = 0.5, PipeDrawn = 1.6, ChannelDrawn = 1.0, Level = 0.005, FitError = 0.10;

    public bool Usable => Symbols.Count + PipeLayers.Count + ChannelLayers.Count > 0;

    public static DrawingMatchSettings? From(ProjectProfile? profile)
    {
        if (profile?.Root["drawingMatch"] is not JsonObject o) return null;
        var s = new DrawingMatchSettings();
        string? Text(JsonNode? n) => n?.GetValue<string>();
        IEnumerable<JsonObject> Items(string key) => (o[key] as JsonArray ?? []).OfType<JsonObject>();
        IEnumerable<string> Names(string key) => (o[key] as JsonArray ?? []).Select(n => n!.GetValue<string>());
        s.ModelNamePart = Text(o["modelNamePart"]) ?? s.ModelNamePart;
        s.SheetFilePart = Text(o["sheetFilePart"]) ?? s.SheetFilePart;
        s.GridLayer = Text(o["gridLayer"]) ?? s.GridLayer;
        foreach (var i in Items("symbols")) s.Symbols.Add((Text(i["layer"])!, SheetColour.Parse(Text(i["colour"])!), Text(i["what"]) ?? "structure"));
        s.PipeLayers.AddRange(Names("pipeLayers"));
        s.PipeLayersOnSheet.AddRange(Names("pipeLayersOnSheet"));
        foreach (var kv in o["pipeColours"] as JsonObject ?? []) s.PipeColours.Add((SheetColour.Parse(kv.Key), kv.Value!.GetValue<int>()));
        s.ChannelLayers.AddRange(Names("channelLayers"));
        foreach (var i in Items("outlines")) s.Outlines.Add((Text(i["layer"])!, SheetColour.Parse(Text(i["colour"])!)));
        s.BoxFamilies.AddRange(Names("boxFamilies"));
        foreach (var i in Items("others")) s.Others.Add((Text(i["layer"])!, Text(i["what"]) ?? "object"));
        s.SectionLayer = Text(o["sectionLayer"]) ?? "";
        s.LeaderLayer = Text(o["leaderLayer"]) ?? "";
        if (Text(o["sectionLabel"]) is { } sl) s.SectionLabel = new Regex(sl, RegexOptions.IgnoreCase);
        if (Text(o["invertProfile"]) is { } ip) s.InvertProfile = new Regex(ip, RegexOptions.IgnoreCase);
        s.NotCompared.AddRange(Names("notCompared"));
        if (o["tolerances"] is JsonObject t)
        {
            double V(string k, double d) => t[k] is { } n ? n.GetValue<double>() : d;
            s.Position = V("position", s.Position); s.PipeDrawn = V("pipeDrawn", s.PipeDrawn); s.ChannelDrawn = V("channelDrawn", s.ChannelDrawn);
            s.Level = V("level", s.Level); s.FitError = V("fitError", s.FitError);
        }
        return s;
    }
}
