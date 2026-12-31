using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using BimChecker.Core.Reference;
using BimChecker.Core.Review;
using Xunit.Abstractions;

namespace BimChecker.Tests;

/// <summary>
/// The standalone app: Civil 3D models are read by Civil 3D's Core Console, started by <see cref="ModelEngine"/>.
/// The console itself only exists on Windows with Civil 3D, so here a small program stands in for it: it gets the same
/// command line, script and job file, and answers as the engine does (or fails in the ways a real one can).
/// </summary>
public sealed class ModelEngineTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("engine").FullName;
    private readonly List<string> _log = [];
    public void Dispose()
    {
        output.WriteLine(string.Join("\n", _log));
        Directory.Delete(_dir, true);
    }

    private static string Rules => Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
    private string Calls => Path.Combine(_dir, "calls.txt");
    private string[] CallLines => File.Exists(Calls) ? File.ReadAllLines(Calls) : [];

    private static ModelSnapshot Model(string name = "P2426-1B1-EUT-DD-08051")
    {
        var m = SplashScreenTests.Model(p => { p["REVISION"] = "01"; p["REV1"] = "01"; });
        m.FileName = name;
        m.ReadNotes.Add("A note on reading.");
        m.Elements[0].Unsure = new Dictionary<string, string> { ["DRAWINGNUMBER"] = "a field" };
        int id = 100;
        foreach (var l in new[] { "0", "C-ANNO-TABL-PATT", "A-DETL-THIN", "c-road-prof-text", "Wrong layer" }) m.Elements.Add(new SnapshotElement { Id = (id++).ToString("X"), Kind = "Layer", Name = l, Props = { ["Name"] = l, ["ObjectCount"] = "3" } });
        foreach (var n in new[] { "JCB_TRN_SU_EX_EGL_1B1_031", "JCB-TRN-SU-EX-EGL-1B1-031", "Alignment - (1)" }) m.Elements.Add(new SnapshotElement { Id = (id++).ToString("X"), Kind = "Civil3DObject", Name = n, Props = { ["Name"] = n } });
        m.Reference = new ReferenceModel { FileName = name, Units = "Meters" };
        return m;
    }

    /// <summary>The stand-in console. <paramref name="refuses"/>: a switch it does not know (it ends at once, as a real one does).</summary>
    private EngineInstall Console(string? refuses = null, string? error = null, double seconds = 0, bool dies = false, bool silent = false, string? version = null, bool noCivil = false)
    {
        var answer = Path.Combine(_dir, "model-answer.json");
        var m = Model();
        File.WriteAllText(answer, new EngineAnswer { Version = version ?? ToolVersion.Number, Product = "Civil 3D 2026", Model = error is null ? m : null, Reference = m.Reference!.ToJson(), Error = error, Seconds = 1.5 }.ToJson());
        var dll = Path.Combine(_dir, "bundle", "BimChecker.Civil3D.Engine.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        File.WriteAllText(dll, "");
        var console = Path.Combine(_dir, "accoreconsole-" + Guid.NewGuid().ToString("N")[..6]);
        File.WriteAllText(console, $$"""
            #!/usr/bin/env python3
            import sys, os, json, time, shutil
            args = sys.argv[1:]
            open({{Py(Calls)}}, 'a').write(' '.join(args) + '\n')
            print('AutoCAD Core Engine Console - Copyright Autodesk')
            refuses = {{Py(refuses ?? "")}}
            if refuses and refuses in args:
                print('Invalid switch: ' + refuses); sys.exit(1)
            script = open(args[args.index('/s') + 1]).read()
            assert 'BIMCHECKENGINE' in script and {{Py(dll.Replace('\\', '/'))}} in script.replace('\\', '/'), script
            if {{(silent ? "True" : "False")}}:
                time.sleep(30); sys.exit(0)
            job = json.load(open(os.environ['BIMCHECK_JOB']))
            open(job['progress'], 'w').write('starting')
            if job['kind'] == 'probe':
                a = {'version': {{Py(ToolVersion.Number)}}, 'product': 'Civil 3D 2026'}
                if {{(noCivil ? "True" : "False")}}: a['error'] = 'Civil 3D objects are not available'
                json.dump(a, open(job['answer'] + '.tmp', 'w')); os.rename(job['answer'] + '.tmp', job['answer']); sys.exit(0)
            assert '/i' in args and os.path.exists(args[args.index('/i') + 1])
            open(job['progress'], 'w').write('reading pipe networks')
            time.sleep({{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}})
            if {{(dies ? "True" : "False")}}:
                print('FATAL ERROR: Unhandled Access Violation Reading 0x0000'); sys.exit(3)
            shutil.copy({{Py(answer)}}, job['answer'] + '.tmp'); os.rename(job['answer'] + '.tmp', job['answer'])
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(console, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        return new EngineInstall { Version = "2026", Folder = _dir, Console = console, Profile = "<<C3D_Metric>>", EngineDll = dll };
    }

    private static string Py(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    private string File_(string name = "P2426-1B1-EUT-DD-08051.dwg")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, name);
        return path;
    }

    private ModelEngine Engine(EngineInstall? install, TimeSpan? limit = null, TimeSpan? start = null, string? why = null) => new(install, why, _log.Add, limit, start);

    private static ModelSnapshot Read(ModelEngine e, string path, Action<string>? tell = null) => e.ReadModel(path, ["Uniclass"], new Dictionary<string, double> { ["gapMm"] = 5 }, tell ?? (_ => { }));

    private static bool Linux => !OperatingSystem.IsWindows();

    [Fact]
    public void The_command_line_and_the_script_are_what_Civil_3D_needs()
    {
        var i = new EngineInstall { Version = "2026", Folder = @"C:\Program Files\Autodesk\AutoCAD 2026", Profile = "<<C3D_Metric>>", EngineDll = @"C:\Users\A B\AppData\Roaming\Autodesk\ApplicationPlugins\BimChecker.bundle\Contents\2026\BimChecker.Civil3D.Engine.dll" };
        i.Folder = i.Folder.Replace('\\', Path.DirectorySeparatorChar);
        var aec = Path.Combine(i.Folder, "AecBase.dbx");
        Assert.Equal($"/i \"D:\\Review 12\\m.dwg\" /ld \"{aec}\" /p \"<<C3D_Metric>>\" /product \"C3D\" /readonly /s \"C:\\t\\engine.scr\"", ModelEngine.Arguments(i, ModelEngine.Ways[0], @"D:\Review 12\m.dwg", @"C:\t\engine.scr"));
        Assert.Equal($"/ld \"{aec}\" /p \"<<C3D_Metric>>\" /product \"C3D\" /s \"s\"", ModelEngine.Arguments(i, ModelEngine.Ways[0], null, "s"));
        Assert.Equal("/i \"m.dwg\" /product \"C3D\" /s \"s\"", ModelEngine.Arguments(i, ModelEngine.Ways[2], "m.dwg", "s", readOnly: false));
        Assert.Equal("/i \"m.dwg\" /readonly /s \"s\"", ModelEngine.Arguments(i, ModelEngine.Ways[3], "m.dwg", "s"));
        i.Profile = null;
        Assert.DoesNotContain("/p ", ModelEngine.Arguments(i, ModelEngine.Ways[0], "m.dwg", "s"));

        var lisp = ModelEngine.Script(i, ModelEngine.Ways[0]).Split("\r\n");
        Assert.Equal(4, lisp.Length);                                            // three lines, each ended: the console reads to the end of a line
        Assert.EndsWith("/C3D/AeccDbMgd.dll\")", lisp[0]);
        Assert.StartsWith("(command \"_.NETLOAD\" \"C:/", lisp[0].Replace('\\', '/'));
        Assert.Equal("(command \"_.NETLOAD\" \"C:/Users/A B/AppData/Roaming/Autodesk/ApplicationPlugins/BimChecker.bundle/Contents/2026/BimChecker.Civil3D.Engine.dll\")", lisp[1]);
        Assert.DoesNotContain('\\', lisp[1]);                                    // a backslash would be an escape in AutoLISP
        Assert.Equal("BIMCHECKENGINE", lisp[2]);
        Assert.Equal($"NETLOAD \"{i.EngineDll}\"", ModelEngine.Script(i, ModelEngine.Ways[1]).Split("\r\n")[1]);
    }

    [Fact]
    public void What_the_engine_read_comes_back_whole()
    {
        var m = Model();
        var back = EngineAnswer.FromJson(new EngineAnswer { Version = "1", Model = m, Reference = m.Reference!.ToJson() }.ToJson()).Model!;
        Assert.Equal(m.ToJson(), back.ToJson());
        Assert.Equal("Meters", back.Reference!.Units);                           // the snapshot itself does not save it
        Assert.True(back.Document.ContainsKey(m.Document.Keys.First().ToUpperInvariant()));
        Assert.Equal("a field", back.Elements[0].Unsure!["drawingnumber"]);
        var file = Path.Combine(_dir, "answer.json");
        new EngineAnswer { Version = "1", Model = m, Reference = m.Reference!.ToJson() }.Save(file);
        Assert.False(File.Exists(file + ".tmp"));
        Assert.DoesNotContain('\n', File.ReadAllText(file));
        var loaded = EngineAnswer.Load(file).Model!;
        Assert.Equal(m.ToJson(), loaded.ToJson());
        Assert.Equal("a field", loaded.Elements[0].Unsure!["DrawingNumber"]);
        Assert.Equal("Meters", loaded.Reference!.Units);
        Assert.Equal(back.Elements[0].Props.Values, m.Elements[0].Props.Keys.Select(k => back.Elements[0].Props[k.ToLowerInvariant()]));
    }

    [Fact]
    public void The_way_that_works_is_found_on_an_empty_drawing_and_then_kept()
    {
        if (!Linux) return;
        var e = Engine(Console(refuses: "/ld"));
        var said = new List<string>();
        var m = Read(e, File_(), said.Add);
        Assert.Equal("3", e.Way);
        Assert.True(e.ReadOnly);
        Assert.Equal("P2426-1B1-EUT-DD-08051", m.FileName);
        Assert.NotNull(m.Reference);
        Assert.Contains("Read in the background by Civil 3D 2026, without opening its window.", m.ReadNotes);
        Assert.Contains("A note on reading.", m.ReadNotes);
        // Ways 1 and 2 refused, way 3 proven without a drawing, then the model, read-only.
        Assert.Equal(4, CallLines.Length);
        Assert.All(CallLines.Take(3), l => Assert.DoesNotContain("/i ", l));
        Assert.StartsWith("/i " + File_(), CallLines[3]);
        Assert.Contains("/product C3D /readonly /s", CallLines[3]);
        Assert.Contains(_log, l => l.StartsWith("Model engine: way 1") && l.Contains("does not work") && l.Contains("Invalid switch: /ld"));
        Assert.Contains(_log, l => l.StartsWith("Model engine: way 3 works on this computer"));
        Assert.Contains(_log, l => l.StartsWith("Model engine | P2426-1B1-EUT-DD-08051.dwg | ") && l.Contains("of which reading 1.5 s") && l.Contains("way 3"));
        Assert.Contains(said, s => s.StartsWith("Starting Civil 3D 2026 in the background (trying way 1 of 4)"));

        Read(e, File_("P2426-1B1-ECH-DD-08001.dwg"));
        Assert.Equal(5, CallLines.Length);                                       // no trying the second time
    }

    [Fact]
    public void A_console_that_does_not_know_read_only_is_started_without_it()
    {
        if (!Linux) return;
        var e = Engine(Console(refuses: "/readonly"));
        Read(e, File_());
        Assert.Equal("1", e.Way);
        Assert.False(e.ReadOnly);
        Assert.Equal(3, CallLines.Length);                                       // proven, refused with the switch, read without it
        Assert.DoesNotContain("/readonly", CallLines[2]);
        Read(e, File_());
        Assert.Equal(4, CallLines.Length);
    }

    [Fact]
    public void A_way_remembered_from_before_that_no_longer_works_is_found_again()
    {
        if (!Linux) return;
        var e = Engine(Console(refuses: "/p"));
        e.Way = "1";
        Read(e, File_());
        Assert.Equal("3", e.Way);
        Assert.True(e.ReadOnly);
    }

    [Fact]
    public void A_console_without_Civil_3D_objects_is_not_taken_as_working()
    {
        if (!Linux) return;
        var e = Engine(Console(noCivil: true));
        var ex = Assert.Throws<InvalidOperationException>(() => Read(e, File_()));
        Assert.Contains("could not be started in the background (Civil 3D objects are not available)", ex.Message);
        Assert.EndsWith(ModelEngine.UseAddin, ex.Message);
        Assert.Equal(4, CallLines.Length);
        Assert.Null(e.Way);
    }

    [Fact]
    public void A_model_Civil_3D_cannot_read_says_why_and_the_next_one_is_read()
    {
        if (!Linux) return;
        var e = Engine(Console(error: "Civil 3D could not read it: eInvalidInput"));
        var ex = Assert.Throws<InvalidOperationException>(() => Read(e, File_()));
        Assert.StartsWith("Civil 3D could not read it: eInvalidInput", ex.Message);
        Assert.Contains("NOT READ", _log.Last());
        Assert.Equal("1", e.Way);                                                 // the way is fine, the file is not
    }

    [Fact]
    public void A_console_that_closes_on_a_model_only_loses_that_model()
    {
        if (!Linux) return;
        var e = Engine(Console(dies: true));
        var ex = Assert.Throws<InvalidOperationException>(() => Read(e, File_()));
        Assert.Contains("Civil 3D's console ended while reading (code 3)", ex.Message);
        Assert.Contains("FATAL ERROR: Unhandled Access Violation", ex.Message);
        Assert.Equal(3, CallLines.Length);                                        // proven, then twice: the second time the engine leaves out the step that closed it
    }

    [Fact]
    public void Stop_and_the_time_limit_end_the_console()
    {
        if (!Linux) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var e = Engine(Console(seconds: 30), limit: TimeSpan.FromSeconds(1.5));
        var ex = Assert.Throws<InvalidOperationException>(() => Read(e, File_()));
        Assert.Contains("it took more than 2 seconds", ex.Message);
        int calls = 0;
        var said = new List<string>();
        e = Engine(Console(seconds: 30));
        Assert.Throws<OperationCanceledException>(() => Read(e, File_(), s => { said.Add(s); if (s.Contains("pipe networks") && ++calls == 2) throw new OperationCanceledException(); }));
        Assert.Contains("In the background: reading pipe networks...", said);
        // A console that never loads the engine: every way gets its short time, then the person is told what to do.
        e = Engine(Console(silent: true), start: TimeSpan.FromSeconds(0.6));
        ex = Assert.Throws<InvalidOperationException>(() => Read(e, File_()));
        Assert.Contains("could not be started in the background", ex.Message);
        Assert.True(clock.Elapsed.TotalSeconds < 25, clock.Elapsed.ToString());
    }

    [Fact]
    public void Without_Civil_3D_or_with_another_version_of_the_engine_the_person_is_told()
    {
        var none = EngineInstall.Pick([], out var why);
        Assert.Null(none);
        Assert.Equal("Civil 3D 2024, 2025 or 2026 was not found on this computer", why);
        var ex = Assert.Throws<InvalidOperationException>(() => Read(Engine(null, why: why), File_()));
        Assert.Equal("Not read: Civil 3D 2024, 2025 or 2026 was not found on this computer. A model can only be read by Civil 3D. " + ModelEngine.UseAddin, ex.Message);
        Assert.Null(Engine(null, why: why).ReadDrawing(File_(), _ => { }, out var problem));
        Assert.StartsWith("Not read: Civil 3D 2024", problem);

        var a = Console();
        var old = new EngineInstall { Version = "2024", Folder = _dir, Console = a.Console, EngineDll = a.EngineDll };
        var noEngine = new EngineInstall { Version = "2026", Folder = _dir, Console = a.Console, EngineDll = Path.Combine(_dir, "none.dll") };
        Assert.Same(old, EngineInstall.Pick([old, noEngine], out _));              // the newest that has our engine
        Assert.Null(EngineInstall.Pick([noEngine], out why));
        Assert.Contains("engine for Civil 3D 2026 is not installed", why);
        if (!Linux) return;
        ex = Assert.Throws<InvalidOperationException>(() => Read(Engine(Console(version: "10.9")), File_()));
        Assert.Contains("The installed engine is version 10.9", ex.Message);
    }

    [Fact]
    public void The_console_writes_two_bytes_a_letter_and_is_still_read()
    {
        var text = "Loading AEC Base...\r\nCommand: BIMCHECKENGINE\r\n";
        Assert.Equal(text, ModelEngine.ConsoleText.Decode(System.Text.Encoding.Unicode.GetBytes(text)));
        Assert.Equal(text, ModelEngine.ConsoleText.Decode(System.Text.Encoding.UTF8.GetBytes(text)));
        Assert.Equal("Command:", ModelEngine.ConsoleText.Decode(System.Text.Encoding.Unicode.GetBytes("Comm\b\band:")).Replace("Command:", "Command:"));
    }

    /// <summary>The whole folder check with the models coming through the console gives the same lines as with the models read directly.</summary>
    [Fact]
    public void A_folder_checked_through_the_engine_gives_the_same_findings()
    {
        if (!Linux) return;
        var root = Fixtures.TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root, "Review 12")).FullName;
        var path = Path.Combine(folder, "P2426-1B1-EUT-DD-08051.dwg");
        File.WriteAllText(path, "x");
        var midp = SplashScreenTests.Midp(root);
        List<string> Lines(Func<string, Action<string>, ModelSnapshot> read)
        {
            var run = FolderReview.Start(Path.Combine(root, "runs" + Guid.NewGuid().ToString("N")), folder, [(path, false)], midp);
            run.CheckAll(ModelCheckSet.Load(Rules, midp), read, p => new DrawingFile { Path = p }, () => false, (_, _, _, _) => { });
            var e = Assert.Single(run.Entries);
            Assert.Equal(ReviewFile.Done, run.Files[0].State);
            return e.Lines.Select(l => l.Part + " | " + l.Text + " | " + l.Finding).ToList();
        }
        var direct = Lines((p, tell) => Model());
        var engine = Engine(Console());
        var through = Lines((p, tell) => Read(engine, p, tell));
        output.WriteLine(string.Join("\n", direct));
        Assert.True(direct.Count(l => l.EndsWith("True")) >= 3, direct.Count.ToString());
        Assert.Equal(direct, through);

        // A model the engine cannot read is "could not be checked" with what to do; the run goes on.
        var broken = Engine(Console(dies: true));
        var run2 = FolderReview.Start(Path.Combine(root, "runs2"), folder, [(path, false)], midp);
        run2.CheckAll(ModelCheckSet.Load(Rules, midp), (p, tell) => Read(broken, p, tell), p => new DrawingFile { Path = p }, () => false, (_, _, _, _) => { });
        Assert.Equal(ReviewFile.Failed, run2.Files[0].State);
        Assert.Contains("type BIMCHECK", run2.Files[0].Error);
        Assert.False(run2.Files[0].ClosedProduct);                                // so BIMCHECK in Civil 3D takes it up when the person goes on
    }

    /// <summary>
    /// Autodesk: a DLL for the Core Console must not reference AcMgd.dll, it can crash the console. Nor may the engine
    /// need a window. Looks at the engines built by tools/build-addins.sh; passes without looking when none is built.
    /// </summary>
    [Fact]
    public void The_engine_needs_nothing_that_the_Core_Console_does_not_have()
    {
        var bin = Path.Combine(SplashScreenTests.RepoRoot(), "src", "BimChecker.Civil3D.Engine", "bin", "Release");
        if (!Directory.Exists(bin)) return;
        foreach (var dll in Directory.GetFiles(bin, "BimChecker.Civil3D.Engine.dll", SearchOption.AllDirectories))
        {
            using var stream = File.OpenRead(dll);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            var names = md.AssemblyReferences.Select(r => md.GetString(md.GetAssemblyReference(r).Name)).ToList();
            output.WriteLine(Path.GetFileName(Path.GetDirectoryName(dll)) + ": " + string.Join(", ", names));
            Assert.Contains(names, n => n.Equals("AcCoreMgd", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(names, n => n.Equals("AeccDbMgd", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, n => n.ToLowerInvariant() is "acmgd" or "acwindows" or "adwindows" or "system.windows.forms" or "presentationframework" or "presentationcore" or "windowsbase" or "system.drawing" or "system.drawing.common");
        }
    }
}
