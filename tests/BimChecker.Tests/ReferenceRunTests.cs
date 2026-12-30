using BimChecker.Core.Reference;

namespace BimChecker.Tests;

/// <summary>Test version 9.6: "Collect from a folder" - bad files, stopping, going on, and the one saved file.</summary>
public class ReferenceRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bimrun-" + Guid.NewGuid().ToString("N"));
    private string Models => Path.Combine(_root, "Models");
    private string Runs => Path.Combine(_root, "Runs");

    public ReferenceRunTests()
    {
        Directory.CreateDirectory(Path.Combine(Models, "sub"));
        foreach (var f in new[] { "a.dwg", "b.DWG", "c.dwg", "notes.txt", "sub/a.dwg" }) File.WriteAllText(Path.Combine(Models, f), "x");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static ReferenceModel Good(string path, Action<string> tell)
    {
        tell("Reading...");
        var m = ReferenceModelTests.Sample();
        m.FileName = Path.GetFileNameWithoutExtension(path);
        NetworkClassifier.Classify(m);
        return m;
    }

    private ReferenceRun Start(bool sub = true) => ReferenceRun.Start(Runs, Models, ReferenceRun.FindModels(Models, sub));
    private static void Read(ReferenceRun run, Func<string, Action<string>, ReferenceModel>? read = null, Func<bool>? stop = null) =>
        run.ReadAll(read ?? Good, stop ?? (() => false), (_, _, _, _) => { });

    [Fact]
    public void Only_dwg_files_are_found_and_subfolders_when_asked()
    {
        Assert.Equal(3, ReferenceRun.FindModels(Models, false).Count);
        Assert.Equal(4, ReferenceRun.FindModels(Models, true).Count);
    }

    [Fact]
    public void A_bad_model_is_reported_by_name_and_the_rest_are_read()
    {
        var run = Start();
        Read(run, (p, t) => p.EndsWith("b.DWG") ? throw new InvalidOperationException("Drawing file is not valid") : Good(p, t));
        Assert.Equal(3, run.Models.Count(m => m.State == "read"));
        var bad = Assert.Single(run.Models, m => m.State == "failed");
        Assert.Equal("b", bad.Name);
        Assert.Equal("Drawing file is not valid", bad.Error);
        Assert.Equal("Could not be read", bad.ResultText);
        var ok = run.Models.First(m => m.State == "read");
        Assert.Equal((7, 1, 1, 1), (ok.Pipes, ok.Structures, ok.PressureParts, ok.Alignments));
    }

    [Fact]
    public void Broken_data_references_and_unread_parts_show_as_gaps()
    {
        var run = Start(false);
        Read(run, (p, t) =>
        {
            var m = Good(p, t);
            if (p.EndsWith("a.dwg")) m.References.Add(new RefReference { Kind = "Surface", Name = "FGL", Broken = true });
            if (p.EndsWith("c.dwg")) m.Notes.Add("Could not read surfaces: error");
            return m;
        });
        Assert.Equal(["Read, with gaps", "Read", "Read, with gaps"], run.Models.Select(m => m.ResultText));
        Assert.Equal(1, run.Models[0].BrokenReferences);
    }

    [Fact]
    public void Stop_in_the_middle_of_a_model_keeps_the_ones_before_and_it_goes_on_later()
    {
        var run = Start();
        bool stop = false;
        Read(run, (p, t) => { if (p.EndsWith("b.DWG")) stop = true; return Good(p, t); }, () => stop);
        Assert.True(run.Stopped);
        Assert.Equal(1, run.Models.Count(m => m.State == "read"));
        Assert.Equal(3, run.Waiting);

        var again = ReferenceRun.FindUnfinished(Runs, Models + Path.DirectorySeparatorChar)!;
        again.Continue(ReferenceRun.FindModels(Models, true));
        var readNow = new List<string>();
        Read(again, (p, t) => { readNow.Add(p); return Good(p, t); });
        Assert.Equal(3, readNow.Count);
        Assert.All(again.Models, m => Assert.Equal("read", m.State));
    }

    [Fact]
    public void The_model_that_closed_civil3d_is_not_tried_again_and_a_changed_model_is_read_again()
    {
        var run = Start(false);
        Read(run);
        run.Models[1].State = ReferenceRunItem.ReadingState; // as left on disk when the product closes while reading
        run.Write();
        File.SetLastWriteTimeUtc(run.Models[2].Path, DateTime.UtcNow.AddHours(1));

        var again = ReferenceRun.FindUnfinished(Runs, Models)!;
        again.Continue(ReferenceRun.FindModels(Models, false));
        Assert.Equal(["read", "failed", "waiting"], again.Models.Select(m => m.State));
        again.Models[0].State = ReferenceRunItem.FailedState; // an ordinary failure is tried again, the one that closed Civil 3D is not
        again.Continue(ReferenceRun.FindModels(Models, false));
        Assert.Equal(["waiting", "failed", "waiting"], again.Models.Select(m => m.State));
        Assert.Contains("closed while this model was being read", again.Models[1].Error);
    }

    [Fact]
    public void One_saved_file_holds_the_confirmed_types_and_choices_and_lists_the_failed_models()
    {
        var run = Start();
        Read(run, (p, t) => p.EndsWith("c.dwg") ? throw new IOException("locked") : Good(p, t));
        var read = run.Models.Where(m => m.State == "read").ToList();
        Assert.Equal(3, read.Select(m => m.Package).Distinct().Count()); // a.dwg is in two folders
        read[0].Status = "approved";
        read[0].Networks.Single(n => n.Name == "Network - (1)").Type = "ict";
        read[1].Status = ReferenceRunItem.LeftOut;
        run = ReferenceRun.Open(run.Folder) is { } r && r.Models.Count == 4 ? run : throw new Exception("state not kept");

        var zip = Path.Combine(_root, "all.zip");
        Assert.Equal(2, run.SaveAll(zip));
        var models = ReferenceRun.LoadAll(zip).ToList();
        Assert.Equal(["approved", ReferenceExample.NotSaid], models.Select(m => m.Example.Status));
        Assert.Equal("ict", models[0].Networks.Single(n => n.Name == "Network - (1)").Type);
        Assert.Null(ReferenceRun.FindUnfinished(Runs, Models)); // finished
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        using var csv = new StreamReader(z.GetEntry("summary.csv")!.Open());
        var text = csv.ReadToEnd();
        Assert.Contains("locked", text);
        Assert.Contains("Leave out", text);
        Assert.Equal(4, Directory.GetFiles(Models, "*", SearchOption.AllDirectories).Count(f => f.EndsWith("dwg", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(5, Directory.GetFiles(Models, "*", SearchOption.AllDirectories).Length); // nothing written there
    }
}
