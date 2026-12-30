using System.Diagnostics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Dwg;
using Xunit.Abstractions;

namespace BimChecker.Tests;

/// <summary>Test version 10.9: drawings are read by the background reader program, several at once, without Civil 3D.</summary>
public sealed class BackgroundReaderTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reader").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "BimChecker.Reader.exe" : "BimChecker.Reader");
    private static readonly string Profile = File.ReadAllText(Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr", "hsr.project-profile.json"));
    private const string No = "P2426-1B1-EUT-DG-42151";

    /// <summary>A sheet as the team's: title block with a hidden revision row, a block in a block, and things that are not drawn.</summary>
    private string Sheet(string name = No, bool nested = false, bool titleBlock = true)
    {
        var doc = new CadDocument(ACadVersion.AC1032);
        Layer L(string n, bool on = true, bool frozen = false)
        {
            var l = new Layer(n) { IsOn = on };
            if (frozen) l.Flags |= LayerFlags.Frozen;
            doc.Layers.Add(l);
            return l;
        }
        var used = L("C-USED"); var inner = L("C-INNER"); var hidden = L("C-HIDDEN"); var unused = L("C-UNUSED"); L("C-EMPTY"); var off = L("C-OFF", on: false);
        doc.Entities.Add(new Line { Layer = used }); doc.Entities.Add(new Line { Layer = used });
        doc.Entities.Add(new Line { Layer = hidden, IsInvisible = true });
        var deep = new BlockRecord("DEEP"); deep.Entities.Add(new Circle { Radius = 1, Layer = inner });
        var outer = new BlockRecord("OUTER"); outer.Entities.Add(new Insert(deep) { Layer = used });
        var never = new BlockRecord("NEVER"); never.Entities.Add(new Line { Layer = unused });
        doc.BlockRecords.Add(deep); doc.BlockRecords.Add(outer); doc.BlockRecords.Add(never);
        doc.Entities.Add(new Insert(outer) { Layer = used }); doc.Entities.Add(new Insert(outer) { Layer = used });
        if (titleBlock)
        {
            var tb = new BlockRecord("TTLB");
            tb.Entities.Add(new Line { Layer = used });
            doc.BlockRecords.Add(tb);
            var i = new Insert(tb) { Layer = used };
            void A(string tag, string value, bool hide = false, Layer? on = null) => i.Attributes.Add(new AttributeEntity { Tag = tag, Value = value, Layer = on ?? used, Flags = hide ? AttributeFlags.Hidden : AttributeFlags.None });
            A("DRAWINGNUMBER", name + "-3"); A("NR1", "AA"); A("REV5", "XX", hide: true); A("SECRET", "x", on: off);
            if (nested) { var holder = new BlockRecord("HOLDER"); doc.BlockRecords.Add(holder); holder.Entities.Add(i); doc.PaperSpace.Entities.Add(new Insert(holder) { Layer = used }); }
            else doc.PaperSpace.Entities.Add(i);
        }
        var path = Path.Combine(_dir, name + ".dwg");
        DwgWriter.Write(path, doc);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sheet_gives_its_visible_title_block_and_the_layers_of_what_is_drawn(bool nested)
    {
        var d = DwgDrawingReader.Read(Sheet(nested: nested), new ReaderAnswer());
        var tb = Assert.Single(d.Sheets).TitleBlock!;
        Assert.Equal(No + "-3", tb.Get("DRAWINGNUMBER"));
        Assert.Equal("AA", tb.Get("NR1"));
        Assert.False(tb.Props.ContainsKey("REV5"));
        Assert.False(tb.Props.ContainsKey("SECRET"));
        Assert.Equal(["C-INNER", "C-USED"], d.Layers.Where(l => l.Get("OnDrawing") == "true" && l.Name.StartsWith("C-") && l.Name != "C-OFF").Select(l => l.Name).Order());
        Assert.Equal("1", d.Layers.Single(l => l.Name == "C-INNER").Get("ObjectCount")); // the parts of a block count once, as in Civil 3D
        Assert.Equal("0", d.Layers.Single(l => l.Name == "C-UNUSED").Get("ObjectCount"));
        Assert.Contains(d.Layers, l => l.Name == "C-EMPTY");
    }

    private BackgroundReader Reader(List<string> log, IEnumerable<string> files, string? program = null, int most = 3, Func<long>? free = null, TimeSpan? limit = null) =>
        new(program ?? Program, files, Profile, log.Add, most, free ?? (() => 64L << 30), limit);

    [Fact]
    public void Several_files_are_read_at_once_by_the_program_and_come_back_whole()
    {
        var files = Enumerable.Range(0, 6).Select(n => Sheet("P2426-1B1-EUT-DG-4215" + n)).ToList();
        var log = new List<string>();
        using (var r = Reader(log, files))
            foreach (var f in files)
            {
                var d = r.Read(f, null, out var problem);
                Assert.True(problem is null, problem);
                Assert.Equal(f, d!.Path);
                Assert.Equal(Path.GetFileNameWithoutExtension(f) + "-3", d.Sheets[0].TitleBlock!.Get("drawingnumber")); // names without regard to case, also after JSON
            }
        output.WriteLine(string.Join("\n", log));
        Assert.Contains(log, l => l.StartsWith("Background reader: 6 files read") && l.Contains("up to 3 at the same time"));
        Assert.Contains(log, l => l.Contains("load ") && l.Contains("layers ") && l.Contains("title blocks "));
    }

    [Fact]
    public void With_little_memory_free_files_are_read_one_at_a_time()
    {
        var files = Enumerable.Range(0, 3).Select(n => Sheet("S" + n)).ToList();
        var log = new List<string>();
        using (var r = Reader(log, files, free: () => 1L << 30)) foreach (var f in files) Assert.NotNull(r.Read(f, null, out _));
        Assert.Contains(log, l => l.Contains("up to 1 at the same time"));
    }

    [Fact]
    public void A_damaged_file_is_handed_back_with_the_reason_and_the_others_are_read()
    {
        var bad = Path.Combine(_dir, "bad.dwg");
        File.WriteAllText(bad, "AC1032 this is not a drawing");
        var good = Sheet();
        var log = new List<string>();
        using var r = Reader(log, [bad, Path.Combine(_dir, "gone.dwg"), good]);
        Assert.Null(r.Read(bad, null, out var why));
        Assert.False(string.IsNullOrEmpty(why));
        Assert.Null(r.Read(Path.Combine(_dir, "gone.dwg"), null, out _));
        Assert.NotNull(r.Read(good, null, out _));
        Assert.Contains(log, l => l.Contains("bad.dwg") && l.Contains("NOT READ"));
    }

    [Fact]
    public void A_program_that_is_missing_or_not_allowed_to_start_says_so_at_once()
    {
        var f = Sheet();
        var log = new List<string>();
        using (var r = Reader(log, [f], program: Path.Combine(_dir, "none.exe"))) { Assert.Null(r.Read(f, null, out var why)); Assert.Contains("not installed", why); }
        var text = Path.Combine(_dir, "blocked.exe"); File.WriteAllText(text, "x");
        using (var r = Reader(log, [f], program: text)) { Assert.Null(r.Read(f, null, out var why)); Assert.Contains("could not be started", why); }
    }

    [Fact]
    public void Stop_ends_the_wait_and_the_programs_and_leaves_no_files()
    {
        if (OperatingSystem.IsWindows()) return;
        var slow = Path.Combine(_dir, "slow.sh");
        File.WriteAllText(slow, "#!/bin/sh\nexec sleep 60\n");
        File.SetUnixFileMode(slow, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        var f = Sheet();
        var clock = Stopwatch.StartNew();
        int calls = 0;
        using (var r = Reader([], [f], slow)) Assert.Throws<OperationCanceledException>(() => r.Read(f, _ => { if (++calls == 3) throw new OperationCanceledException(); }, out string? _));
        using (var r = Reader([], [f], slow, limit: TimeSpan.FromSeconds(1))) { Assert.Null(r.Read(f, null, out var why)); Assert.Contains("took more than", why); }
        Assert.True(clock.Elapsed.TotalSeconds < 15);
    }

    [Fact]
    public void A_drawing_without_a_title_block_is_read_and_has_no_sheet()
    {
        var a = new ReaderAnswer();
        Assert.Empty(DwgDrawingReader.Read(Sheet(titleBlock: false), a).Sheets);
        Assert.Null(a.Error);
    }

    /// <summary>The team's real drawing (not in the repository): BIMCHECK_DRAWINGS = a folder with P2426-1A1-EBH-DG-55119.dwg and .pdf.</summary>
    [Fact]
    public void The_real_sheet_55119_gives_its_own_number_and_all_its_layers()
    {
        if (Environment.GetEnvironmentVariable("BIMCHECK_DRAWINGS") is not { Length: > 0 } root) return;
        string dwg = Path.Combine(root, "P2426-1A1-EBH-DG-55119.dwg"), pdf = Path.ChangeExtension(dwg, ".pdf");
        var log = new List<string>();
        DrawingFile d, p;
        using (var r = Reader(log, [dwg, pdf])) { d = r.Read(dwg, null, out _)!; p = r.Read(pdf, null, out _)!; }
        output.WriteLine(string.Join("\n", log));
        var tb = Assert.Single(d.Sheets).TitleBlock!;
        Assert.Equal("P2426-1A1-EBH-DG-55119-2", tb.Get("DRAWINGNUMBER"));
        Assert.Equal("ISSUED FOR REVIEW", tb.Get("SH_SUITABILITY1"));
        Assert.Equal(1762, d.Layers.Count(l => l.Get("OnDrawing") == "true"));
        Assert.Contains(d.Layers, l => l.Name == "P2426-1A1-EBH-DM-55001$0$C-STRM-PIPE" && l.Get("OnDrawing") == "true"); // only Civil 3D objects are on it
        Assert.Contains(1000.0, d.Sheets[0].Viewports[0].Scales.Select(s => Math.Round(s, 1)));
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var result = Assert.Single(new DrawingCheck(RuleSetLoader.Load(RuleSetLoader.FindTool(dir, "titleblocks")!), RuleSetLoader.Load(RuleSetLoader.FindTool(dir, "model")!), ProjectProfile.Load(Path.Combine(dir, "hsr.project-profile.json")), null).Run([d, p], root).Drawings);
        foreach (var f in result.Findings) output.WriteLine($"{(f.ForReview ? "check" : "FIX")} {f.Source} {f.Problem[..Math.Min(200, f.Problem.Length)]}");
        Assert.DoesNotContain(result.Findings, f => f.Topic is DrawingTopic.Number or DrawingTopic.Status or DrawingTopic.ViewportScale);
    }
}
