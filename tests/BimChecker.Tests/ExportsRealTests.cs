using System.Text.Json;
using BimChecker.Core.Engine;
using BimChecker.Core.Exports;
using Xunit.Abstractions;

namespace BimChecker.Tests;

/// <summary>
/// The export check on real sets (model, NWC, IFC). Client files stay out of the repository: the tests read them from
/// the folder named by BIMCHECK_SAMPLES and pass without doing anything when it is not set. The model's object list
/// is made from the DWG by tools/export-samples/model_objects.py.
/// </summary>
public class ExportsRealTests(ITestOutputHelper output)
{
    private static string? Folder(string name)
    {
        var root = Environment.GetEnvironmentVariable("BIMCHECK_SAMPLES");
        if (string.IsNullOrEmpty(root)) return null;
        var f = Path.Combine(root, name);
        return Directory.Exists(f) ? f : null;
    }

    private static (List<ModelObject> Objects, DateTime? Saved) Model(string folder)
    {
        var m = JsonSerializer.Deserialize<ModelSnapshot>(File.ReadAllText(Path.Combine(folder, "model.objects.json")), ModelSnapshot.JsonOptions)!;
        return (m.Objects!, m.SavedAt);
    }

    private ExportReport Run(string folder, Action<ExportFile, ExportFile>? change = null, ExportOptions? options = null)
    {
        var (objects, saved) = Model(folder);
        var ifc = IfcExportReader.Read(Directory.GetFiles(folder, "*.ifc")[0]);
        var nwc = NwcExportReader.Read(Directory.GetFiles(folder, "*.nwc")[0]);
        Assert.Null(ifc.Error);
        Assert.Null(nwc.Error);
        change?.Invoke(ifc, nwc);
        var r = ExportMatch.Compare(objects, saved, ifc, nwc, options);
        foreach (var l in r.Lines()) output.WriteLine(l);
        foreach (var n in r.Notes) output.WriteLine("note: " + n);
        output.WriteLine($"model {r.ModelObjects}, found {string.Join(", ", r.Found.Select(f => f.Key + " " + f.Value))}, placed {string.Join(", ", r.Placed.Select(f => f.Key + " " + f.Value))}");
        return r;
    }

    private static int Count(ExportReport r, string export, string kind) => r.Findings.Count(f => f.Export == export && f.Kind == kind);

    [Fact]
    public void Ksia_all_619_objects_are_in_both_exports()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder);
        Assert.Equal(619, r.ModelObjects);
        Assert.Equal(619, r.Found["IFC"]);
        Assert.Equal(619, r.Found["NWC"]);
        Assert.Equal(326, r.Placed["IFC"]);   // the pipes; the test list has no structure positions
        Assert.Empty(r.Findings);
    }

    /// <summary>Writes the plan page of the 55001 set into the folder named by BIMCHECK_OUT, to look at.</summary>
    [Fact]
    public void Hsr_55001_plan_page_is_written()
    {
        if (Folder("hsr55001") is not { } folder) return;
        var (objects, saved) = Model(folder);
        var ifc = IfcExportReader.Read(Directory.GetFiles(folder, "*.ifc")[0]);
        var nwc = NwcExportReader.Read(Directory.GetFiles(folder, "*.nwc")[0]);
        var r = ExportMatch.Compare(objects, saved, ifc, nwc, new ExportOptions { IfcSchema = "IFC4x3", IfcSchemaSource = "document P2426-AUH-GAM-PL-00004, revision AB" });
        var html = ExportPicture.Html("P2426-1A1-EBH-DD-55001", objects, r, ifc);
        Assert.Contains("<svg", html);
        if (Environment.GetEnvironmentVariable("BIMCHECK_OUT") is { Length: > 0 } o)
        {
            Directory.CreateDirectory(o);
            File.WriteAllText(Path.Combine(o, "P2426-1A1-EBH-DD-55001 - exports.html"), html);
            File.WriteAllLines(Path.Combine(o, "lines.txt"), r.Lines().Concat(r.Notes.Select(n => "note: " + n)));
        }
    }

    [Fact]
    public void Hsr_55001_differences_are_found()
    {
        if (Folder("hsr55001") is not { } folder) return;
        var r = Run(folder, options: new ExportOptions { IfcSchema = "IFC4x3" });
        Assert.Equal(46, r.ModelObjects);
        Assert.Equal(46, r.Found["IFC"]);
        Assert.Equal(46, r.Found["NWC"]);
        Assert.Equal(0, Count(r, "IFC", ExportFinding.Missing));
        Assert.Equal(0, Count(r, "NWC", ExportFinding.Missing));
        // A manhole and a pipe that are no longer in the model, in both exports; three channel shapes in the IFC only.
        Assert.Equal(2, Count(r, "NWC", ExportFinding.Extra));
        Assert.Equal(5, Count(r, "IFC", ExportFinding.Extra));
        Assert.Contains(r.Findings, f => f.Export == "NWC" && f.Kind == ExportFinding.Extra && f.Handle == "5301FA7" && f.What.StartsWith("structure"));
        Assert.Contains(r.Findings, f => f.Export == "NWC" && f.Kind == ExportFinding.Extra && f.Handle == "53015BF" && f.What.StartsWith("pipe"));
        // Five road subassembly sketches are in the IFC too. They are 2D aids, not 3D objects: nothing is said about them.
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("subassembly"));
        Assert.Contains(r.Lines(), l => l.StartsWith("Extra in the NWC and the IFC: 2 objects are in these exports but not in the model"));
        Assert.Contains(r.Lines(), l => l.StartsWith("Extra in the IFC: 3 objects"));
        // One pipe was made longer after the export.
        var moved = Assert.Single(r.Findings, f => f.Kind == ExportFinding.Moved);
        Assert.Equal("530159E", moved.Handle);
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Version));
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Older));
    }

    [Fact]
    public void Planted_mistakes_are_found()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (ifc, nwc) =>
        {
            ifc.Objects.RemoveAt(10);                                    // missing in the IFC
            nwc.Objects.RemoveAt(20); nwc.Objects.RemoveAt(300);         // two missing in the NWC
            var pipe = ifc.Objects.First(o => o.Handle == "B7501");      // moved 2 m east
            pipe.Min![0] += 2; pipe.Max![0] += 2;
            ifc.Objects.Add(new ExportObject { Handle = "FFFFF1", Type = "IFCBUILDINGELEMENTPROXY", Min = [1, 2, 3], Max = [2, 3, 4], ExactBox = true });
            nwc.Objects.Add(new ExportObject { Handle = "FFFFF2", Type = "AeccDbPipe" });
        });
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Missing));
        Assert.Equal(2, Count(r, "NWC", ExportFinding.Missing));
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Extra));
        Assert.Equal(1, Count(r, "NWC", ExportFinding.Extra));
        Assert.Equal("B7501", Assert.Single(r.Findings, f => f.Kind == ExportFinding.Moved).Handle);
        Assert.Equal(6, r.Findings.Count);
    }

    [Fact]
    public void Without_ids_the_ifc_is_matched_by_position()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (ifc, _) =>
        {
            ifc.HasHandles = false;
            foreach (var o in ifc.Objects) o.Handle = null;
            ifc.Objects.RemoveAll(o => o.FileId == ifc.Objects[5].FileId);
        });
        Assert.Equal(619, r.Found["NWC"]);
        // Pipes have positions in the test list and are matched; the 293 structures have none and are only noted.
        Assert.Equal(325, r.Found["IFC"]);
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Missing));
        Assert.Contains(r.Notes, n => n.Contains("293 model objects have no position"));
    }

    [Fact]
    public void A_shifted_export_is_one_finding()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (ifc, _) =>
        {
            foreach (var o in ifc.Objects) { o.Min![0] += 500000; o.Max![0] += 500000; }
        });
        var f = Assert.Single(r.Findings);
        Assert.Equal(ExportFinding.Shifted, f.Kind);
        Assert.Contains("500 km east", f.Text);
    }
}
