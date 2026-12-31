using System.Text;
using BimChecker.Core;
using BimChecker.Core.Engine;

// accoreconsole.exe [/i drawing] [/ld module] [/p profile] [/product C3D] [/readonly] /s script
Console.OutputEncoding = Encoding.Unicode;
Console.WriteLine("AutoCAD Core Engine Console (stand-in for tests)");
Console.WriteLine("Arguments: " + string.Join(" ", args));
string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var script = Arg("/s") is { } s && File.Exists(s) ? File.ReadAllText(s) : "";
if (!script.Contains("BIMCHECKENGINE") || !script.Contains("NETLOAD")) { Console.WriteLine("The script does not start the engine: " + script); return 1; }
// Like a real console: the engine is only there when its file is.
var dll = script.Split('"').FirstOrDefault(p => p.EndsWith("BimChecker.Civil3D.Engine.dll", StringComparison.OrdinalIgnoreCase));
if (dll is null || !File.Exists(dll)) { Console.WriteLine("Cannot load assembly: " + dll); return 1; }
var jobFile = Environment.GetEnvironmentVariable(EngineJob.Variable);
if (jobFile is null || !File.Exists(jobFile)) { Console.WriteLine("No job"); return 1; }
var job = EngineJob.FromJson(File.ReadAllText(jobFile));
File.WriteAllText(job.Progress, "starting");
var answer = new EngineAnswer { Version = ToolVersion.Number, Product = "Civil 3D 2026 (stand-in)", Seconds = 0.5 };
if (job.Kind == EngineJob.Model)
{
    var open = Arg("/i");
    if (open is null || !File.Exists(open)) { Console.WriteLine("Cannot find the specified drawing file."); return 1; }
    File.WriteAllText(job.Progress, "reading pipe networks");
    Thread.Sleep(1500);
    var name = Path.GetFileNameWithoutExtension(open);
    var m = new ModelSnapshot { Platform = "civil3D", FileName = name, FilePath = open, ReadBy = answer.Product, ReadAt = DateTime.Now };
    m.Document["FileName"] = name;
    m.Document["ModelKind"] = "3D";
    m.Document["CoordinateSystem"] = "UTM84-40N";
    int id = 1;
    foreach (var l in new[] { "0", "C-ANNO-TABL-PATT", "Wrong layer" }) m.Elements.Add(new SnapshotElement { Id = (id++).ToString("X"), Kind = "Layer", Name = l, Props = { ["Name"] = l, ["ObjectCount"] = "3" } });
    foreach (var n in new[] { "JCB_TRN_SU_EX_EGL_1B1_031", "JCB-TRN-SU-EX-EGL-1B1-031" }) m.Elements.Add(new SnapshotElement { Id = (id++).ToString("X"), Kind = "Civil3DObject", Name = n, Props = { ["Name"] = n } });
    answer.Model = m;
}
answer.Save(job.Answer);
Console.WriteLine("Done.");
return 0;
