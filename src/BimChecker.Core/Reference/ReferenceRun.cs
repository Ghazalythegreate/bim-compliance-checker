using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace BimChecker.Core.Reference;

/// <summary>
/// "Collect from a folder": reads many models one after the other. Each model is saved in the run's own folder as soon
/// as it is read, so nothing is lost when the run is stopped or the product closes; the same folder can be continued.
/// One bad model is reported by name and the rest go on. The models' own folder is never written to.
/// </summary>
public sealed class ReferenceRun
{
    public const string StateFile = "run.json";

    /// <summary>The folder the person picked.</summary>
    public string SourceFolder { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    /// <summary>The combined file was saved: the run is finished and is not offered again.</summary>
    public bool Saved { get; set; }
    public List<ReferenceRunItem> Models { get; set; } = [];

    /// <summary>Where this run is kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Folder { get; private set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public bool Stopped { get; private set; }

    /// <summary>Models still to read.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Waiting => Models.Count(m => m.State == ReferenceRunItem.WaitingState);

    /// <summary>The DWGs in a folder, sorted. A subfolder that cannot be opened is left out and reported.</summary>
    public static List<string> FindModels(string folder, bool subfolders, Action<string>? problem = null)
    {
        var list = new List<string>();
        var todo = new Stack<string>();
        todo.Push(folder);
        while (todo.Count > 0)
        {
            var at = todo.Pop();
            try
            {
                list.AddRange(Directory.GetFiles(at).Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)));
                if (subfolders) foreach (var d in Directory.GetDirectories(at)) todo.Push(d);
            }
            catch (Exception ex) { problem?.Invoke(at + ": " + ex.Message); }
        }
        return list.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ReferenceRun Start(string runsFolder, string sourceFolder, IEnumerable<string> files)
    {
        var name = ReferencePackage.SafeFileName(new DirectoryInfo(sourceFolder).Name) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss");
        var folder = Path.Combine(runsFolder, name);
        for (int i = 2; Directory.Exists(folder); i++) folder = Path.Combine(runsFolder, name + " (" + i + ")");
        var run = new ReferenceRun { SourceFolder = sourceFolder, Folder = folder };
        foreach (var f in files) run.Models.Add(new ReferenceRunItem { Path = f });
        if (run.Keep() is { } problem) throw new IOException(problem.Message, problem);
        return run;
    }

    /// <summary>The latest run on this folder that was not finished, or null.</summary>
    public static ReferenceRun? FindUnfinished(string runsFolder, string sourceFolder)
    {
        if (!Directory.Exists(runsFolder)) return null;
        ReferenceRun? best = null;
        foreach (var d in Directory.GetDirectories(runsFolder))
        {
            ReferenceRun? run;
            try { run = Open(d); } catch (Exception) { continue; }
            if (run is null || run.Saved || !SamePath(run.SourceFolder, sourceFolder)) continue;
            if (best is null || run.StartedAt > best.StartedAt) best = run;
        }
        return best;
    }

    public static ReferenceRun? Open(string runFolder)
    {
        var path = Path.Combine(runFolder, StateFile);
        var run = SafeFile.Read(path, text => JsonSerializer.Deserialize<ReferenceRun>(text, Engine.ModelSnapshot.JsonOptions));
        if (run is null) return null;
        run.Folder = runFolder;
        return run;
    }

    /// <summary>
    /// Gets an earlier run ready to go on with the files ticked now: models already read are kept unless the file changed
    /// since; a model that failed is tried again (it may have been locked); the model that was being read when the product closed is not tried again; files no longer ticked are dropped.
    /// </summary>
    public void Continue(IEnumerable<string> files)
    {
        var before = Models;
        Models = [];
        foreach (var f in files)
        {
            var old = before.FirstOrDefault(m => SamePath(m.Path, f));
            var changed = old?.FileTime is { } t && t != FileTimeOf(f);
            if (old is null || changed || old.State == ReferenceRunItem.WaitingState ||
                (old.State == ReferenceRunItem.FailedState && !old.ClosedCivil3D) || (old.State == ReferenceRunItem.ReadState && !File.Exists(PackagePath(old))))
                Models.Add(new ReferenceRunItem { Path = f });
            else
            {
                if (old.State == ReferenceRunItem.ReadingState)
                {
                    old.State = ReferenceRunItem.FailedState;
                    old.ClosedCivil3D = true;
                    old.Error = "Civil 3D closed while this model was being read, so it was not tried again. Open it on its own to see what is wrong.";
                }
                Models.Add(old);
            }
        }
        Write();
    }

    /// <summary>
    /// Reads every waiting model with <paramref name="read"/>. A model that fails is noted and the next one is read.
    /// <paramref name="read"/> gets a progress callback that throws <see cref="OperationCanceledException"/> when the
    /// person presses Stop; the model being read then goes back to waiting.
    /// </summary>
    public void ReadAll(Func<string, Action<string>, ReferenceModel> read, Func<bool> stop, Action<int, int, string, string> progress, Action<string>? log = null)
    {
        Stopped = false;
        for (int i = 0; i < Models.Count; i++)
        {
            var item = Models[i];
            if (item.State != ReferenceRunItem.WaitingState) continue;
            if (stop()) { Stopped = true; break; }
            var name = Path.GetFileName(item.Path);
            var started = DateTime.Now;
            void Tell(string text)
            {
                if (stop()) throw new OperationCanceledException();
                progress(i + 1, Models.Count, name, text);
            }
            item.State = ReferenceRunItem.ReadingState;
            item.FileTime = FileTimeOf(item.Path);
            Write();
            try
            {
                Tell("Opening...");
                var m = read(item.Path, Tell);
                m.FilePath ??= item.Path;
                m.Example.Status = ReferenceExample.NotSaid;
                item.Fill(m);
                item.Package = PackageName(item);
                ReferencePackage.Save(PackagePath(item), m);
                item.State = ReferenceRunItem.ReadState;
            }
            catch (OperationCanceledException)
            {
                Models[i] = new ReferenceRunItem { Path = item.Path };
                Stopped = true;
                Write();
                break;
            }
            catch (Exception ex)
            {
                Models[i] = item = new ReferenceRunItem { Path = item.Path, FileTime = item.FileTime, State = ReferenceRunItem.FailedState, Error = ex.Message };
                log?.Invoke($"Collect from folder, {name}: {ex}");
            }
            item.Seconds = Math.Round((DateTime.Now - started).TotalSeconds, 1);
            Write();
        }
    }

    /// <summary>
    /// Saves everything in one zip: one reference model file per model that was read and not left out, with the types and
    /// the approved / with problems choice the person made, and a summary of every model, the failed ones too.
    /// </summary>
    public int SaveAll(string path)
    {
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        int count = 0;
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            foreach (var item in Models.Where(m => m.State == ReferenceRunItem.ReadState && m.Status != ReferenceRunItem.LeftOut))
            {
                var m = ReferencePackage.Load(PackagePath(item));
                item.Apply(m);
                ReferencePackage.Save(PackagePath(item), m);
                zip.CreateEntryFromFile(PackagePath(item), "models/" + item.Package, CompressionLevel.NoCompression);
                count++;
            }
            ReferencePackage.Write(zip, "summary.csv", Csv());
            ReferencePackage.Write(zip, "README.txt",
                "Reference models collected from a folder by the BIM compliance checker (Civil 3D, \"Collect from a folder\").\r\n" +
                "models/      one reference model file per model (geometry, network types, approved or with problems)\r\n" +
                "summary.csv  what was read from each model, and the models that could not be read\r\n" +
                "The drawings themselves are not included.\r\n");
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
        Saved = Waiting == 0; // a stopped run can still go on after saving what there is
        Write();
        return count;
    }

    /// <summary>The models in a saved file: a collection from a folder, or a single reference model.</summary>
    public static IEnumerable<ReferenceModel> LoadAll(string path)
    {
        List<string> names;
        using (var zip = ZipFile.OpenRead(path))
        {
            if (zip.GetEntry("reference.json") is not null) names = [];
            else
            {
                names = zip.Entries.Where(e => e.FullName.StartsWith("models/", StringComparison.Ordinal) && e.Name.Length > 0).Select(e => e.FullName).ToList();
                if (names.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} holds no reference model.");
            }
        }
        if (names.Count == 0) { yield return ReferencePackage.Load(path); yield break; }
        foreach (var n in names)
        {
            var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ReferencePackage.Extension);
            ReferenceModel m;
            try
            {
                using (var zip = ZipFile.OpenRead(path)) zip.GetEntry(n)!.ExtractToFile(tmp);
                m = ReferencePackage.Load(tmp);
            }
            finally { try { File.Delete(tmp); } catch (Exception) { } }
            yield return m;
        }
    }

    public string PackagePath(ReferenceRunItem item) => Path.Combine(Folder, item.Package ?? "?");

    private bool _held;

    /// <summary>Keeps the run; as in the folder check, reading never stops because another program holds this file.</summary>
    public void Write() => Keep();

    private Exception? Keep()
    {
        try { Directory.CreateDirectory(Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex; }
        var problem = SafeFile.TryWrite(Path.Combine(Folder, StateFile), System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, Engine.ModelSnapshot.JsonOptions)), _held ? 0.5 : 5);
        _held = problem is not null;
        return problem;
    }

    private string PackageName(ReferenceRunItem item)
    {
        var name = ReferencePackage.SafeFileName(Path.GetFileNameWithoutExtension(item.Path)) + " - reference model";
        var unique = name;
        // The same file name can be in two subfolders.
        for (int i = 2; Models.Any(m => m != item && string.Equals(m.Package, unique + ReferencePackage.Extension, StringComparison.OrdinalIgnoreCase)); i++)
            unique = name + " (" + i + ")";
        return unique + ReferencePackage.Extension;
    }

    private string Csv()
    {
        static string Q(string? s)
        {
            s ??= "";
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        }
        var sb = new StringBuilder("\uFEFFModel,Result,This model is,Comment,Networks,Pipes,Structures,Pressure parts,Alignments,Surfaces,Blocks,Data references,Broken references,Types,Notes,File\r\n");
        foreach (var m in Models)
            sb.Append(string.Join(",", Q(m.Name), Q(m.ResultText), Q(m.StatusText), Q(m.Comment), m.Networks.Count, m.Pipes, m.Structures, m.PressureParts, m.Alignments,
                m.Surfaces, m.Blocks, m.References, m.BrokenReferences,
                Q(string.Join("; ", m.Networks.Select(n => n.Name + ": " + (n.Type is null ? "no type" : NetworkTypes.NameOf(n.Type))))),
                Q(m.Error ?? string.Join(" ", m.Notes)), Q(m.Path))).Append("\r\n");
        return sb.ToString();
    }

    private static DateTime? FileTimeOf(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; } catch (Exception) { return null; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>One model of the run: what was read (counts, networks) without its geometry, and what the person said about it.</summary>
public sealed class ReferenceRunItem
{
    public const string WaitingState = "waiting", ReadingState = "reading", ReadState = "read", FailedState = "failed";
    public const string LeftOut = "left-out";

    public string Path { get; set; } = "";
    public string State { get; set; } = WaitingState;
    public string? Error { get; set; }
    /// <summary>Civil 3D closed while reading this model: it is not tried again unless the file changes.</summary>
    public bool ClosedCivil3D { get; set; }
    public DateTime? FileTime { get; set; }
    public double Seconds { get; set; }
    /// <summary>File name of its reference model in the run's folder.</summary>
    public string? Package { get; set; }

    public int Pipes { get; set; }
    public int Structures { get; set; }
    public int PressureParts { get; set; }
    public int Alignments { get; set; }
    public int Surfaces { get; set; }
    public int Blocks { get; set; }
    public int Lines { get; set; }
    public int References { get; set; }
    public int BrokenReferences { get; set; }
    public List<RefNetwork> Networks { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    /// <summary>Part of the model could not be read.</summary>
    public bool Gaps { get; set; }

    /// <summary>"approved", "problems", "left-out", or empty while the person has not said.</summary>
    public string Status { get; set; } = "";
    public string? Comment { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

    [System.Text.Json.Serialization.JsonIgnore]
    public string ResultText => State switch
    {
        ReadState when Gaps || BrokenReferences > 0 => "Read, with gaps",
        ReadState when Pipes + Structures + PressureParts == 0 => "Read, no network parts",
        ReadState => "Read",
        FailedState => "Could not be read",
        _ => "Not read yet",
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusText => Status switch { "approved" => "Approved", "problems" => "With problems", LeftOut => "Leave out", _ => "" };

    internal void Fill(ReferenceModel m)
    {
        Pipes = m.Parts.Count(p => p.Kind == "Pipe");
        Structures = m.Parts.Count(p => p.Kind == "Structure");
        PressureParts = m.Parts.Count(p => p.Kind.StartsWith("Pressure", StringComparison.Ordinal));
        Alignments = m.Alignments.Count;
        Surfaces = m.Surfaces.Count;
        Blocks = m.Blocks.Count;
        Lines = m.Lines.Count;
        References = m.References.Count;
        BrokenReferences = m.References.Count(r => r.Broken);
        Networks = m.Networks;
        Notes = m.Notes;
        Gaps = m.Notes.Any(n => n.StartsWith("Could not read", StringComparison.Ordinal));
    }

    internal void Apply(ReferenceModel m)
    {
        for (int i = 0; i < m.Networks.Count && i < Networks.Count; i++)
        {
            m.Networks[i].Type = Networks[i].Type;
            m.Networks[i].Voltage = Networks[i].Type == "power" ? Networks[i].Voltage : null;
        }
        m.Example.Status = Status.Length == 0 ? ReferenceExample.NotSaid : Status;
        m.Example.Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment!.Trim();
    }
}
