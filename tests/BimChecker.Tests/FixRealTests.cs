using System.Text.Json;
using BimChecker.Core.Engine;
using BimChecker.Core.Fixes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;
using ClosedXML.Excel;
using Xunit.Abstractions;

namespace BimChecker.Tests;

/// <summary>
/// The whole round on collected models: check, Excel, tick everything that has a suggestion, apply, check again. Client
/// files stay out of the repository: the folder named by BIMCHECK_COLLECTED holds one folder with a reference.json per model.
/// </summary>
public class FixRealTests(ITestOutputHelper output)
{
    private static ModelSnapshot Snapshot(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        string S(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        IEnumerable<JsonElement> List(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
        var m = new ModelSnapshot { Platform = "civil3D", FileName = Path.GetFileNameWithoutExtension(S(root, "fileName")) + ".dwg" };
        m.Document["CustomPropertiesRead"] = "true";
        foreach (var k in new[] { "Surface", "Alignment", "Profile", "ProfileView", "PipeNetwork", "PressureNetwork", "Pipe", "Structure", "PressurePart", "Layer", "Civil3DObject" }) m.Collection("kinds." + k);
        var layers = new Dictionary<string, int>();
        SnapshotElement Add(JsonElement o, string kind, string? also)
        {
            var e = new SnapshotElement { Id = S(o, "id"), Kind = kind, Category = kind, Name = S(o, "name") };
            if (also is not null) e.AlsoKinds = [also];
            e.Props["Name"] = e.Name;
            if (S(o, "layer") is { Length: > 0 } l) { e.Props["Layer"] = l; layers[l] = layers.TryGetValue(l, out var n) ? n + 1 : 1; }
            m.Elements.Add(e);
            return e;
        }
        foreach (var o in List(root, "surfaces")) Add(o, "Surface", "Civil3DObject");
        foreach (var o in List(root, "alignments")) 
        {
            var a = Add(o, "Alignment", "Civil3DObject");
            int n = 0;
            // The collected data has no id for a profile: one is made up here.
            foreach (var p in List(o, "profiles"))
            {
                var e = Add(p, "Profile", "Civil3DObject");
                e.Id = a.Id + "F" + (n++).ToString("X");
                (e.Props["AlignmentName"], e.Props["AlignmentId"], e.Props["ProfileType"]) = (a.Name, a.Id, S(p, "kind"));
            }
        }
        foreach (var o in List(root, "networks")) Add(o, S(o, "kind") == "pressure" ? "PressureNetwork" : "PipeNetwork", "Civil3DObject");
        foreach (var o in List(root, "parts"))
        {
            var kind = S(o, "kind");
            var e = Add(o, kind, kind.StartsWith("Pressure") ? "PressurePart" : "NetworkPart");
            (e.Props["NetworkName"], e.Props["PartFamily"], e.Props["PartSize"], e.Props["Description"]) = (S(o, "network"), S(o, "family"), S(o, "size"), S(o, "description"));
            if (o.TryGetProperty("props", out var props)) foreach (var p in props.EnumerateObject())
            {
                e.Props[p.Name] = p.Value.ToString();
                if (p.Name.StartsWith("Classification Parameters.")) e.Props[p.Name.Substring("Classification Parameters.".Length)] = p.Value.ToString();
            }
        }
        foreach (var o in List(root, "lines")) if (S(o, "layer") is { Length: > 0 } l) layers[l] = layers.TryGetValue(l, out var n) ? n + 1 : 1;
        int id = 0xF00000;
        foreach (var l in layers) { var e = new SnapshotElement { Id = (id++).ToString("X"), Kind = "Layer", Category = "Layers", Name = l.Key }; e.Props["Name"] = l.Key; e.Props["ObjectCount"] = l.Value.ToString(); e.Props["CanPurge"] = "false"; m.Elements.Add(e); }
        return m;
    }

    private sealed class Applier(ModelSnapshot m) : IFixApplier
    {
        private SnapshotElement E(string id) => m.Elements.Single(e => e.Id == id);
        public void RenameObject(string id, string name)
        {
            var e = E(id);
            Assert.DoesNotContain(m.Elements, x => x != e && x.Kind == e.Kind && x.Name == name && x.Get("AlignmentId") == e.Get("AlignmentId"));
            if (e.Kind.EndsWith("Network")) foreach (var p in m.Elements.Where(x => x.Get("NetworkName") == e.Name)) p.Props["NetworkName"] = name;
            e.Name = name; e.Props["Name"] = name;
        }
        public void RenameLayer(string id, string name) { Assert.DoesNotContain(m.Elements, x => x.Kind == "Layer" && x.Id != id && x.Name == name); E(id).Name = name; E(id).Props["Name"] = name; }
        public int MoveToLayer(string id, string layer) { Assert.Contains(m.Elements, x => x.Kind == "Layer" && x.Name == layer); m.Elements.Remove(E(id)); return 1; }
        public void SetValue(string id, string field, string value) => E(id).Props[field] = value;
    }

    [Fact]
    public void Check_tick_apply_and_check_again()
    {
        if (Environment.GetEnvironmentVariable("BIMCHECK_COLLECTED") is not { Length: > 0 } root) return;
        var hsr = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var profile = ProjectProfile.Load(Path.Combine(hsr, "hsr.project-profile.json"));
        var files = Directory.GetFiles(root, "reference.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (var file in files.OrderBy(f => f))
        {
            var m = Snapshot(file);
            var midp = Path.Combine(Fixtures.TempDir(), "midp.xlsx");
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("Documents");
                ws.Cell(1, 1).Value = "Number"; ws.Cell(1, 2).Value = "Current Design Stage";
                ws.Cell(2, 1).Value = Path.GetFileNameWithoutExtension(m.FileName); ws.Cell(2, 2).Value = "DCP3";
                wb.SaveAs(midp);
            }
            AccSummary Check() => AccSummary.From(new[] { "model", "nongraphical" }.ToDictionary(t => t, t => (CheckReport?)new CheckRunner(RuleSetLoader.Load(Path.Combine(hsr, $"hsr-{t}.rules.json")), profile,
                new CheckOptions { IncludeProposed = true, MaxFindingsPerRule = 5000, Register = DocumentRegister.Load(midp, "Documents", "Number") }).Run(m)), m.FileName);
            var path = Path.Combine(Fixtures.TempDir(), "findings.xlsx");
            Check().SaveExcel(path);
            if (Environment.GetEnvironmentVariable("BIMCHECK_OUT") is { Length: > 0 } keep) File.Copy(path, Path.Combine(keep, Path.GetFileNameWithoutExtension(m.FileName) + " - findings.xlsx"), true);
            var w = FixWorkbook.Read(path);
            foreach (var r in w.Rows) if (r.New.Length > 0) r.Tick = "Yes";
            var open = new FixModel { FileName = m.FileName };
            foreach (var e in m.Elements)
                if (e.Kind == "Layer") open.Layers.Add(new FixLayer { Id = e.Id, Name = e.Name! });
                else
                {
                    var o = open.Objects[e.Id] = new FixObject { Id = e.Id, Kind = e.Kind, Name = e.Name!, Scope = e.Kind == "Profile" ? e.Get("AlignmentId")! : "" };
                    foreach (var p in e.Props) o.Fields[p.Key] = new FixField { Value = p.Value ?? "" };
                    foreach (var r in w.Rows.Where(r => r.Id == e.Id && !o.Fields.ContainsKey(r.Field))) o.Fields[r.Field] = new FixField { State = FieldState.CanAttach, Set = "x" };
                }
            var plan = FixPlan.Make(w, open);
            FixRun.Apply(plan, new Applier(m));
            output.WriteLine($"{m.FileName}: {w.Rows.Count} rows, {plan.Steps.Count} with a suggestion ({string.Join(", ", plan.Steps.GroupBy(s => s.Row.What).Select(g => $"{g.Key} {g.Count()}"))}), without: {string.Join(", ", w.Rows.Where(r => r.New == "").GroupBy(r => r.Field).Select(g => $"{g.Key} {g.Count()}"))}");
            foreach (var s in plan.Steps.Where(s => s.State != FixState.Done)) output.WriteLine($"   NOT DONE {s.Row.Object} {s.Row.Now} -> {s.Row.New}: {s.Note}");
            Assert.DoesNotContain(plan.Steps, s => s.State == FixState.Failed);
            // What was applied is right in the eyes of the checker: none of those rows comes back.
            var second = Path.Combine(Fixtures.TempDir(), "again.xlsx");
            Check().SaveExcel(second);
            var left = FixWorkbookRows(second);
            foreach (var s in plan.Steps.Where(s => s.State == FixState.Done && left.Any(r => r.Id == s.Row.Id && r.Field == s.Row.Field)))
            {
                var r = left.First(r => r.Id == s.Row.Id && r.Field == s.Row.Field);
                output.WriteLine($"   COMES BACK {r.Object} {r.Field} {r.Now} -> {r.New}");
            }
            Assert.DoesNotContain(plan.Steps, s => s.State == FixState.Done && left.Any(r => r.Id == s.Row.Id && r.Field == s.Row.Field));
        }
    }

    private static List<FixRow> FixWorkbookRows(string path) => XlsxTable.SheetNames(path).Contains(FixWorkbook.SheetName) ? FixWorkbook.Read(path).Rows : [];
}
