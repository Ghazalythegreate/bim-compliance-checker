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
        foreach (var n in r.Coverage()) output.WriteLine("checked: " + n);
        foreach (var n in r.Notes) output.WriteLine("note: " + n);
        output.WriteLine($"model {r.ModelObjects}, found {string.Join(", ", r.Found.Select(f => f.Key + " " + f.Value))}, placed {string.Join(", ", r.Placed.Select(f => f.Key + " " + f.Value))}");
        return r;
    }

    private static int Count(ExportReport r, string export, string kind) => r.Findings.Count(f => f.Export == export && f.Kind == kind);

    [Fact]
    public void Ksia_all_619_objects_are_in_both_exports_with_the_same_values()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder);
        Assert.Equal(619, r.ModelObjects);
        Assert.Equal(619, r.Found["IFC"]);
        Assert.Equal(619, r.Found["NWC"]);
        // The model's values come from the DWG (ends with levels, structure position and rim), the NWC's from its
        // properties, the IFC's from measuring each body: three separate readings of every object.
        Assert.Equal(619, r.Placed["NWC"]);
        Assert.Equal(619, r.Placed["IFC"]);
        Assert.Empty(r.Findings);
        Assert.Contains("326 pipes (both ends, levels", r.Checked["NWC"]);
        Assert.Contains("293 structures (position, rim level", r.Checked["NWC"]);
        Assert.Contains("pipes (both ends, levels", r.Checked["IFC"]);
        Assert.Contains("293 structures (position)", r.Checked["IFC"]);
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
            File.WriteAllLines(Path.Combine(o, "lines.txt"), r.Lines().Concat(r.Coverage().Select(n => "checked: " + n)).Concat(r.Notes.Select(n => "note: " + n)));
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
        Assert.Equal(46, r.Placed["NWC"]);
        Assert.Equal(0, Count(r, "IFC", ExportFinding.Missing));
        Assert.Equal(0, Count(r, "NWC", ExportFinding.Missing));
        // A manhole and a pipe that are no longer in the model, in both exports; three channel shapes in the IFC only.
        Assert.Equal(2, Count(r, "NWC", ExportFinding.Extra));
        Assert.Equal(5, Count(r, "IFC", ExportFinding.Extra));
        Assert.Contains(r.Findings, f => f.Export == "NWC" && f.Kind == ExportFinding.Extra && f.Handle == "5301FA7" && f.What.StartsWith("structure MH-19"));
        var pipe = Assert.Single(r.Findings, f => f.Export == "NWC" && f.Kind == ExportFinding.Extra && f.Handle == "53015BF");
        Assert.StartsWith("pipe CO-", pipe.What);
        Assert.Contains("8.68 m long, outer size 1350 mm", pipe.What);
        // Five road subassembly sketches are in the IFC too. They are 2D aids, not 3D objects: nothing is said about them.
        Assert.DoesNotContain(r.Findings, f => f.Text.Contains("subassembly"));
        Assert.Contains(r.Lines(), l => l.StartsWith("3 3D shapes on layer C-STRM-RECT-CHAN are in the IFC but not in the model (ids 52FE808, 52FEA40, 52FEDED). The NWC does not hold them."));
        // One pipe was made longer after the export: 42.67 m in the model, 33.94 m in both exports, and its start is
        // higher. Two more pipes meet at a manhole 47 mm higher in the model than in the exports. Every other pipe and
        // structure is the same to the millimetre, in the DWG, the NWC and the IFC.
        var moved = r.Findings.Where(f => f.Kind == ExportFinding.Moved).ToList();
        Assert.Equal(6, moved.Count);
        Assert.Equal(["530159E", "53015A1", "53DD69F"], moved.Select(f => f.Handle!).Distinct().OrderBy(h => h, StringComparer.Ordinal));
        var longer = moved.Where(f => f.Handle == "530159E").ToList();
        Assert.All(longer, f => Assert.Contains("it is 42.67 m long in the model and 33.94 m in the " + f.Export, f.Text));
        Assert.All(longer, f => Assert.Contains("its start is 8.68 m away in plan", f.Text));
        Assert.All(longer, f => Assert.Contains("its start level is -9.860 in the model and -12.110 in the " + f.Export, f.Text));
        Assert.Contains("it still ends at structure MH-19 (id 5301FA7), which is no longer in the model", longer.Single(f => f.Export == "NWC").Text);
        Assert.All(moved.Where(f => f.Handle == "53015A1"), f => Assert.Contains("its end level is -12.180 in the model and -12.227 in the " + f.Export, f.Text));
        Assert.All(moved.Where(f => f.Handle == "53DD69F"), f => Assert.Contains("its start level is -12.180 in the model and -12.227 in the " + f.Export, f.Text));
        // 16 findings, 5 rows: the longer pipe with the deleted pipe and manhole; the two pipes at the lower manhole; the
        // three shapes; the IFC version; the date hint.
        var rows = r.Rows();
        Assert.Equal(5, rows.Count);
        Assert.Equal(["530159E", "53015BF", "5301FA7"], rows[0].Handles.OrderBy(h => h, StringComparer.Ordinal));
        Assert.Contains("At the same place the NWC and the IFC still hold pipe CO-85 (id 53015BF) and structure MH-19 (id 5301FA7), which are not in the model any more.", rows[0].Text);
        Assert.Equal(["53015A1", "53DD69F"], rows[1].Handles.OrderBy(h => h, StringComparer.Ordinal));
        Assert.StartsWith("2 objects that meet at one point (E 246295.30, N 2715134.22) are not the same in the NWC and the IFC as in the model.", rows[1].Text);
        Assert.All(rows.Take(2), x => Assert.Equal("NWC and IFC", x.SeenIn));
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Version));
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Older));
    }

    /// <summary>
    /// Mistakes written into a copy of the IFC file itself (its points are moved in the text), on pipes chosen here:
    /// each must be measured for what it is. The model's values come from the DWG, so nothing here knows the answer.
    /// </summary>
    [Fact]
    public void Mistakes_planted_in_the_ifc_file_are_measured()
    {
        if (Folder("hsr55001") is not { } folder) return;
        var (objects, _) = Model(folder);
        var text = File.ReadAllText(Directory.GetFiles(folder, "*.ifc")[0]);
        var nwc = NwcExportReader.Read(Directory.GetFiles(folder, "*.nwc")[0]);
        ModelObject M(string h) => objects.First(o => o.Handle == h);
        // moved 20 mm in plan, lowered 20 mm, one end 50 mm longer, 50 mm more in diameter
        text = IfcEdit.Move(text, "52FF69E", p => [p[0] + 0.012, p[1] + 0.016, p[2]]);
        text = IfcEdit.Move(text, "52FF6A4", p => [p[0], p[1], p[2] - 0.02]);
        var longer = M("52FF6AA").Values!;
        text = IfcEdit.Move(text, "52FF6AA", p => IfcEdit.Stretch(p, longer.Start!, longer.End!, 0.05));
        var wider = M("52FF6B0").Values!;
        text = IfcEdit.Move(text, "52FF6B0", p => IfcEdit.Widen(p, wider.Start!, wider.End!, 0.025));
        var ifc = IfcExportReader.ReadText(text);
        Assert.Null(ifc.Error);
        // The model's test list has no sizes (they are not found in the DWG without Civil 3D): the NWC's are used as the model's.
        foreach (var o in objects)
            if (o.Values is { IsPipe: true } v && nwc.Objects.FirstOrDefault(e => e.Handle == o.Handle)?.Values is { } n) v.Outer = n.Outer;
        var r = ExportMatch.Compare(objects, null, ifc, null);
        foreach (var l in r.Findings.Where(f => f.Kind == ExportFinding.Moved)) output.WriteLine(l.Text);
        string Of(string h) => r.Findings.Single(f => f.Kind == ExportFinding.Moved && f.Handle == h).Text;
        Assert.Contains("its start is 20 mm away in plan", Of("52FF69E"));
        Assert.Contains("its end is 20 mm away in plan", Of("52FF69E"));
        Assert.DoesNotContain("level", Of("52FF69E"));
        Assert.Contains("its start level is", Of("52FF6A4"));
        Assert.DoesNotContain("away in plan", Of("52FF6A4"));
        Assert.Contains("its end is 50 mm away in plan", Of("52FF6AA"));
        Assert.DoesNotContain("its start is", Of("52FF6AA"));
        Assert.Contains("its outer size is 1250 mm in the model and 1300 mm in the IFC", Of("52FF6B0"));
        // Those four, and the three pipes that really changed after the export. Nothing else.
        Assert.Equal(7, r.Findings.Count(f => f.Kind == ExportFinding.Moved));
    }

    [Fact]
    public void Planted_mistakes_are_found()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (ifc, nwc) =>
        {
            ifc.Objects.RemoveAt(10);                                    // missing in the IFC
            nwc.Objects.RemoveAt(20); nwc.Objects.RemoveAt(300);         // two missing in the NWC
            var pipe = nwc.Objects.First(o => o.Handle == "B7501");      // 30 mm lower at its end, and another size
            pipe.Values!.End![2] -= 0.03;
            pipe.Values.Inner += 0.1;
            var manhole = nwc.Objects.First(o => o.Handle == "B7604");   // 10 mm east, another rim
            manhole.Values!.At![0] += 0.01;
            manhole.Values.Rim += 0.25;
            ifc.Objects.Add(new ExportObject { Handle = "FFFFF1", Type = "IFCBUILDINGELEMENTPROXY", Min = [1, 2, 3], Max = [2, 3, 4], ExactBox = true });
            nwc.Objects.Add(new ExportObject { Handle = "FFFFF2", Type = "AeccDbPipe" });
        });
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Missing));
        Assert.Equal(2, Count(r, "NWC", ExportFinding.Missing));
        Assert.Equal(1, Count(r, "IFC", ExportFinding.Extra));
        Assert.Equal(1, Count(r, "NWC", ExportFinding.Extra));
        var moved = r.Findings.Where(f => f.Kind == ExportFinding.Moved).ToList();
        Assert.Equal(2, moved.Count);
        Assert.Contains("its end level is", moved.Single(f => f.Handle == "B7501").Text);
        Assert.Contains("it is 10 mm away in plan", moved.Single(f => f.Handle == "B7604").Text);
        Assert.Contains("its rim level is", moved.Single(f => f.Handle == "B7604").Text);
        Assert.Equal(7, r.Findings.Count);
    }

    [Fact]
    public void Without_ids_an_export_is_said_as_not_compared()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (ifc, _) =>
        {
            ifc.HasHandles = false;
            foreach (var o in ifc.Objects) o.Handle = null;
        });
        Assert.Equal(619, r.Found["NWC"]);
        Assert.DoesNotContain("IFC", r.Compared);
        Assert.Contains(r.Notes, n => n.StartsWith("IFC: not compared. The file does not carry the Civil 3D object ids") && n.Contains("619 3D shapes"));
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void A_shifted_export_is_one_finding()
    {
        if (Folder("ksia998051") is not { } folder) return;
        var r = Run(folder, (_, nwc) =>
        {
            foreach (var o in nwc.Objects)
            {
                if (o.Values is not { } v) continue;
                if (v.IsPipe) { v.Start![0] += 500000; v.End![0] += 500000; }
                if (v.IsStructure) v.At![0] += 500000;
            }
        });
        var f = Assert.Single(r.Findings);
        Assert.Equal(ExportFinding.Shifted, f.Kind);
        Assert.Contains("500 km east", f.Text);
    }

    [Fact]
    public void Hsr_55001_data_fields_are_read_from_both_exports_and_are_the_same()
    {
        if (Folder("hsr55001") is not { } folder) return;
        var ifc = IfcExportReader.Read(Directory.GetFiles(folder, "*.ifc")[0]).Objects.Where(o => o.Handle is not null).ToDictionary(o => o.Handle!);
        var nwc = NwcExportReader.Read(Directory.GetFiles(folder, "*.nwc")[0]);
        int objects = 0, fields = 0;
        foreach (var n in nwc.Objects)
        {
            Assert.NotNull(n.Data);
            // 9 classification fields and 31 COBie fields on every pipe and structure, as the team's property sets define them.
            Assert.Equal(40, n.Data!.Count);
            Assert.StartsWith("Pr_", n.Data["Classification Parameters|Uniclass_2015_Pr_Code"]);
            Assert.StartsWith("Ss_", n.Data["Classification Parameters|Uniclass_2015_Ss_Code"]);
            Assert.True(n.Data.ContainsKey("Classification Parameters|Clash_Test_Code"));
            Assert.True(n.Data.ContainsKey("COBie Parameters|COBie.Type.Manufacturer"));
            var i = ifc[n.Handle!];
            // The NWC's values taken as the model's: the IFC of the same object must carry the same 40 fields.
            var model = new ModelObject { Handle = n.Handle!, Class = n.Type!, Data = n.Data };
            var diffs = new List<ExportDiff>();
            fields += ExportData.Compare(model, i, "IFC", diffs);
            Assert.Empty(diffs);
            objects++;
        }
        output.WriteLine($"{objects} objects, {fields} fields compared between the NWC and the IFC");
        Assert.Equal(48, objects);
        Assert.Equal(48 * 40, fields);
    }
}

/// <summary>Changes the points of one object in the text of an IFC file, to plant a mistake for a test.</summary>
internal static class IfcEdit
{
    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    public static string Move(string text, string handle, Func<double[], double[]> change)
    {
        var lines = text.Split('\n');
        var at = new Dictionary<int, int>();
        for (int i = 0; i < lines.Length; i++)
        {
            var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"^#(\d+)\s*=");
            if (m.Success) at[int.Parse(m.Groups[1].Value)] = i;
        }
        int product = -1;
        foreach (var kv in at)
        {
            var m = System.Text.RegularExpressions.Regex.Match(lines[kv.Value], @"=\s*IFC[A-Z]+\('([^']{22})'");
            if (m.Success && IfcExportReader.Decode(m.Groups[1].Value) is { } id && id.Low.ToString("X") == handle) { product = kv.Value; break; }
        }
        Assert.True(product >= 0, "object " + handle + " is not in the IFC");
        // The shape is the last reference of the product; from there every point reached is one of its own.
        var refs = System.Text.RegularExpressions.Regex.Matches(lines[product], @"#(\d+)").Cast<System.Text.RegularExpressions.Match>().Select(m => int.Parse(m.Groups[1].Value)).ToList();
        var todo = new Stack<int>();
        todo.Push(refs[refs.Count - 1]);
        var seen = new HashSet<int>();
        int changed = 0;
        while (todo.Count > 0)
        {
            int id = todo.Pop();
            if (!seen.Add(id) || !at.TryGetValue(id, out int line)) continue;
            var l = lines[line];
            if (l.Contains("IFCGEOMETRICREPRESENTATION") || l.Contains("IFCSTYLEDITEM")) continue;
            var p = System.Text.RegularExpressions.Regex.Match(l, @"IFCCARTESIANPOINT\(\(([^)]*)\)\)");
            if (p.Success)
            {
                var v = p.Groups[1].Value.Split(',').Select(x => double.Parse(x, Inv)).ToArray();
                var w = change(v);
                lines[line] = l.Substring(0, p.Groups[1].Index) + string.Join(",", w.Select(x => x.ToString("R", Inv))) + l.Substring(p.Groups[1].Index + p.Groups[1].Length);
                changed++;
                continue;
            }
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l.Substring(l.IndexOf('=') + 1), @"#(\d+)")) todo.Push(int.Parse(m.Groups[1].Value));
        }
        Assert.True(changed > 8, "the points of " + handle + " were not found");
        return string.Join("\n", lines);
    }

    /// <summary>Points of the half near <paramref name="end"/> move further out along the pipe.</summary>
    public static double[] Stretch(double[] p, double[] start, double[] end, double by)
    {
        double[] d = [end[0] - start[0], end[1] - start[1], end[2] - start[2]];
        double len = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        double t = ((p[0] - start[0]) * d[0] + (p[1] - start[1]) * d[1] + (p[2] - start[2]) * d[2]) / len;
        return t < len / 2 ? p : [p[0] + d[0] / len * by, p[1] + d[1] / len * by, p[2] + d[2] / len * by];
    }

    /// <summary>Every point moves away from the pipe's centre line, so the diameter grows by twice <paramref name="by"/> on the outer ring.</summary>
    public static double[] Widen(double[] p, double[] start, double[] end, double by)
    {
        double[] d = [end[0] - start[0], end[1] - start[1], end[2] - start[2]];
        double len = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        double t = ((p[0] - start[0]) * d[0] + (p[1] - start[1]) * d[1] + (p[2] - start[2]) * d[2]) / len;
        double[] r = [p[0] - start[0] - d[0] / len * t, p[1] - start[1] - d[1] / len * t, p[2] - start[2] - d[2] / len * t];
        double rl = Math.Sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2]);
        return rl < 1e-9 ? p : [p[0] + r[0] / rl * by, p[1] + r[1] / rl * by, p[2] + r[2] / rl * by];
    }
}
