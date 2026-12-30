using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BimChecker.Core.Engine;

namespace BimChecker.Core.Drawings;

/// <summary>What the add-in asks of the background reader program: read this drawing, write the answer there.</summary>
public sealed class ReaderRequest
{
    public string Path { get; set; } = "";
    /// <summary>The project profile (a JSON file): says where the title block boxes of a PDF are.</summary>
    public string? Profile { get; set; }
    public string Answer { get; set; } = "";

    public string ToJson() => JsonSerializer.Serialize(this, ModelSnapshot.JsonOptions);
    public static ReaderRequest FromJson(string json) => JsonSerializer.Deserialize<ReaderRequest>(json, ModelSnapshot.JsonOptions) ?? new ReaderRequest();
}

public sealed class ReaderStep
{
    public string Name { get; set; } = "";
    public double Seconds { get; set; }
}

/// <summary>What the background reader program answers.</summary>
public sealed class ReaderAnswer
{
    public string Version { get; set; } = "";
    public DrawingFile? File { get; set; }
    /// <summary>Why the file must be read another way, or null.</summary>
    public string? Error { get; set; }
    public List<ReaderStep> Steps { get; set; } = [];
    /// <summary>Lines for log.txt.</summary>
    public List<string> Log { get; set; } = [];
    public int Objects { get; set; }
    public long MemoryMb { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, ModelSnapshot.JsonOptions);

    public static ReaderAnswer FromJson(string json)
    {
        var a = JsonSerializer.Deserialize<ReaderAnswer>(json, ModelSnapshot.JsonOptions) ?? new ReaderAnswer();
        // JSON gives plain dictionaries; attribute names are matched without regard to case.
        foreach (var e in (a.File?.Sheets.Select(s => s.TitleBlock).OfType<SnapshotElement>() ?? []).Concat(a.File?.Layers ?? []))
        {
            e.Props = new Dictionary<string, string?>(e.Props, StringComparer.OrdinalIgnoreCase);
            if (e.Unsure is not null) e.Unsure = new Dictionary<string, string>(e.Unsure, StringComparer.OrdinalIgnoreCase);
            if (e.FieldBoxes is not null) e.FieldBoxes = new Dictionary<string, FieldBox>(e.FieldBoxes, StringComparer.OrdinalIgnoreCase);
        }
        return a;
    }
}

/// <summary>
/// Reads drawings with the background reader program, several at once, each in its own process: a fault or a very large
/// file cannot take Civil 3D with it, and the memory is free again when it ends. Files are started in the given order as
/// soon as a processor core and enough memory are free. <see cref="Read"/> waits for one of them.
/// </summary>
public sealed class BackgroundReader : IDisposable
{
    private sealed class Job
    {
        public string Path = "", Request = "", Answer = "";
        public long Needs;
        public bool Started, Done;
        public Process? Process;
        public Stopwatch Clock = new();
        public ReaderAnswer? Result;
        public string? Problem;
        public double Seconds;
    }

    private readonly object _lock = new();
    private readonly List<Job> _jobs;
    private readonly string _program, _folder;
    private readonly Action<string> _log;
    private readonly Func<long> _freeMemory;
    private readonly int _most;
    private readonly TimeSpan _limit;
    private readonly Stopwatch _all = Stopwatch.StartNew();
    private readonly Thread _thread;
    private volatile bool _ended;
    /// <summary>Why the program cannot be started on this computer at all, or null.</summary>
    private string? _blocked;
    private int _together;

    /// <summary>Left free for Civil 3D and Windows.</summary>
    private const long Spare = 1500L << 20;

    /// <param name="program">The background reader program.</param>
    /// <param name="paths">The DWGs and PDFs, in the order they are asked for.</param>
    /// <param name="profileJson">The project profile.</param>
    /// <param name="log">Called only from <see cref="Read"/> and <see cref="Dispose"/>, never from another thread.</param>
    /// <param name="most">Most programs at once; null = half of the processor cores, 1 to 6.</param>
    /// <param name="freeMemory">Free memory in bytes; null = ask Windows.</param>
    /// <param name="limit">A file that takes longer is given up; null = 10 minutes.</param>
    public BackgroundReader(string program, IEnumerable<string> paths, string profileJson, Action<string> log, int? most = null, Func<long>? freeMemory = null, TimeSpan? limit = null)
    {
        _program = program;
        _log = log;
        _most = most ?? Math.Max(1, Math.Min(6, Environment.ProcessorCount / 2));
        _freeMemory = freeMemory ?? FreeMemory.Bytes;
        _limit = limit ?? TimeSpan.FromMinutes(10);
        _folder = Path.Combine(Path.GetTempPath(), "BimChecker-reader", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        var profile = Path.Combine(_folder, "profile.json");
        File.WriteAllText(profile, profileJson);
        _jobs = paths.Distinct(StringComparer.OrdinalIgnoreCase).Select((p, i) =>
        {
            var j = new Job { Path = p, Request = Path.Combine(_folder, i + ".request.json"), Answer = Path.Combine(_folder, i + ".answer.json"), Needs = Needs(p) };
            File.WriteAllText(j.Request, new ReaderRequest { Path = p, Profile = profile, Answer = j.Answer }.ToJson());
            return j;
        }).ToList();
        if (!File.Exists(program)) _blocked = "the program is not installed: " + program;
        _log($"Background reader: {_jobs.Count} files, up to {_most} at once, {_freeMemory() >> 20} MB of memory free{(_blocked is null ? "" : ". NOT USED, " + _blocked)}");
        _thread = new Thread(Loop) { IsBackground = true, Name = "BIM checker background reader" };
        _thread.Start();
    }

    /// <summary>Memory a file needs while it is read. Measured: a DWG of 55 MB takes 1.6 GB.</summary>
    private static long Needs(string path)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch (Exception) { }
        return (200L << 20) + size * (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? 60 : 28);
    }

    /// <summary>
    /// Waits for a drawing. Null: the background reader could not read it (<paramref name="problem"/> says why), so it must
    /// be read another way.
    /// </summary>
    /// <param name="waiting">Called about four times a second while waiting, with a line for the progress window. May throw to stop.</param>
    public DrawingFile? Read(string path, Action<string>? waiting, out string? problem)
    {
        var job = _jobs.FirstOrDefault(j => string.Equals(j.Path, path, StringComparison.OrdinalIgnoreCase));
        if (job is null) { problem = "it was not in the list"; return null; }
        while (true)
        {
            string line;
            lock (_lock)
            {
                if (_blocked is not null && !job.Started) { problem = _blocked; return null; }
                if (job.Done) break;
                int running = _jobs.Count(j => j.Started && !j.Done), left = _jobs.Count(j => !j.Done);
                line = $"Reading in the background: {left} left, {running} at the same time...";
            }
            waiting?.Invoke(line);
            Thread.Sleep(250);
        }
        var name = Path.GetFileName(path);
        var a = job.Result;
        var steps = a is null || a.Steps.Count == 0 ? "" : " (" + string.Join(", ", a.Steps.Select(s => s.Name + " " + s.Seconds.ToString("0.0", CultureInfo.InvariantCulture))) + ")";
        _log($"Background reader | {name} | {job.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s{steps}"
            + (a is null ? "" : $" | {a.MemoryMb} MB" + (a.Objects > 0 ? $", {a.Objects} objects" : "")) + (job.Problem is null ? "" : " | NOT READ: " + job.Problem));
        foreach (var l in a?.Log ?? []) _log("  " + l);
        problem = job.Problem;
        if (problem is not null) return null;
        a!.File!.Path = path;
        return a.File;
    }

    private void Loop()
    {
        while (!_ended)
        {
            try { lock (_lock) Pump(); }
            catch (Exception ex) { lock (_lock) _blocked ??= ex.Message; }
            Thread.Sleep(100);
        }
    }

    private void Pump()
    {
        foreach (var j in _jobs.Where(j => j.Started && !j.Done))
        {
            if (j.Process!.HasExited) { Finish(j, null); continue; }
            if (j.Clock.Elapsed < _limit) continue;
            Kill(j);
            Finish(j, $"it took more than {_limit.TotalMinutes:0} minutes");
        }
        if (_ended || _blocked is not null) return;
        while (_jobs.FirstOrDefault(j => !j.Started) is { } next)
        {
            var running = _jobs.Where(j => j.Started && !j.Done).ToList();
            if (running.Count >= _most) return;
            // Those just started have not taken their memory yet: what they still need is already spent.
            if (running.Count > 0 && _freeMemory() - running.Sum(j => Math.Max(0, j.Needs - Uses(j))) - next.Needs < Spare) return;
            Start(next);
            if (_blocked is not null) return;
            _together = Math.Max(_together, running.Count + 1);
        }
    }

    private static long Uses(Job j)
    {
        try { j.Process!.Refresh(); return j.Process.WorkingSet64; } catch (Exception) { return 0; }
    }

    private void Start(Job j)
    {
        try
        {
            j.Process = Process.Start(new ProcessStartInfo(_program, "\"" + j.Request + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _folder })
                ?? throw new InvalidOperationException("Windows did not start it");
            j.Started = true;
            j.Clock.Start();
            // The person may go on working: Windows gives the other programs the first turn.
            try { j.Process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
        }
        catch (Exception ex) { _blocked = "it could not be started on this computer: " + ex.Message; }
    }

    private static void Finish(Job j, string? problem)
    {
        int code = 0;
        try { code = j.Process!.ExitCode; } catch (Exception) { }
        try
        {
            if (problem is null && File.Exists(j.Answer))
            {
                j.Result = ReaderAnswer.FromJson(File.ReadAllText(j.Answer));
                problem = j.Result.Version != ToolVersion.Number ? $"the installed background reader is version {j.Result.Version}, not {ToolVersion.Number}"
                    : j.Result.Error ?? (j.Result.File is null ? "it gave no answer" : null);
            }
            else problem ??= $"it ended without an answer (code {code})";
        }
        catch (Exception ex) { problem = "its answer could not be read: " + ex.Message; }
        j.Problem = problem;
        j.Seconds = j.Clock.Elapsed.TotalSeconds;
        try { j.Process!.Dispose(); } catch (Exception) { }
        j.Done = true;
    }

    private static void Kill(Job j)
    {
        try { j.Process!.Kill(); j.Process.WaitForExit(3000); } catch (Exception) { }
    }

    /// <summary>Stops what is still running and removes the working files.</summary>
    public void Dispose()
    {
        if (_ended) return;
        _ended = true;
        _thread.Join(5000);
        lock (_lock)
        {
            int read = _jobs.Count(j => j.Done && j.Problem is null), failed = _jobs.Count(j => j.Done && j.Problem is not null);
            foreach (var j in _jobs.Where(j => j.Started && !j.Done)) Kill(j);
            _log($"Background reader: {read} files read in {_all.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s, up to {_together} at the same time"
                + (failed > 0 ? $"; {failed} could not be read this way" : "") + (_blocked is null ? "" : "; " + _blocked));
        }
        try { Directory.Delete(_folder, true); } catch (Exception) { }
    }
}

/// <summary>Free memory of the computer.</summary>
internal static class FreeMemory
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref Status status);

    public static long Bytes()
    {
        try
        {
            if (Path.DirectorySeparatorChar == '/')
            {
                var line = File.ReadLines("/proc/meminfo").First(l => l.StartsWith("MemAvailable", StringComparison.Ordinal));
                return long.Parse(new string(line.Where(char.IsDigit).ToArray()), CultureInfo.InvariantCulture) << 10;
            }
            var s = new Status { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Status)) };
            return GlobalMemoryStatusEx(ref s) ? (long)s.AvailablePhysical : 4L << 30;
        }
        catch (Exception) { return 4L << 30; }
    }
}
