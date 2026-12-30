using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Exports;
using BimChecker.Core.Profiles;
using BimChecker.Core.Reference;
using BimChecker.Core.Registers;

namespace BimChecker.Core.Review;

/// <summary>One finding of one file that can go into its ACC comment. Nothing is ticked until the person ticks it.</summary>
public sealed class ReviewLine
{
    /// <summary>"Splash screen", "Model", "Graphical", "Non-graphical", or "Drawing".</summary>
    public string Part { get; set; } = "";
    /// <summary>The checker's wording.</summary>
    public string Text { get; set; } = "";
    /// <summary>The person's wording, when it was changed.</summary>
    public string? Edited { get; set; }
    public bool Ticked { get; set; }
    /// <summary>False for "no issues found." and "not checked.": it can go into the comment too, but it is not a finding.</summary>
    public bool Finding { get; set; } = true;
    /// <summary>What the line is about (see <see cref="LineKeys"/>): the same finding keeps its key when its counts or values change.</summary>
    public string? Key { get; set; }
    /// <summary>The rule behind the line, when it is one rule.</summary>
    public string? Rule { get; set; }
    /// <summary>The line was in a comment that was copied: it was sent to the team, so it is followed in the next review.</summary>
    public bool Sent { get; set; }
    /// <summary>Against the last review of the same document: "Still open", "Changed, still wrong", "New" or "Seen before, not sent"; null without an earlier review.</summary>
    public string? Since { get; set; }
    /// <summary>The words of the earlier comment, when the finding changed.</summary>
    public string? Before { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public string Shown => string.IsNullOrWhiteSpace(Edited) ? Text : Edited!;
}

/// <summary>One row of the tick list: a model, or a drawing with its DWG and PDF. It gets one comment.</summary>
public sealed class ReviewEntry
{
    public string Name { get; set; } = "";
    public bool Drawing { get; set; }
    public List<string> Paths { get; set; } = [];
    public List<ReviewLine> Lines { get; set; } = [];
    /// <summary>What could not be checked, and why. For the person only, never in the comment.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>The Excel with every finding, in the run's folder.</summary>
    public string? Excel { get; set; }
    /// <summary>The page with the plan of the export findings, in the run's folder; null when no export was compared.</summary>
    public string? Picture { get; set; }
    /// <summary>Drawings: the result of the drawing against model check, with the page and point of each difference on the sheet.</summary>
    public List<DrawingMatch.DrawingMatchReport>? Matches { get; set; }
    /// <summary>The comment as it was last copied, to show which files are done (and when it changed since).</summary>
    public string? Copied { get; set; }
    public DateTime? CopiedAt { get; set; }
    /// <summary>The comments copied in the last review of this document, each with what became of it; null when there was none.</summary>
    public EarlierReview? Earlier { get; set; }
    /// <summary>Kinds of comment line whose check could not run this time, with the reason ("*" and "Part: *" for all).</summary>
    public Dictionary<string, string> NotChecked { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Drawings: the result of the drawing against model check in a few words ("Same as the model", "3 differences", "Not compared"); null when the project has no such check.</summary>
    public string? Match { get; set; }
    /// <summary>Why the sheet was not compared, and what to do.</summary>
    public string? MatchWhy { get; set; }

    /// <summary>The comment was copied: its lines are the ones sent to the team.</summary>
    public void MarkCopied(string text)
    {
        Copied = text;
        CopiedAt = DateTime.Now;
        foreach (var l in Lines) l.Sent = l.Ticked;
    }

    [System.Text.Json.Serialization.JsonIgnore] public int Findings => Lines.Count(l => l.Finding);
    [System.Text.Json.Serialization.JsonIgnore] public int Ticked => Lines.Count(l => l.Ticked);

    [System.Text.Json.Serialization.JsonIgnore]
    public string FileKinds => string.Join(" + ", Paths.Select(p => Path.GetExtension(p).TrimStart('.').ToUpperInvariant()).Distinct());

    /// <summary>The comment for ACC, made from the ticked lines only; empty when nothing is ticked.</summary>
    public string Comment()
    {
        var on = Lines.Where(l => l.Ticked).ToList();
        if (on.Count == 0) return "";
        if (Drawing) return on.Count == 1 ? on[0].Shown.Trim() : string.Join("\r\n", on.Select(l => "- " + l.Shown.Trim()));
        // The same shape as the ACC summary: one line per part, with only what was ticked.
        var sb = new StringBuilder(Name).Append(", BIM review:");
        foreach (var part in on.GroupBy(l => l.Part)) sb.Append("\r\n").Append(part.Key).Append(": ").Append(string.Join(" ", part.Select(l => l.Shown.Trim())));
        return sb.ToString();
    }

    [System.Text.Json.Serialization.JsonIgnore] public bool IsCopied => Copied is { Length: > 0 } && Copied == Comment();
}

/// <summary>The result of a file as it was before the file was checked again in the same run: kept for its copied comment.</summary>
public sealed class PastEntry
{
    public ReviewEntry Entry { get; set; } = new();
    public DateTime At { get; set; }
    public string Version { get; set; } = "";
}

/// <summary>One file of the folder and how far it is.</summary>
public sealed class ReviewFile
{
    public const string Waiting = "waiting", Reading = "reading", Done = "done", Failed = "failed";
    public string Path { get; set; } = "";
    public bool Drawing { get; set; }
    public string State { get; set; } = Waiting;
    public DateTime? FileTime { get; set; }
    public string? Error { get; set; }
    /// <summary>The product closed while this file was open: it is not tried again on its own.</summary>
    public bool ClosedProduct { get; set; }
    public double Seconds { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// "Check a folder": checks every model and drawing of a review one after the other, then holds the tick list. Each file
/// is saved as soon as it is checked, so nothing is lost when it is stopped or the product closes. The folder with the
/// files is never written to, and nothing is sent anywhere.
/// </summary>
public sealed class FolderReview
{
    public const string StateFile = "review.json";

    public string SourceFolder { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public string CheckerVersion { get; set; } = ToolVersion.Number;
    /// <summary>The client whose rules were used ("hsr"); null in runs made before 10.10.</summary>
    public string? Client { get; set; }
    /// <summary>Results with a copied comment that were replaced when their file was checked again in this run.</summary>
    public List<PastEntry> Past { get; set; } = [];
    /// <summary>The MIDP and rules used: a run is only continued with the same ones.</summary>
    public string? RegisterPath { get; set; }
    public DateTime? RegisterTime { get; set; }
    public List<ReviewFile> Files { get; set; } = [];
    public List<ReviewEntry> Entries { get; set; } = [];
    /// <summary>DWGs without a title block, normally xrefs: left out.</summary>
    public List<string> Skipped { get; set; } = [];
    /// <summary>The drawings that were read are also checked. False when the run ended in between.</summary>
    public bool DrawingsChecked { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public string Folder { get; private set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public bool Stopped { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore] public int Left => Files.Count(f => f.State == ReviewFile.Waiting);

    /// <summary>The files with these extensions (".dwg"), sorted. A subfolder that cannot be opened is left out and reported.</summary>
    public static List<string> Find(string folder, bool subfolders, IReadOnlyCollection<string> extensions, Action<string>? problem = null)
    {
        var list = new List<string>();
        var todo = new Stack<string>();
        todo.Push(folder);
        while (todo.Count > 0)
        {
            var at = todo.Pop();
            try
            {
                list.AddRange(Directory.GetFiles(at).Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)));
                if (subfolders) foreach (var d in Directory.GetDirectories(at)) todo.Push(d);
            }
            catch (Exception ex) { problem?.Invoke(at + ": " + ex.Message); }
        }
        return list.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Whether a file is a drawing: PDFs always; a DWG when its name is a drawing number (type code DG, as in
    /// P2426-1A2-ECB-DG-89605-2) by the profile's drawings.fileName pattern. A guess the person can change.
    /// </summary>
    public static bool LooksLikeDrawing(string path, ProjectProfile? profile)
    {
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
        const string key = "$profile.drawings.fileName";
        if (!path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || profile?.HasValue(key) != true) return false;
        return Regex.IsMatch(Path.GetFileNameWithoutExtension(path), profile.ResolveString(key)!, RegexOptions.IgnoreCase);
    }

    // ---------------- start and go on ----------------

    public static FolderReview Start(string runsFolder, string sourceFolder, IEnumerable<(string Path, bool Drawing)> files, string? registerPath, string? client = null)
    {
        var name = ReferencePackage.SafeFileName(new DirectoryInfo(sourceFolder).Name) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss");
        var folder = Path.Combine(runsFolder, name);
        for (int i = 2; Directory.Exists(folder); i++) folder = Path.Combine(runsFolder, name + " (" + i + ")");
        var run = new FolderReview { SourceFolder = sourceFolder, Folder = folder, RegisterPath = registerPath, RegisterTime = TimeOf(registerPath), Client = client };
        run.Files.AddRange(files.Select(f => new ReviewFile { Path = f.Path, Drawing = f.Drawing }));
        // Nothing can be written there at all: said now, not after an hour of checking.
        if (run.Keep() is { } problem) throw new IOException(problem.Message, problem);
        return run;
    }

    public static FolderReview? Open(string runFolder)
    {
        var path = Path.Combine(runFolder, StateFile);
        var run = SafeFile.Read(path, text => JsonSerializer.Deserialize<FolderReview>(text, ModelSnapshot.JsonOptions));
        if (run is not null) run.Folder = runFolder;
        return run;
    }

    /// <summary>The latest run on this folder with this version of the checker and this MIDP, or null.</summary>
    public static FolderReview? FindLast(string runsFolder, string sourceFolder, string? registerPath, string? client = null)
    {
        if (!Directory.Exists(runsFolder)) return null;
        FolderReview? best = null;
        foreach (var d in Directory.GetDirectories(runsFolder))
        {
            FolderReview? run;
            try { run = Open(d); } catch (Exception) { continue; }
            if (run is null || run.CheckerVersion != ToolVersion.Number || !Same(run.SourceFolder, sourceFolder)) continue;
            if (!Same(run.RegisterPath ?? "", registerPath ?? "") || run.RegisterTime != TimeOf(registerPath)) continue;
            if (client is { Length: > 0 } && !string.Equals(run.Client ?? "", client, StringComparison.OrdinalIgnoreCase)) continue; // never go on with another client's rules
            if (best is null || run.StartedAt > best.StartedAt) best = run;
        }
        return best;
    }

    /// <summary>
    /// Goes on with an earlier run: what was checked, ticked and reworded is kept unless the file changed since. The file
    /// that was open when the product closed is not tried again. Drawings are checked together, so when one drawing is new
    /// or changed all of them are checked again.
    /// </summary>
    /// <param name="canRetry">For a file that was open when the program closed: true when the step that closed it is known
    /// and will be left out (see <see cref="StepMemory"/>), so the file can be tried again.</param>
    public void Continue(IEnumerable<(string Path, bool Drawing)> files, Func<string, bool>? canRetry = null)
    {
        var before = Files;
        var entries = Entries;
        Files = [];
        foreach (var (path, drawing) in files)
        {
            var old = before.FirstOrDefault(f => Same(f.Path, path) && f.Drawing == drawing);
            if (old is null || old.FileTime != TimeOf(path)) { Files.Add(new ReviewFile { Path = path, Drawing = drawing }); continue; }
            if ((old.State == ReviewFile.Reading || old.ClosedProduct) && canRetry?.Invoke(path) == true) { Files.Add(new ReviewFile { Path = path, Drawing = drawing }); continue; }
            if (old.State == ReviewFile.Reading)
            {
                old.State = ReviewFile.Failed;
                old.ClosedProduct = true;
                old.Error = "The program closed by itself while this file was being read, and the step that closed it cannot be left out, so the file was not tried again. Open it on its own to see what is wrong.";
            }
            else if (old.State == ReviewFile.Failed && !old.ClosedProduct) old = new ReviewFile { Path = path, Drawing = drawing };
            Files.Add(old);
        }
        var wasDrawings = before.Where(f => f.Drawing).Select(f => f.Path).ToList();
        var drawings = Files.Where(f => f.Drawing).ToList();
        bool again = drawings.Any(f => f.State == ReviewFile.Waiting) || drawings.Count != wasDrawings.Count || (drawings.Count > 0 && !DrawingsChecked);
        if (again) foreach (var f in drawings.Where(f => !f.ClosedProduct)) { f.State = ReviewFile.Waiting; f.Error = null; }
        Entries = entries.Where(e => e.Drawing ? !again : Files.Any(f => !f.Drawing && f.State == ReviewFile.Done && Same(f.Path, e.Paths[0]))).ToList();
        // A result that is checked again keeps its copied comment: it is what the returned file is compared with.
        foreach (var e in entries.Except(Entries)) Keep(e);
        if (again) { Skipped = []; DrawingsChecked = false; }
        Write();
    }

    // ---------------- checking ----------------

    /// <summary>
    /// Checks every waiting file: the models first, one by one, then the drawings together. A file that fails is noted and
    /// the next one is checked. The callbacks get a progress callback that throws <see cref="OperationCanceledException"/>
    /// when the person presses Stop; the file being read then goes back to waiting.
    /// </summary>
    public void CheckAll(ModelCheckSet checks, Func<string, Action<string>, ModelSnapshot> readModel, Func<string, DrawingFile> readDrawing,
        Func<bool> stop, Action<int, int, string, string> progress, string? justificationsFolder = null, IEnumerable<string>? drawingChecksOff = null, Action<string>? log = null) =>
        CheckAll(checks, readModel, (path, _) => readDrawing(path), stop, progress, justificationsFolder, drawingChecksOff, log);

    /// <summary>The same, with the progress callback also for the drawings.</summary>
    public void CheckAll(ModelCheckSet checks, Func<string, Action<string>, ModelSnapshot> readModel, Func<string, Action<string>, DrawingFile> readDrawing,
        Func<bool> stop, Action<int, int, string, string> progress, string? justificationsFolder = null, IEnumerable<string>? drawingChecksOff = null, Action<string>? log = null)
    {
        try { CheckEach(checks, readModel, readDrawing, stop, progress, justificationsFolder, drawingChecksOff, log); }
        catch (Exception)
        {
            // An error of our own, the program is still running: the file is waiting again, not "closed the program".
            foreach (var f in Files.Where(f => f.State == ReviewFile.Reading)) f.State = ReviewFile.Waiting;
            Write(log);
            throw;
        }
    }

    private void CheckEach(ModelCheckSet checks, Func<string, Action<string>, ModelSnapshot> readModel, Func<string, Action<string>, DrawingFile> readDrawing,
        Func<bool> stop, Action<int, int, string, string> progress, string? justificationsFolder, IEnumerable<string>? drawingChecksOff, Action<string>? log)
    {
        Stopped = false;
        int number = 0;
        var order = Files.OrderBy(f => f.Drawing).ToList();

        // One file: false when the person pressed Stop.
        bool One(ReviewFile file, Action<Action<string>> work)
        {
            if (stop()) { Stopped = true; return false; }
            var started = DateTime.Now;
            void Tell(string text)
            {
                if (stop()) throw new OperationCanceledException();
                progress(number, order.Count, file.Name, text);
            }
            file.State = ReviewFile.Reading;
            file.FileTime = TimeOf(file.Path);
            file.Error = null;
            Write(log);
            try
            {
                Tell("Opening...");
                work(Tell);
                file.State = ReviewFile.Done;
            }
            catch (OperationCanceledException)
            {
                file.State = ReviewFile.Waiting;
                Stopped = true;
                Write(log);
                return false;
            }
            catch (Exception ex)
            {
                file.State = ReviewFile.Failed;
                file.Error = ex.Message;
                log?.Invoke($"Folder check, {file.Name}: {ex}");
            }
            file.Seconds = Math.Round((DateTime.Now - started).TotalSeconds, 1);
            Write(log);
            return true;
        }

        var read = new List<DrawingFile>();
        var unopened = new Dictionary<ReviewFile, string>();
        foreach (var file in order)
        {
            number++;
            if (file.State != ReviewFile.Waiting) continue;
            bool go = One(file, tell =>
            {
                if (file.Drawing)
                {
                    var d = readDrawing(file.Path, tell);
                    read.Add(d);
                    // A file that could not be read is still listed by the drawing check, with a line to check it.
                    if (d.Error is not null) { unopened[file] = d.Error; log?.Invoke($"Folder check, {file.Name}: {d.Error}"); }
                    return;
                }
                var name = Path.GetFileNameWithoutExtension(file.Path);
                var model = readModel(file.Path, tell);
                var summary = checks.Run(model, name, justificationsFolder, log, tell);
                foreach (var e in Entries.Where(e => !e.Drawing && Same(e.Paths[0], file.Path)).ToList()) { Keep(e); Entries.Remove(e); }
                var exports = CompareExports ? Exports(model, file.Path, checks.Profile, tell, log) : null;
                if (exports is { } ex) ExportSummary(summary, ex.Report);
                var entry = Of(summary, file.Path, exports is null ? null : ExportSheet(summary.Model, exports.Value.Report));
                entry.Notes.AddRange(model.ReadNotes);
                KeepModelData(name, model, checks.Profile, log);
                if (exports is { } x) AddExports(entry, model, x.Report, x.Ifc);
                else entry.NotChecked[ExportsPart + ": *"] = "the NWC and IFC exports were not compared in this run";
                Entries.Add(entry);
            });
            if (!go) break;
        }
        // Drawings are compared with each other (DWG with PDF): half of them would give false findings.
        if (Stopped) foreach (var f in order.Where(f => f.Drawing && f.State == ReviewFile.Done)) f.State = ReviewFile.Waiting;
        else if (read.Count > 0)
        {
            CheckDrawings(checks, read, drawingChecksOff, log);
            MatchDrawings(checks, read, text => progress(order.Count, order.Count, "Drawings", text), log);
        }
        // A drawing that could not be opened shows in red with the reason and what to do, and counts as not checked.
        if (!Stopped)
            foreach (var kv in unopened.Where(kv => kv.Key.State == ReviewFile.Done)) { kv.Key.State = ReviewFile.Failed; kv.Key.Error = kv.Value; }
        Finish(checks, log);
        Write(log);
    }

    /// <summary>
    /// After the files are checked: the comments of the earlier reviews of the same documents are looked up, and the one
    /// Excel for all files is written. Also called by the window when it opens a run again.
    /// </summary>
    public void Finish(ModelCheckSet checks, Action<string>? log = null)
    {
        Client ??= checks.Client;
        try
        {
            int with = CommentHistory.Apply(this, Path.GetDirectoryName(Folder.TrimEnd('\\', '/')) ?? "", checks.Profile, checks.Corrections, log);
            log?.Invoke($"Comment history: {with} of {Entries.Count} documents have copied comments from an earlier review.");
        }
        catch (Exception ex) { log?.Invoke("Comment history: " + ex); }
        WriteAllFiles(log);
    }

    // ---------------- one Excel for all files ----------------

    public const string AllFilesExcel = "All files - findings.xlsx";
    /// <summary>The one Excel with every file of the run, in the run's folder; null before the first check ends.</summary>
    public string? AllExcel { get; set; }

    /// <summary>
    /// Writes the one Excel for all files: the list of files with their status, every comment line, the comments of the
    /// earlier reviews with what became of them, what could not be checked, and the detail sheets of every file put
    /// together. The Excel of each file stays as it is (BIM Fix reads that one).
    /// </summary>
    public string? WriteAllFiles(Action<string>? log = null)
    {
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string Kind(ReviewEntry e) => e.Drawing ? "Drawing" : "Model";
            var files = new XlsxSheet
            {
                Name = "Files", Title = "All files of this review",
                Columns = [("File", 34), ("Kind", 9), ("Files", 12), ("Checked", 16), ("Findings", 9), ("Ticked", 8), ("Comment copied", 16), ("Drawing against model", 22), ("Why, and what to do", 60), ("Earlier review", 22), ("Earlier comments now", 44), ("New findings since", 10), ("Not checked (notes)", 10), ("Excel of this file", 40)],
            };
            files.Notes.Add($"Folder: {SourceFolder}. Checked {StartedAt:yyyy-MM-dd HH:mm} with {ToolVersion.Name}{(Client is { Length: > 0 } ? ", rules of " + Client.ToUpperInvariant() : "")}. Written {DateTime.Now:yyyy-MM-dd HH:mm}.");
            files.Notes.Add("One row for every file. \"Earlier comments now\" follows only the comments that were copied in the last review of the same document. Yellow: needs a look. To apply fixes with BIM Fix, use the Excel of the file itself.");
            foreach (var e in Entries.OrderBy(e => e.Drawing).ThenBy(e => e.Name))
            {
                files.Add(e.Name, Kind(e), e.FileKinds, "Checked", e.Findings, e.Ticked, e.Copied is { Length: > 0 } ? (e.CopiedAt?.ToString("yyyy-MM-dd HH:mm", inv) ?? "Yes") : "", e.Drawing ? e.Match ?? "" : "", e.Drawing ? e.MatchWhy ?? "" : "",
                    e.Earlier is null ? "" : $"{e.Earlier.At.ToString("yyyy-MM-dd", inv)}, version {e.Earlier.Version}", e.Earlier?.InShort() ?? "", e.Earlier is null ? "" : e.Lines.Count(l => l.Since == CommentHistory.New), e.Notes.Count, e.Excel ?? "");
                if (e.Match == DrawingMatch.DrawingMatchOutput.NotComparedWord) files.Mark(7);
                if (e.Earlier is { } h && h.Lines.Any(l => l.Status != CommentHistory.Fixed && l.Status != CommentHistory.Withdrawn)) files.Mark(10);
            }
            foreach (var f in Files.Where(f => f.State != ReviewFile.Done).OrderBy(f => f.Name))
            {
                files.Add(f.Name, f.Drawing ? "Drawing" : "Model", Path.GetExtension(f.Path).TrimStart('.').ToUpperInvariant(), f.State == ReviewFile.Failed ? "Could not be checked" : "Not checked yet", "", "", "", "", f.Error ?? "", "", "", "", "", "");
                files.Mark(3);
            }

            var lines = new XlsxSheet
            {
                Name = "Findings", Title = "Every comment line of every file",
                Columns = [("File", 34), ("Kind", 9), ("Part", 22), ("What was found", 110), ("Result", 12), ("Since the last review", 22), ("Words of the earlier comment", 70), ("Ticked", 8), ("Copied (sent)", 10)],
            };
            lines.Notes.Add("The same lines as in the tick list of the window. \"Since the last review\" is filled when the document was reviewed before and a comment was copied then.");
            foreach (var e in Entries.OrderBy(e => e.Drawing).ThenBy(e => e.Name))
                foreach (var l in e.Lines)
                {
                    lines.Add(e.Name, Kind(e), l.Part, l.Shown, l.Finding ? "Finding" : "No finding", l.Since ?? "", l.Before ?? "", l.Ticked ? "Yes" : "", l.Sent ? "Yes" : "");
                    if (l.Since is CommentHistory.Open or CommentHistory.Changed) lines.Mark(5);
                }

            var earlier = new XlsxSheet
            {
                Name = "Earlier comments", Title = "The comments copied in the last review of each document, and what became of them",
                Columns = [("File", 34), ("Kind", 9), ("Earlier review", 16), ("Version then", 10), ("Part", 22), ("Comment as it was copied", 90), ("Now", 26), ("Why", 70), ("The finding as it reads now", 90)],
            };
            earlier.Notes.Add("Fixed: the check ran again and no longer finds it. Still open: found again with the same words. Changed, still wrong: found again with other values. Could not check: the check behind it did not run this time, so it is NOT counted as fixed. Withdrawn, our rule changed: the checker was wrong then, the comment should be taken back. Not found again, check by eye: a comment of an older version that cannot be followed.");
            earlier.Notes.Add("A document is found again by its document number, whatever its revision or stage ending. Only copied comments are followed. Yellow: not fixed.");
            foreach (var e in Entries.Where(e => e.Earlier is not null).OrderBy(e => e.Drawing).ThenBy(e => e.Name))
                foreach (var l in e.Earlier!.Lines)
                {
                    earlier.Add(e.Name, Kind(e), e.Earlier.At.ToString("yyyy-MM-dd HH:mm", inv), e.Earlier.Version, l.Part, l.Text, l.Status, l.Note ?? "", l.Now ?? "");
                    if (l.Status != CommentHistory.Fixed) earlier.Mark(6);
                }

            var notes = new XlsxSheet { Name = "Not checked", Title = "What could not be checked, and why", Columns = [("File", 34), ("Kind", 9), ("What could not be checked, and why", 150)] };
            notes.Notes.Add("These notes are for you only, they never go into a comment.");
            foreach (var e in Entries.OrderBy(e => e.Drawing).ThenBy(e => e.Name))
                foreach (var n in e.Notes) notes.Add(e.Name, Kind(e), n);
            foreach (var f in Files.Where(f => f.State == ReviewFile.Failed)) notes.Add(f.Name, f.Drawing ? "Drawing" : "Model", "The file could not be checked: " + f.Error);

            var sheets = new List<XlsxSheet> { files, lines, earlier, notes };
            sheets.AddRange(Details(log));
            AllExcel = WriteExcel(AllFilesExcel, sheets);
            return AllExcel;
        }
        catch (Exception ex)
        {
            log?.Invoke("Folder check, the Excel for all files: " + ex.Message);
            return AllExcel;
        }
    }

    /// <summary>The detail sheets of the Excel of every file, read back and put together: one sheet per kind, with the file in the first column.</summary>
    private List<XlsxSheet> Details(Action<string>? log)
    {
        var merged = new List<(string Name, List<string> Head, XlsxSheet Sheet)>();
        foreach (var group in Entries.Where(e => e.Excel is { Length: > 0 }).GroupBy(e => e.Excel!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.First().Drawing).ThenBy(g => g.First().Name))
        {
            var path = Path.Combine(Folder, group.Key);
            if (!File.Exists(path)) continue;
            // The Excel of the drawings already holds all drawings: its rows name their drawing themselves.
            string? file = group.Count() == 1 && !group.First().Drawing ? group.First().Name : null;
            try
            {
                foreach (var name in XlsxTable.SheetNames(path))
                {
                    var rows = XlsxTable.Read(path, name);
                    // Title, notes, an empty row, then the heading: the first row with more than one cell filled.
                    int head = rows.FindIndex(1, r => r.Count(c => c.Trim().Length > 0) > 1);
                    if (rows.Count < 2 || head < 0) continue;
                    var heading = rows[head];
                    var own = merged.FirstOrDefault(m => m.Name == name && m.Head.SequenceEqual(heading)).Sheet;
                    if (own is null)
                    {
                        var widths = heading.Select((h, i) => (double)Math.Min(70, Math.Max(10, Math.Max(h.Length + 2, rows.Skip(head + 1).Take(40).Select(r => i < r.Count ? r[i].Length : 0).DefaultIfEmpty(0).Max() * 0.9)))).ToList();
                        var columns = heading.Select((h, i) => (h, widths[i])).ToList();
                        if (file is not null) columns.Insert(0, ("File", 34));
                        own = new XlsxSheet { Name = name, Title = "All files: " + char.ToLowerInvariant(name[0]) + name.Substring(1), Columns = columns };
                        own.Notes.Add("The rows of this sheet from the Excel of every file, put together.");
                        merged.Add((name, heading, own));
                    }
                    foreach (var r in rows.Skip(head + 1))
                    {
                        if (r.All(c => c.Trim().Length == 0)) continue;
                        var cells = new List<object?>();
                        if (file is not null) cells.Add(file);
                        for (int i = 0; i < heading.Count; i++) cells.Add(i < r.Count ? r[i] : "");
                        own.Add(cells.ToArray());
                    }
                }
            }
            catch (Exception ex) { log?.Invoke($"Folder check, the Excel for all files: {group.Key} could not be read back ({ex.Message}). Its rows are left out."); }
        }
        return merged.Select(m => m.Sheet).ToList();
    }

    // ---------------- exports ----------------

    public const string ExportsPart = "Exports";
    public const string StagePart = "Design stage";

    /// <summary>Each model is also compared with the NWC and IFC of the same file name found under the folder.</summary>
    public bool CompareExports { get; set; } = true;

    /// <summary>
    /// For the window, before a run: what the export check will find for a model. "NWC and IFC", "IFC only", "NWC only",
    /// or "" when no export of that file name is under the folder.
    /// </summary>
    public static string ExportsFound(string modelPath, ISet<string> exportNames)
    {
        var stem = Path.GetFileNameWithoutExtension(modelPath);
        bool nwc = exportNames.Contains(stem + ".nwc"), ifc = exportNames.Contains(stem + ".ifc");
        return nwc && ifc ? "NWC and IFC" : ifc ? "IFC only" : nwc ? "NWC only" : "";
    }

    /// <summary>The file names of every NWC and IFC under the folder (subfolders included, as the check itself looks).</summary>
    public static HashSet<string> ExportNames(string folder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var f in Find(folder, true, [".nwc", ".ifc"])) names.Add(Path.GetFileName(f)); }
        catch (Exception) { }
        return names;
    }

    private Dictionary<string, List<string>>? _exportFiles;

    /// <summary>The NWC or IFC of a model: same file name, in the model's own folder first, else anywhere under the checked folder.</summary>
    private string? ExportOf(string modelPath, string extension, List<string> notes)
    {
        if (_exportFiles is null)
        {
            _exportFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var all = Find(SourceFolder, true, [".nwc", ".ifc"]);
            var beside = Path.GetDirectoryName(modelPath);
            if (beside is not null && Directory.Exists(beside)) all.AddRange(Find(beside, false, [".nwc", ".ifc"]).Where(f => !all.Contains(f, StringComparer.OrdinalIgnoreCase)));
            foreach (var f in all)
            {
                if (!_exportFiles.TryGetValue(Path.GetFileName(f), out var list)) _exportFiles[Path.GetFileName(f)] = list = [];
                list.Add(f);
            }
        }
        if (!_exportFiles.TryGetValue(Path.GetFileNameWithoutExtension(modelPath) + extension, out var found)) return null;
        var own = found.FirstOrDefault(f => Same(Path.GetDirectoryName(f) ?? "", Path.GetDirectoryName(modelPath) ?? ""));
        if (own is null && found.Count > 1) notes.Add($"{found.Count} files named {Path.GetFileName(found[0])} are under the folder; the first one was used: {found[0]}");
        return own ?? found[0];
    }

    private (ExportReport Report, ExportFile? Ifc)? Exports(ModelSnapshot model, string path, ProjectProfile profile, Action<string> tell, Action<string>? log)
    {
        try
        {
            var notes = new List<string>();
            var ifcPath = ExportOf(path, ".ifc", notes);
            var nwcPath = ExportOf(path, ".nwc", notes);
            if (ifcPath is null && nwcPath is null) return (ExportMatch.Compare([], null, null, null), null);
            if (model.Objects is null)
            {
                var none = new ExportReport();
                none.Notes.Add("The exports were not compared: the objects of this model could not be listed" + (model.Platform == "revit" ? " (Revit models are not compared yet)." : "."));
                return (none, null);
            }
            // A road model is not compared yet: its exports, often the largest files, are not even opened.
            if (ExportMatch.IsRoadModel(model.Objects)) return (ExportMatch.Compare(model.Objects, null, new ExportFile { Kind = ExportFile.Ifc }, null), null);
            tell("Comparing the NWC and IFC with the model...");
            log?.Invoke($"Folder check, exports of {Path.GetFileName(path)}: reading the NWC");
            var nwc = nwcPath is null ? null : NwcExportReader.Read(nwcPath);
            log?.Invoke($"Folder check, exports of {Path.GetFileName(path)}: reading the IFC");
            var ifc = ifcPath is null ? null : IfcExportReader.Read(ifcPath);
            log?.Invoke($"Folder check, exports of {Path.GetFileName(path)}: comparing");
            var options = new ExportOptions();
            if (profile.HasValue("$profile.exports.ifcVersion")) options.IfcSchema = profile.ResolveString("$profile.exports.ifcVersion");
            if (profile.Get("$profile.exports.toleranceM") is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<double>(out var tol) && tol > 0) options.ToleranceM = tol;
            if (profile.Sources["exports.ifcVersion"] is System.Text.Json.Nodes.JsonObject src && src["document"]?.ToString() is { Length: > 0 } doc)
                options.IfcSchemaSource = doc + (src["revision"]?.ToString() is { Length: > 0 } rev ? ", revision " + rev : "") + (src["location"]?.ToString() is { Length: > 0 } at ? ", " + at : "");
            ExportData.Fill(model);
            var report = ExportMatch.Compare(model.Objects, model.SavedAt, ifc, nwc, options);
            report.Notes.InsertRange(0, notes);
            return (report, ifc);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"Folder check, exports of {Path.GetFileName(path)}: {ex}");
            var failed = new ExportReport();
            failed.Notes.Add("The exports were not compared: " + ex.Message);
            return (failed, null);
        }
    }

    private void AddExports(ReviewEntry entry, ModelSnapshot model, ExportReport report, ExportFile? ifc)
    {
        foreach (var line in report.Lines()) entry.Lines.Add(new ReviewLine { Part = ExportsPart, Text = line });
        foreach (var n in report.Coverage()) entry.Notes.Add($"{ExportsPart}: {n}");
        foreach (var n in report.Notes) entry.Notes.Add($"{ExportsPart}: {n}");
        // Without an export to compare there is no line: a review folder often holds the models alone. The note says so.
        if (report.Compared.Count == 0) { entry.NotChecked[ExportsPart + ": *"] = report.Notes.Count > 0 ? report.Notes[0].TrimEnd('.') : "no NWC or IFC of this model was compared this time"; return; }
        if (report.Findings.Count == 0)
        {
            int count = report.ModelObjects;
            bool values = report.Compared.Any(k => report.Placed.TryGetValue(k, out int c) && c > 0);
            string text = $"The {string.Join(" and the ", report.Compared)} {(report.Compared.Count == 1 ? "holds" : "hold")} the same {count} {(count == 1 ? "object" : "objects")} as the model, nothing extra and nothing missing"
                + (values ? ", and every value that was checked is the same. " + string.Join(" ", report.Coverage()) : ". Their position and size could not be checked: " + (report.Compared.Count == 1 ? "this export carries" : "these exports carry") + " no values to compare for these objects.");
            entry.Lines.Add(new ReviewLine { Part = ExportsPart, Finding = false, Text = text.TrimEnd() });
        }
        try
        {
            entry.Picture = Path.GetFileNameWithoutExtension(entry.Excel) is { Length: > 0 } stem ? stem.Replace(" - findings", "") + " - exports.html" : null;
            if (entry.Picture is not null) File.WriteAllText(Path.Combine(Folder, entry.Picture), ExportPicture.Html(entry.Name, model.Objects ?? [], report, ifc), new UTF8Encoding(false));
        }
        catch (Exception) { entry.Picture = null; }
    }

    /// <summary>The line of the exports check on the Summary sheet: how many objects, how many rows of findings, the first one.</summary>
    private static void ExportSummary(AccSummary summary, ExportReport report)
    {
        const string check = "Exports: NWC and IFC against the model";
        if (report.Compared.Count == 0)
        {
            // No export in the folder at all: nothing to say on the summary either.
            if (report.Notes.Count > 0) summary.MoreSummary.Add((check, "", "Not checked", report.Notes[0], ""));
            return;
        }
        var rows = report.Rows().Where(r => r.Kind != ExportFinding.Older).ToList();
        string files = "the " + string.Join(" and the ", report.Compared);
        summary.MoreSummary.Add((check, report.ModelObjects.ToString(System.Globalization.CultureInfo.InvariantCulture), rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            rows.Count == 0 ? $"{char.ToUpperInvariant(files[0]) + files.Substring(1)} {(report.Compared.Count == 1 ? "holds" : "hold")} the same objects as the model, nothing extra and nothing missing." : rows[0].Text, "Exports"));
    }

    private static XlsxSheet ExportSheet(string model, ExportReport report)
    {
        var x = new XlsxSheet { Name = "Exports", Title = model + ": NWC and IFC against the model", Columns = [("No", 6), ("Seen in", 13), ("Result", 24), ("What was found, why, and what to do", 100), ("Object id (handle)", 18), ("Layer", 22), ("In the model", 60), ("In the export", 60), ("Team reply", 24)] };
        x.Notes.Add(ExportPicture.Summary(report));
        foreach (var n in report.Coverage()) x.Notes.Add(n);
        foreach (var n in report.Notes) x.Notes.Add(n);
        foreach (var r in report.Rows())
            x.Add(x.Rows.Count + 1, r.SeenIn, r.Result, r.Text, string.Join(", ", r.Handles), r.Layer, r.InModel, r.InExport, "");
        return x;
    }

    private ReviewEntry Of(AccSummary s, string path, XlsxSheet? more = null)
    {
        var e = new ReviewEntry { Name = s.Model, Paths = [path] };
        // First of all: the splash screen and the MIDP do not give the same design stage.
        if (s.StageWarning is not null) e.Lines.Add(new ReviewLine { Part = StagePart, Text = s.StageWarning });
        if (s.StageNote is not null) e.Notes.Add(s.StageNote);
        foreach (var p in s.Parts)
        {
            foreach (var l in p.Lines) e.Lines.Add(new ReviewLine { Part = p.Name, Text = Capital(l.Text), Rule = l.Rule });
            if (p.Lines.Count == 0) e.Lines.Add(new ReviewLine { Part = p.Name, Text = Clean(p), Finding = false });
            foreach (var (check, why) in p.NotChecked) e.Notes.Add($"{p.Name}, {check}: not checked. {why}");
        }
        foreach (var kv in s.NotCheckedKeys) e.NotChecked[kv.Key] = kv.Value;
        if (s.Stage is null || s.Stage.StartsWith("not known", StringComparison.Ordinal)) e.NotChecked[StagePart + ": *"] = "the design stage of the model is not known this time";
        e.Excel = Unique(ReferencePackage.SafeFileName(s.Model) + " - findings.xlsx");
        e.Excel = WriteExcel(e.Excel, more is null || (more.Rows.Count == 0 && more.Notes.Count <= 1) ? s.Sheets() : [.. s.Sheets(), more]);
        return e;
    }

    /// <summary>"No issues found" goes into ACC as a statement, so it says when some of the checks behind it could not run.</summary>
    private static string Clean(AccSummary.Part p) =>
        p.NotChecked.Count > 0 && p.Otherwise == "no issues found."
            ? $"No issues found, but {p.NotChecked.Count} {(p.NotChecked.Count == 1 ? "check" : "checks")} could not run."
            : Capital(p.Otherwise);

    private void CheckDrawings(ModelCheckSet checks, List<DrawingFile> read, IEnumerable<string>? off, Action<string>? log)
    {
        // A review holds some of the drawings: the ones not in it are not missing.
        var skip = (off ?? []).Append("register").ToList();
        DrawingCheckReport report;
        try
        {
            if (checks.TitleBlocks is null) throw new InvalidDataException("There are no title block rules for this project.");
            report = new DrawingCheck(checks.TitleBlocks, checks.ModelRules, checks.Profile, checks.Register, skip).Run(read, SourceFolder);
        }
        catch (Exception ex)
        {
            log?.Invoke("Folder check, drawings: " + ex);
            foreach (var f in Files.Where(f => f.Drawing && f.State == ReviewFile.Done)) { f.State = ReviewFile.Failed; f.Error = "The drawing check stopped: " + ex.Message; }
            return;
        }
        var register = checks.Profile.HasValue("$profile.register.name") ? checks.Profile.ResolveString("$profile.register.name")! : "register";
        foreach (var e in Entries.Where(e => e.Drawing).ToList()) { Keep(e); Entries.Remove(e); }
        DrawingsChecked = true;
        Skipped = report.Skipped;
        _drawingSheet = report.Drawings.Count > 0 ? DrawingSheet(report) : null;
        var excel = DrawingsExcel;
        if (_drawingSheet is not null)
            try { excel = WriteExcel(DrawingsExcel, [_drawingSheet]); }
            catch (Exception ex) { log?.Invoke("Folder check, drawings, Excel: " + ex.Message); }
        foreach (var d in report.Drawings)
        {
            var e = new ReviewEntry { Name = d.Number, Drawing = true, Notes = [.. d.Notes], Excel = excel };
            if (d.DwgPath is not null) e.Paths.Add(d.DwgPath);
            if (d.PdfPath is not null && !e.Paths.Contains(d.PdfPath)) e.Paths.Add(d.PdfPath);
            foreach (var text in DrawingComment.Points(d, register)) e.Lines.Add(new ReviewLine { Part = "Drawing", Text = text });
            foreach (var kv in d.NotChecked) e.NotChecked["Drawing: " + kv.Key] = kv.Value;
            if (e.Lines.Count == 0) e.Lines.Add(new ReviewLine { Part = "Drawing", Finding = false, Text = d.Notes.Count > 0 ? "Not everything could be checked." : "Title block and layers checked, no comments." });
            Entries.Add(e);
        }
    }

    // ---------------- drawings against their models ----------------

    private const string DrawingsExcel = "Drawings - findings.xlsx", ModelDataEnd = " - model data.json";
    private XlsxSheet? _drawingSheet;

    /// <summary>Keeps the geometry of a checked model in the run folder, so its drawings can be compared with it (also in a later run).</summary>
    private void KeepModelData(string name, ModelSnapshot model, ProjectProfile profile, Action<string>? log)
    {
        try
        {
            if (model.Reference is not { } data || DrawingMatch.DrawingMatchSettings.From(profile) is null) return;
            data.FileName = name;
            data.SavedAt = model.SavedAt;
            File.WriteAllText(Path.Combine(Folder, ReferencePackage.SafeFileName(name) + ModelDataEnd), data.ToJson(), new UTF8Encoding(false));
        }
        catch (Exception ex) { log?.Invoke($"Folder check, model data of {name}: {ex.Message}"); }
    }

    /// <summary>
    /// Compares each drawing PDF with the 3D model it is drawn from (layout plans): a marked copy of the PDF, rows in
    /// the Excel and lines for ACC. A sheet is paired with a model by the attached file named in the PDF's layers.
    /// </summary>
    private void MatchDrawings(ModelCheckSet checks, List<DrawingFile> read, Action<string> tell, Action<string>? log)
    {
        var settings = DrawingMatch.DrawingMatchSettings.From(checks.Profile);
        if (settings is null || !settings.Usable)
        {
            log?.Invoke("Folder check, drawing against model: not set up in the project profile of this client, so no sheet was compared with a model.");
            return;
        }
        const string part = DrawingMatch.DrawingMatchOutput.Part;
        const string notCompared = DrawingMatch.DrawingMatchOutput.NotComparedWord;
        var models = Directory.GetFiles(Folder, "*" + ModelDataEnd).ToDictionary(f => Path.GetFileName(f).Substring(0, Path.GetFileName(f).Length - ModelDataEnd.Length), f => f, StringComparer.OrdinalIgnoreCase);
        var loaded = new Dictionary<string, ReferenceModel>(StringComparer.OrdinalIgnoreCase);
        var all = new List<DrawingMatch.DrawingMatchReport>();

        // Every sheet gets a status. "Not compared" always comes with the reason and what to do.
        void Not(ReviewEntry e, string why)
        {
            e.Match = notCompared; e.MatchWhy = why;
            e.NotChecked[part + ": *"] = why;
            e.Notes.Add($"{part}: not compared. {why}");
        }

        foreach (var entry in Entries.Where(e => e.Drawing))
        {
            var d = read.FirstOrDefault(f => f.IsPdf && entry.Paths.Any(p => Same(p, f.Path)));
            if (d is null)
            {
                Not(entry, entry.Paths.Any(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    ? "The PDF of this sheet was not read in this run. Check the drawing again."
                    : "There is no PDF of this sheet in the review, only the DWG. The comparison reads the PDF: add the PDF and check again.");
                continue;
            }
            if (d.Error is not null) { Not(entry, "The PDF could not be read: " + d.Error); continue; }
            if (d.ReadGeometry is null) { Not(entry, "The linework of the PDF could not be read by this version of the reader."); continue; }
            if (models.Count == 0) { Not(entry, "No 3D model was checked in this run. Tick the model together with its drawings and check again."); continue; }
            try
            {
                tell($"Comparing {d.Name} with its model...");
                var sheet = d.ReadGeometry();
                if (sheet.Error is not null) { Not(entry, sheet.Error); continue; }
                if (!sheet.HasLayers) { Not(entry, "The PDF was plotted without layer information, so the model's linework cannot be told from the background. Plot it with \"Include layer information\" switched on."); continue; }
                var mine = models.Keys.Where(m => DrawingMatch.DrawingModelMatch.SourceFile(sheet, m, settings) is not null).OrderBy(m => m).ToList();
                if (mine.Count == 0)
                {
                    Not(entry, $"None of the models checked in this run is drawn on this sheet ({Few(models.Keys.OrderBy(m => m).ToList())}). The sheet is paired with a model by the attached file named in the layers of the PDF. If this is a layout plan, check its model in the same run.");
                    continue;
                }
                var reports = new List<DrawingMatch.DrawingMatchReport>();
                foreach (var m in mine)
                {
                    if (!loaded.TryGetValue(m, out var data)) loaded[m] = data = ReferenceModel.FromJson(File.ReadAllText(models[m]));
                    reports.Add(DrawingMatch.DrawingModelMatch.Compare(sheet, data, settings, new DrawingMatch.DrawingMatchOptions { Sheet = entry.Name, Model = m, ModelDate = data.SavedAt ?? data.ReadAt, ModelDateWord = data.SavedAt is null ? "read" : "saved" }));
                }
                entry.Matches = reports;
                all.AddRange(reports);
                var compared = reports.Where(r => r.WasCompared).ToList();
                var failed = reports.Where(r => !r.WasCompared).Select(r => $"Model {r.Model}: {r.Status}. {r.Reason}").ToList();
                if (compared.Count == 0) { Not(entry, string.Join(" ", failed)); continue; }
                foreach (var f in failed) entry.Notes.Add($"{part}: {f}");

                // One sheet drawn from two models: the numbers run on, and marks that are close together share a number.
                var plan = DrawingMatch.DrawingMatchOutput.Plan(entry.Name, reports, sheet);
                foreach (var r in compared)
                {
                    foreach (var (text, finding) in DrawingMatch.DrawingMatchOutput.Lines(r, plan)) entry.Lines.Add(new ReviewLine { Part = part, Text = text, Finding = finding });
                    foreach (var n in r.Left) entry.Notes.Add($"{part}: {n}");
                    if (r.DateNote is not null) entry.Notes.Add($"{part}: {r.DateNote}");
                }
                int sure = compared.Sum(r => r.Differences.Count(x => x.Sure)), ask = compared.Sum(r => r.Differences.Count(x => !x.Sure));
                entry.Match = sure + ask == 0 ? DrawingMatch.DrawingMatchOutput.SameWord : sure + ask == 1 ? "1 difference" : $"{sure + ask} differences";
                entry.MatchWhy = ((sure + ask == 0 ? "" : $"{sure} sure, {ask} for the team to confirm. ") + string.Join(" ", failed)).Trim();
                // The findings of the title block check that said "no comments" no longer stand alone.
                if (entry.Lines.Any(l => l.Part == part && l.Finding)) entry.Lines.RemoveAll(l => l.Part == "Drawing" && !l.Finding && l.Text == "Title block and layers checked, no comments.");
                if (plan.Marks.Count > 0)
                {
                    var name = ReferencePackage.SafeFileName(entry.Name) + " - marked.pdf";
                    var problem = DrawingMatch.MarkedPdf.Write(d.Path, Path.Combine(Folder, name), plan);
                    if (problem is null) entry.Picture = name;
                    else entry.Notes.Add($"{part}: {problem}");
                    int off = plan.Marks.Count(m => !m.Placed);
                    log?.Invoke($"Folder check, marked PDF of {entry.Name}: {plan.Marks.Count} numbers, {plan.Marks.Count(m => m.Style == DrawingMatch.SheetMark.CloudStyle)} with a cloud, {plan.Marks.Count(m => m.Style == DrawingMatch.SheetMark.DotStyle)} with a dot, {off} in the list only. " +
                        (plan.Problems.Count == 0 ? "Check of the marks: none touches a letter of the sheet or another mark." : "Check of the marks FOUND: " + string.Join(" ", plan.Problems)));
                    foreach (var t in plan.TakenOff) log?.Invoke($"Folder check, marked PDF of {entry.Name}: taken off the sheet, kept in the list. {t}");
                    if (off > 0) entry.Notes.Add($"{part}: {off} of the {plan.Marks.Count} numbers have no mark on the sheet, because there is no free place near them. They are in the list on the last page of the marked PDF.");
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"Folder check, drawing against model, {d.Name}: {ex}");
                Not(entry, "The comparison stopped with an error: " + ex.Message);
            }
        }
        foreach (var e in Entries.Where(e => e.Drawing))
            log?.Invoke($"Folder check, drawing against model, {e.Name}: {e.Match}. {e.MatchWhy}".TrimEnd());
        try
        {
            var status = DrawingMatch.DrawingMatchOutput.StatusSheet(Entries.Where(e => e.Drawing).OrderBy(e => e.Name).Select(e => (e.Name, e.FileKinds, e.Match ?? notCompared, e.MatchWhy ?? "",
                string.Join(", ", (e.Matches ?? []).Where(r => r.WasCompared).Select(r => r.Model)),
                (e.Matches ?? []).Sum(r => r.Differences.Count(x => x.Sure)), (e.Matches ?? []).Sum(r => r.Differences.Count(x => !x.Sure)), e.Match == notCompared ? "" : e.Picture ?? "")));
            var sheets = new List<XlsxSheet>();
            if (_drawingSheet is not null) sheets.Add(_drawingSheet);
            sheets.Add(status);
            if (all.Count > 0) sheets.Add(DrawingMatch.DrawingMatchOutput.Sheet(all));
            var excel = WriteExcel(DrawingsExcel, sheets);
            foreach (var e in Entries.Where(e => e.Drawing)) e.Excel = excel;
        }
        catch (Exception ex) { log?.Invoke("Folder check, drawing against model, Excel: " + ex.Message); }
    }

    private static string Few(List<string> names) => names.Count <= 4 ? string.Join(", ", names) : string.Join(", ", names.Take(4)) + $" and {names.Count - 4} more";

    private static XlsxSheet DrawingSheet(DrawingCheckReport report)
    {
        var x = new XlsxSheet { Name = "Drawings", Title = "Drawings: title blocks and layers", Columns = [("No", 6), ("Drawing", 34), ("Files", 14), ("Result", 12), ("In", 14), ("What was found", 80), ("Value now", 40), ("Should be", 40), ("Team reply", 24)] };
        x.Notes.Add($"Checked {report.RunAt:yyyy-MM-dd HH:mm} with {ToolVersion.Name}.");
        foreach (var d in report.Drawings)
        {
            foreach (var f in d.Findings) x.Add(x.Rows.Count + 1, d.Number, d.Files, f.ForReview ? "To check" : "To fix", f.Source, f.Problem, f.Found, f.Expected, "");
            foreach (var n in d.Notes) x.Add(x.Rows.Count + 1, d.Number, d.Files, "Not checked", "", n, "", "", "");
            if (d.Findings.Count + d.Notes.Count == 0) x.Add(x.Rows.Count + 1, d.Number, d.Files, "OK", "", "No findings.", "", "", "");
        }
        return x;
    }

    // ---------------- keeping it ----------------

    private void Keep(ReviewEntry e)
    {
        if (CommentHistory.Sent(e).Count > 0) Past.Add(new PastEntry { Entry = e, At = e.CopiedAt ?? StartedAt, Version = CheckerVersion });
    }

    private bool _held;

    /// <summary>
    /// Keeps the run. The folder is often inside OneDrive, which holds a file while it uploads it: tried again for some
    /// seconds, and a check never stops because of this file (the next step writes it again).
    /// </summary>
    public void Write(Action<string>? log = null)
    {
        if (Keep() is { } problem) log?.Invoke($"Folder check, {StateFile} could not be updated now, the check goes on: {problem.Message}");
    }

    private Exception? Keep()
    {
        try { Directory.CreateDirectory(Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex; }
        // Held the whole time on the last write: do not wait that long at every file.
        var problem = SafeFile.TryWrite(Path.Combine(Folder, StateFile), new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(this, ModelSnapshot.JsonOptions)), _held ? 0.5 : 5);
        _held = problem is not null;
        return problem;
    }

    /// <summary>Writes an Excel in the run folder and gives its name: "... (2).xlsx" when the first one is open in Excel or held by another program.</summary>
    private string WriteExcel(string file, IReadOnlyList<XlsxSheet> sheets)
    {
        for (int i = 1; ; i++)
        {
            var name = i == 1 ? file : Path.GetFileNameWithoutExtension(file) + $" ({i}).xlsx";
            // Another file's Excel is never written over.
            if (i > 1 && Entries.Any(e => !e.Drawing && string.Equals(e.Excel, name, StringComparison.OrdinalIgnoreCase))) continue;
            try { XlsxWriter.Write(Path.Combine(Folder, name), sheets); return name; }
            catch (Exception ex) when (i < 4 && (ex is IOException or UnauthorizedAccessException)) { }
        }
    }

    /// <summary>Every comment with something ticked, each under its file name.</summary>
    public string AllComments() => string.Join("\r\n\r\n", Entries.Where(e => e.Ticked > 0).Select(e => string.Join(", ", e.Paths.Select(Path.GetFileName)) + "\r\n" + e.Comment())) + "\r\n";

    /// <summary>The same model name can be in two subfolders.</summary>
    private string Unique(string file)
    {
        var name = file;
        for (int i = 2; Entries.Any(e => string.Equals(e.Excel, name, StringComparison.OrdinalIgnoreCase)); i++) name = Path.GetFileNameWithoutExtension(file) + " (" + i + ").xlsx";
        return name;
    }

    private static DateTime? TimeOf(string? path)
    {
        try { return path is { Length: > 0 } && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (Exception) { return null; }
    }

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
}
