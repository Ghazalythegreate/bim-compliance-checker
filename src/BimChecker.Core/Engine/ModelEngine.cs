using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BimChecker.Core.Drawings;
using BimChecker.Core.Reference;

namespace BimChecker.Core.Engine;

/// <summary>What the app asks of the engine inside Civil 3D's Core Console: read the drawing that is open there.</summary>
public sealed class EngineJob
{
    public const string Model = "model", Drawing = "drawing", Probe = "probe";
    /// <summary>The name of the environment variable that carries the path of the job file to the console.</summary>
    public const string Variable = "BIMCHECK_JOB";

    public string Kind { get; set; } = Model;
    /// <summary>The model the console opened (for the log), or the drawing to read from its file.</summary>
    public string Path { get; set; } = "";
    public string Answer { get; set; } = "";
    /// <summary>A small text file the engine rewrites with the step it is in.</summary>
    public string Progress { get; set; } = "";
    public List<string> Parameters { get; set; } = [];
    public Dictionary<string, double> Tolerances { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, ModelSnapshot.JsonOptions);
    public static EngineJob FromJson(string json) => JsonSerializer.Deserialize<EngineJob>(json, ModelSnapshot.JsonOptions) ?? new EngineJob();
}

/// <summary>What the engine answers.</summary>
public sealed class EngineAnswer
{
    public string Version { get; set; } = "";
    /// <summary>"Civil 3D 2026".</summary>
    public string Product { get; set; } = "";
    public ModelSnapshot? Model { get; set; }
    /// <summary>The geometry of the parts (<see cref="ModelSnapshot.Reference"/>), which the snapshot itself does not save.</summary>
    public string? Reference { get; set; }
    public DrawingFile? Drawing { get; set; }
    public string? Error { get; set; }
    public double Seconds { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, ModelSnapshot.JsonOptions);

    private static readonly JsonSerializerOptions Compact = new(ModelSnapshot.JsonOptions) { WriteIndented = false };

    /// <summary>
    /// Writes the answer, complete before it gets its name: the app never sees half an answer. Straight to the file and
    /// without line breaks: a large model gives hundreds of megabytes of text otherwise.
    /// </summary>
    public void Save(string path)
    {
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            JsonSerializer.Serialize(stream, this, Compact);
        if (File.Exists(path)) File.Delete(path);
        File.Move(path + ".tmp", path);
    }

    public static EngineAnswer Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Fold(JsonSerializer.Deserialize<EngineAnswer>(stream, Compact) ?? new EngineAnswer());
    }

    public static EngineAnswer FromJson(string json) => Fold(JsonSerializer.Deserialize<EngineAnswer>(json, ModelSnapshot.JsonOptions) ?? new EngineAnswer());

    private static EngineAnswer Fold(EngineAnswer a)
    {
        if (a.Model is { } m)
        {
            // The same care as ModelSnapshot.FromJson: names are matched without regard to case.
            m.Document = new Dictionary<string, string?>(m.Document, StringComparer.OrdinalIgnoreCase);
            m.Collections = new Dictionary<string, List<SnapshotItem>>(m.Collections, StringComparer.OrdinalIgnoreCase);
            m.CollectionNotes = new Dictionary<string, string>(m.CollectionNotes, StringComparer.OrdinalIgnoreCase);
            foreach (var e in m.Elements) Fold(e);
            if (a.Reference is { Length: > 0 } r) m.Reference = ReferenceModel.FromJson(r);
        }
        foreach (var e in (a.Drawing?.Sheets.Select(s => s.TitleBlock).OfType<SnapshotElement>() ?? []).Concat(a.Drawing?.Layers ?? [])) Fold(e);
        return a;
    }

    private static void Fold(SnapshotElement e)
    {
        e.Props = new Dictionary<string, string?>(e.Props, StringComparer.OrdinalIgnoreCase);
        if (e.Unsure is not null) e.Unsure = new Dictionary<string, string>(e.Unsure, StringComparer.OrdinalIgnoreCase);
        if (e.FieldBoxes is not null) e.FieldBoxes = new Dictionary<string, FieldBox>(e.FieldBoxes, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>A Civil 3D on this computer that can read models in the background.</summary>
public sealed class EngineInstall
{
    /// <summary>"2026".</summary>
    public string Version { get; set; } = "";
    /// <summary>The folder of acad.exe.</summary>
    public string Folder { get; set; } = "";
    /// <summary>accoreconsole.exe.</summary>
    public string Console { get; set; } = "";
    /// <summary>The Civil 3D profile ("&lt;&lt;C3D_Metric&gt;&gt;"), when one was found.</summary>
    public string? Profile { get; set; }
    /// <summary>Our engine, in a folder Civil 3D trusts.</summary>
    public string EngineDll { get; set; } = "";

    /// <summary>The newest Civil 3D that also has our engine installed for it; else null and why.</summary>
    public static EngineInstall? Pick(IEnumerable<EngineInstall> found, out string? why)
    {
        var all = found.OrderByDescending(i => i.Version, StringComparer.Ordinal).ToList();
        why = null;
        if (all.FirstOrDefault(i => File.Exists(i.Console) && File.Exists(i.EngineDll)) is { } best) return best;
        why = all.Count == 0 ? "Civil 3D 2024, 2025 or 2026 was not found on this computer"
            : all.Any(i => File.Exists(i.Console)) ? $"the checker's engine for Civil 3D {all[0].Version} is not installed (run Install.cmd again)"
            : $"Civil 3D {all[0].Version} has no Core Console (accoreconsole.exe) in {all[0].Folder}";
        return null;
    }
}

/// <summary>
/// Reads Civil 3D models without opening Civil 3D's window. Each model gets its own Core Console (accoreconsole.exe, a
/// part of Civil 3D): it opens the model read-only, our engine reads it and writes what it read to a file, and it ends.
/// The checks then run here. A model that closes the console cannot take anything else with it.
/// How the console must be started for Civil 3D objects differs between versions and is not fully documented, so the
/// first model tries the known ways in turn; the one that works is kept (<see cref="Way"/>).
/// </summary>
public sealed class ModelEngine
{
    private readonly EngineInstall? _install;
    private readonly string _why;
    private readonly Action<string> _log;
    private readonly TimeSpan _limit, _start;

    /// <summary>The way of starting the console that worked ("1" to "4"); set it from the last run to skip the trying.</summary>
    public string? Way { get; set; }
    /// <summary>Open the model with the console's read-only switch. Switched off when the console does not start with it.</summary>
    public bool ReadOnly { get; set; } = true;
    private bool _proved;
    /// <summary>The Civil 3D used, or null when there is none.</summary>
    public EngineInstall? Install => _install;
    /// <summary>Why there is none.</summary>
    public string Why => _why;

    /// <param name="install">Null: no model can be read; <paramref name="why"/> says why.</param>
    /// <param name="limit">A model that takes longer is given up; null = 40 minutes.</param>
    /// <param name="start">How long the console gets to start with an empty drawing and load our engine; null = 3 minutes.</param>
    public ModelEngine(EngineInstall? install, string? why, Action<string> log, TimeSpan? limit = null, TimeSpan? start = null)
    {
        _install = install;
        _why = why ?? "Civil 3D was not found";
        _log = log;
        _limit = limit ?? TimeSpan.FromMinutes(40);
        _start = start ?? TimeSpan.FromMinutes(3);
    }

    private const string Ended = "Civil 3D's console ended while reading";
    public const string UseAddin = "Open Civil 3D, type BIMCHECK and check the same folder: answer Yes to go on, and only the files that are left are checked there.";

    /// <summary>One way of starting the console.</summary>
    public sealed class StartWay
    {
        public string Name = "", Says = "";
        public bool Aec, Profile, Product, Lisp;
    }

    public static readonly IReadOnlyList<StartWay> Ways =
    [
        new() { Name = "1", Says = "Civil 3D profile and AEC base", Aec = true, Profile = true, Product = true, Lisp = true },
        new() { Name = "2", Says = "the same, with the load lines written as plain commands", Aec = true, Profile = true, Product = true },
        new() { Name = "3", Says = "product Civil 3D only", Product = true, Lisp = true },
        new() { Name = "4", Says = "plain Core Console", Lisp = true },
    ];

    /// <summary>The command line of the console for one way.</summary>
    public static string Arguments(EngineInstall i, StartWay w, string? drawing, string script, bool readOnly = true)
    {
        var a = new StringBuilder();
        if (drawing is not null) a.Append("/i ").Append(Quote(drawing)).Append(' ');
        if (w.Aec) a.Append("/ld ").Append(Quote(Path.Combine(i.Folder, "AecBase.dbx"))).Append(' ');
        if (w.Profile && i.Profile is { Length: > 0 } p) a.Append("/p ").Append(Quote(p)).Append(' ');
        if (w.Product) a.Append("/product \"C3D\" ");
        if (readOnly && drawing is not null) a.Append("/readonly ");
        return a.Append("/s ").Append(Quote(script)).ToString();
    }

    private static string Quote(string s) => "\"" + s + "\"";

    /// <summary>The script the console runs: load Civil 3D's own .NET part, load our engine, start it.</summary>
    public static string Script(EngineInstall i, StartWay w)
    {
        var lines = new List<string>();
        foreach (var dll in new[] { Path.Combine(i.Folder, "C3D", "AeccDbMgd.dll"), i.EngineDll })
            lines.Add(w.Lisp ? "(command \"_.NETLOAD\" \"" + dll.Replace('\\', '/') + "\")" : "NETLOAD \"" + dll + "\"");
        lines.Add("BIMCHECKENGINE");
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Reads a model. Throws <see cref="InvalidOperationException"/> with a sentence for the person when it cannot.</summary>
    /// <param name="tell">Progress, about four times a second; throws <see cref="OperationCanceledException"/> on Stop.</param>
    public ModelSnapshot ReadModel(string path, ICollection<string> parameters, IDictionary<string, double> tolerances, Action<string> tell)
    {
        var a = Run(new EngineJob { Kind = EngineJob.Model, Path = path, Parameters = parameters.ToList(), Tolerances = new Dictionary<string, double>(tolerances) }, path, tell);
        var m = a.Model ?? throw new InvalidOperationException("The engine gave no model data. " + UseAddin);
        m.ReadNotes.Add($"Read in the background by {a.Product}, without opening its window.");
        return m;
    }

    /// <summary>Reads a drawing the background reader could not read, with Civil 3D's own DWG reader. Null and why when it cannot.</summary>
    public DrawingFile? ReadDrawing(string path, Action<string> tell, out string? problem)
    {
        problem = null;
        try { return Run(new EngineJob { Kind = EngineJob.Drawing, Path = path }, null, tell).Drawing; }
        catch (InvalidOperationException ex) { problem = ex.Message; return null; }
    }

    /// <summary>
    /// Finds the way of starting the console that gives Civil 3D objects, on an empty drawing (some seconds each).
    /// Null and why when none does.
    /// </summary>
    public StartWay? Prove(Action<string> tell, out string? problem)
    {
        problem = null;
        if (_install is null) { problem = _why; return null; }
        foreach (var way in Ways)
        {
            var clock = Stopwatch.StartNew();
            var (answer, why, _) = Once(new EngineJob { Kind = EngineJob.Probe }, null, way, false, _ => tell($"Starting Civil 3D {_install.Version} in the background (trying way {way.Name} of {Ways.Count})..."), _start);
            var seconds = clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
            if (answer is { Error: null })
            {
                _log($"Model engine: way {way.Name} works on this computer ({way.Says}), {answer.Product}, started in {seconds} s");
                Way = way.Name;
                _proved = true;
                return way;
            }
            problem = answer?.Error ?? why;
            _log($"Model engine: way {way.Name} ({way.Says}) does not work, {seconds} s: {problem}");
        }
        return null;
    }

    private EngineAnswer Run(EngineJob job, string? open, Action<string> tell)
    {
        var name = Path.GetFileName(job.Path);
        if (_install is null) throw new InvalidOperationException($"Not read: {_why}. {(job.Kind == EngineJob.Model ? "A model can only be read by Civil 3D. " : "")}{UseAddin}");
        bool again = false;
        for (int attempt = 0; ; attempt++)
        {
            var way = Ways.FirstOrDefault(w => w.Name == Way) ?? Prove(tell, out var none)
                ?? throw new InvalidOperationException($"Civil 3D {_install.Version} could not be started in the background ({none}). {UseAddin}");
            var clock = Stopwatch.StartNew();
            var (answer, problem, loaded) = Once(job, open, way, ReadOnly, tell, _limit);
            var seconds = clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
            if (answer is not null)
            {
                _proved = true;
                _log($"Model engine | {name} | {seconds} s, of which reading {answer.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s | {answer.Product}, way {way.Name}{(ReadOnly ? "" : ", not read-only")}{(answer.Error is null ? "" : " | NOT READ: " + answer.Error)}");
                if (answer.Error is not null) throw new InvalidOperationException(answer.Error + " " + UseAddin);
                if (answer.Version != ToolVersion.Number) throw new InvalidOperationException($"The installed engine is version {answer.Version}, not {ToolVersion.Number}. Run Install.cmd again.");
                return answer;
            }
            _log($"Model engine | {name} | no answer after {seconds} s, way {way.Name}{(ReadOnly ? ", read-only" : "")}: {problem}");
            // The console closed on this model. The engine remembers the step it was in and leaves it out the next time
            // (as the add-in does), so one more try can read the rest; the result then names the step that was left out.
            if (loaded && problem!.StartsWith(Ended, StringComparison.Ordinal) && !again) { again = true; continue; }
            if (!loaded && attempt < 3)
            {
                // A way remembered from an earlier day may no longer work: find it again, once.
                if (!_proved) { Way = null; _proved = true; continue; }
                // An older console may not know the read-only switch. Nothing is ever saved either way.
                if (ReadOnly && open is not null) { ReadOnly = false; continue; }
            }
            throw new InvalidOperationException($"Civil 3D {_install.Version} could not read this file in the background ({problem}). {UseAddin}");
        }
    }

    /// <returns>The answer; or the problem, and whether our engine had started.</returns>
    private (EngineAnswer?, string?, bool) Once(EngineJob job, string? open, StartWay way, bool readOnly, Action<string> tell, TimeSpan limit)
    {
        var i = _install!;
        var folder = Path.Combine(Path.GetTempPath(), "BimChecker-engine", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Process? process = null;
        try
        {
            job.Answer = Path.Combine(folder, "answer.json");
            job.Progress = Path.Combine(folder, "progress.txt");
            var jobFile = Path.Combine(folder, "job.json");
            var script = Path.Combine(folder, "engine.scr");
            File.WriteAllText(jobFile, job.ToJson());
            File.WriteAllText(script, Script(i, way), Encoding.Default);
            var start = new ProcessStartInfo(i.Console, Arguments(i, way, open, script, readOnly))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            };
            start.Environment[EngineJob.Variable] = jobFile;
            var output = new ConsoleText();
            try { process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start it"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (null, "the Core Console could not be started: " + ex.Message, false); }
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            output.Follow(process.StandardOutput.BaseStream);
            output.Follow(process.StandardError.BaseStream);
            // Nobody answers a question of the console: it must not wait for one.
            try { process.StandardInput.Close(); } catch (Exception) { }

            var clock = Stopwatch.StartNew();
            string step = "";
            while (!File.Exists(job.Answer) && !process.HasExited)
            {
                try { if (File.Exists(job.Progress)) step = File.ReadAllText(job.Progress).Trim(); } catch (Exception) { }
                if (clock.Elapsed > limit)
                {
                    Kill(process);
                    return (null, $"it took more than {(limit.TotalMinutes >= 1 ? limit.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes" : limit.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " seconds")}. The console said: {output.Tail()}", step.Length > 0);
                }
                tell(step.Length > 0 ? "In the background: " + step + "..." : "Opening the file in the background, without Civil 3D's window...");
                Thread.Sleep(250);
            }
            // The answer has its name only when it is complete. The console may take a moment to end after it.
            if (!File.Exists(job.Answer)) Thread.Sleep(300);
            if (File.Exists(job.Answer))
            {
                if (!process.WaitForExit(15000)) Kill(process);
                return (EngineAnswer.Load(job.Answer), null, true);
            }
            bool ran = File.Exists(job.Progress);
            return (null, (ran ? Ended : "the engine was not loaded") + $" (code {Code(process)}). The console said: {output.Tail()}", ran);
        }
        catch (OperationCanceledException) { if (process is not null) Kill(process); throw; }
        catch (Exception ex) { if (process is not null) Kill(process); return (null, ex.Message, false); }
        finally
        {
            try { process?.Dispose(); } catch (Exception) { }
            try { Directory.Delete(folder, true); } catch (Exception) { }
        }
    }

    private static int Code(Process p) { try { return p.ExitCode; } catch (Exception) { return 0; } }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
    }

    /// <summary>What a console wrote, read on its own thread so the console never waits for us. The Core Console writes UTF-16.</summary>
    public sealed class ConsoleText
    {
        private readonly object _lock = new();
        private readonly List<MemoryStream> _parts = [];

        public void Follow(Stream stream)
        {
            var part = new MemoryStream();
            lock (_lock) _parts.Add(part);
            new Thread(() =>
            {
                var buffer = new byte[4096];
                try
                {
                    int n;
                    while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                        lock (_lock) { if (part.Length < 4 << 20) part.Write(buffer, 0, n); }
                }
                catch (Exception) { }
            }) { IsBackground = true, Name = "BIM checker console output" }.Start();
        }

        /// <summary>The last lines, on one line, for a message and the log.</summary>
        public string Tail(int most = 600)
        {
            var text = new StringBuilder();
            lock (_lock) foreach (var p in _parts) text.Append(Decode(p.ToArray())).Append('\n');
            var lines = text.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0);
            var all = string.Join(" | ", lines);
            return all.Length == 0 ? "(nothing)" : all.Length <= most ? all : "..." + all.Substring(all.Length - most);
        }

        /// <summary>UTF-16 when every second byte is mostly zero, else UTF-8.</summary>
        public static string Decode(byte[] bytes)
        {
            if (bytes.Length == 0) return "";
            int zeros = 0;
            for (int k = 1; k < bytes.Length; k += 2) if (bytes[k] == 0) zeros++;
            var text = zeros * 4 > bytes.Length ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
            // The console draws its prompt with backspaces.
            return new string(text.Where(c => c == '\n' || c == '\r' || c == '\t' || !char.IsControl(c)).ToArray()).TrimStart('\uFEFF');
        }
    }
}
