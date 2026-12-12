using BimChecker.Core.Engine;
using BimChecker.Core.Packages;

// Made-up storm network, as the Civil 3D add-in would read it: 4 manholes, 4 pipes.
// Problems on purpose: a pipe name with underscores, a default pipe name, a pipe with no structure at its end,
// a backfall, and a structure on the wrong layer. Pictures come from draw.py (args[1] = pictures folder).
// args: out.bimpkg pictures-folder
var tol = GeometryTolerances.From(null);
var m = new ModelSnapshot { Platform = "civil3D", FileName = "Sample storm network.dwg", FilePath = "C:\\Projects\\Sample\\Sample storm network.dwg", ReadBy = "Civil 3D 2025 (sample data)" };
m.Document["FileName"] = m.FileName; m.Document["SoftwareVersion"] = "2025"; m.Document["LengthUnit"] = "Meters";
m.Document["CoordinateSystem"] = "UTM84-38N"; m.Document["ModelKind"] = "3D"; m.Document["FileSizeMb"] = "7.7"; m.Document["CustomPropertiesRead"] = "true";
m.Collection("layouts").Add(new SnapshotItem { Name = "Layout1", Id = "2A1" });
m.Collection("scaledBlockReferences");
foreach (var k in new[] { "Pipe", "Structure", "NetworkPart", "PressurePart", "Civil3DObject", "Layer", "PipeNetwork", "Surface" }) m.Collection("kinds." + k);

NetworkStructure MH(string id, string name, double x, double rim) => new() { Id = id, Name = name, Location = [x, 0, rim], Radius = 0.6, Sump = rim - 4, Rim = rim };
NetworkPipe P(string id, string name, string? a, string? b, double x0, double z0, double x1, double z1) =>
    new() { Id = id, Name = name, Start = [x0, 0, z0 + 0.3], End = [x1, 0, z1 + 0.3], InnerDiameter = 0.6, StartStructure = a, EndStructure = b, FlowsStartToEnd = true };
var s = new[] { MH("4F1", "SW-MH-01", 0, 101), MH("4F2", "SW-MH-02", 60, 100.6), MH("4F3", "SW-MH-03", 120, 100.2), MH("4F4", "SW-MH-04", 180, 99.8) };
var p = new[]
{
    P("51A", "IF-PIP-Storm-CR68", "4F1", "4F2", 0, 98.0, 60, 97.65),
    P("51B", "IF_PIP_Storm_CR68", "4F2", "4F3", 60, 97.60, 120, 97.25),
    P("51C", "Pipe - (3)", "4F3", null, 120, 97.20, 179.3, 97.45),
};
PipeNetworkChecks.Run(p, s, tol, 0.001, m);
foreach (var x in s)
{
    var e = new SnapshotElement { Id = x.Id, Kind = "Structure", Category = "Structure", Name = x.Name, AlsoKinds = ["NetworkPart"] };
    e.Props["Layer"] = x.Id == "4F4" ? "0" : "C-STRM-STRC"; e.Props["DuplicateKey"] = x.Id; e.Props["ReferenceSurface"] = "EG";
    e.Props["Network"] = "Storm Network 1"; e.Props["RimElevation"] = x.Rim.ToString("0.000"); e.Props["SumpElevation"] = x.Sump.ToString("0.000");
    m.Elements.Add(e);
}
foreach (var x in p)
{
    var e = new SnapshotElement { Id = x.Id, Kind = "Pipe", Category = "Pipe", Name = x.Name, AlsoKinds = ["NetworkPart"] };
    e.Props["Layer"] = "C-STRM-PIPE"; e.Props["Network"] = "Storm Network 1"; e.Props["InnerDiameter"] = "0.600";
    e.Props["StartStructure"] = s.FirstOrDefault(z => z.Id == x.StartStructure)?.Name ?? ""; e.Props["EndStructure"] = s.FirstOrDefault(z => z.Id == x.EndStructure)?.Name ?? "";
    e.Props["StartInvert"] = (x.Start[2] - 0.3).ToString("0.000"); e.Props["EndInvert"] = (x.End[2] - 0.3).ToString("0.000");
    e.Props["Length2D"] = (x.End[0] - x.Start[0]).ToString("0.00");
    e.Props["OpenEnds"] = x.EndStructure is null ? "1" : "0"; if (x.EndStructure is null) e.Props["OpenEndDetail"] = "No structure at the end.";
    e.Props["DuplicateKey"] = x.Id;
    m.Elements.Add(e);
}
m.Elements.Add(new SnapshotElement { Id = "3B0", Kind = "PipeNetwork", Category = "Pipe Network", Name = "Storm Network 1", AlsoKinds = ["Civil3DObject"] });
m.Elements.Add(new SnapshotElement { Id = "3B1", Kind = "Surface", Category = "TinSurface", Name = "EG", AlsoKinds = ["Civil3DObject"] });
foreach (var l in new[] { "0", "C-STRM-PIPE", "C-STRM-STRC", "C-TOPO-EXST" })
    m.Elements.Add(new SnapshotElement { Id = "L-" + l, Kind = "Layer", Category = "Layer", Name = l });
m.Tolerances = tol;

var pkg = new ModelPackage { Model = m };
pkg.Manifest.ReadBy = m.ReadBy; pkg.Manifest.Platform = m.Platform; pkg.Manifest.ModelFile = m.FileName;
pkg.Manifest.Note = "Made-up sample data for trying the BIM Agent. Not a real project.";
if (args.Length > 1 && Directory.Exists(args[1]))
    foreach (var f in Directory.GetFiles(args[1], "*.png")) pkg.Pictures[Path.GetFileNameWithoutExtension(f)] = File.ReadAllBytes(f);
pkg.Save(args[0]);
Console.WriteLine($"{args[0]}: {m.Elements.Count} elements, {pkg.Pictures.Count} pictures");
foreach (var c in m.Collections.Where(c => c.Value.Count > 0)) Console.WriteLine($"  {c.Key}: {string.Join("; ", c.Value.Select(i => i.Name))}");
