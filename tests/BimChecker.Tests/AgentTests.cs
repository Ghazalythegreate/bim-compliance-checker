using System.Text.Json;
using System.Text.Json.Nodes;
using BimAgent;
using BimAgent.Tools;
using BimChecker.Core.Engine;
using BimChecker.Core.Packages;
using Xunit;

namespace BimChecker.Tests;

public class PackageTests
{
    [Fact]
    public void A_package_keeps_model_data_pictures_and_rule_files()
    {
        var dir = Directory.CreateTempSubdirectory("pkg").FullName;
        var path = Path.Combine(dir, "test.bimpkg");
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "Storm.dwg", ReadBy = "Civil 3D 2025" };
        m.Document["LengthUnit"] = "Meters";
        m.Elements.Add(new SnapshotElement { Id = "51C", Kind = "Pipe", Name = "Pipe - (3)" });
        m.Add("invertJumps", "Drop of 0.2 m", "51C");
        var pkg = new ModelPackage { Model = m };
        pkg.Pictures["51C"] = [1, 2, 3];
        pkg.Pictures["a/b:c"] = [4];
        pkg.RuleFiles["client.rules.json"] = "{\"name\":\"x\"}";
        pkg.Manifest.RuleSet = "client.rules.json";
        pkg.Save(path);

        var back = ModelPackage.Load(path);
        Assert.Equal("Storm.dwg", back.Model.FileName);
        Assert.Equal("Meters", back.Model.Document["lengthunit"]);
        Assert.Single(back.Model.Elements);
        Assert.Equal([1, 2, 3], back.Pictures["51C"]);
        Assert.Equal([4], back.Pictures["a/b:c"]);
        Assert.Equal("{\"name\":\"x\"}", back.RuleFiles["client.rules.json"]);
        Assert.Equal(1, back.Manifest.ElementCount);
        Assert.Equal("Civil 3D 2025", back.Manifest.ReadBy);
    }

    [Fact]
    public void A_file_that_is_not_a_package_is_refused()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("pkg").FullName, "x.bimpkg");
        File.WriteAllText(path, "not a zip");
        Assert.ThrowsAny<Exception>(() => ModelPackage.Load(path));
    }
}

/// <summary>Runs the agent loop with a scripted brain in place of Claude.</summary>
public class AgentLoopTests
{
    private sealed class ScriptedBrain(Func<IReadOnlyList<Turn>, List<JsonObject>> next) : IBrain
    {
        public List<IReadOnlyList<Turn>> Calls { get; } = [];
        public Task<BrainReply> NextAsync(string system, IReadOnlyList<AgentTool> tools, IReadOnlyList<Turn> history, CancellationToken ct)
        {
            Calls.Add(history.ToList());
            var blocks = next(history).Select(b => Turn.Json(b)).ToList();
            var stop = blocks.Any(b => b.GetProperty("type").GetString() == "tool_use") ? "tool_use" : "end_turn";
            return Task.FromResult(new BrainReply(blocks, stop, 100, 10, 0, 0));
        }
    }

    private static JsonObject Tool(string name, JsonObject input, string id) => new() { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = input };
    private static JsonObject Text(string t) => new() { ["type"] = "text", ["text"] = t };

    private static (Workspace Ws, string Package) Setup()
    {
        var ws = new Workspace(Directory.CreateTempSubdirectory("agent").FullName);
        var m = new ModelSnapshot { Platform = "civil3D", FileName = "Storm.dwg" };
        foreach (var (id, name) in new[] { ("51A", "IF-PIP-Storm-CR68"), ("51B", "IF_PIP_Storm_CR68") })
        {
            var e = new SnapshotElement { Id = id, Kind = "Pipe", Category = "Pipe", Name = name };
            e.Props["Layer"] = "C-STRM-PIPE";
            m.Elements.Add(e);
        }
        var pkg = new ModelPackage { Model = m };
        pkg.Pictures["51B"] = [137, 80, 78, 71];
        pkg.Save(Path.Combine(ws.Packages, "storm.bimpkg"));
        File.WriteAllText(Path.Combine(ws.Rules, "demo.rules.json"), """
            { "name": "Demo", "rules": [
              { "id": "DEMO-1", "title": "Pipe names use hyphens", "status": "approved", "automation": "automated", "platform": "civil3D",
                "source": { "checklist": "Demo", "text": "Pipe names follow the pattern" },
                "check": { "type": "property_pattern", "target": { "kind": "Pipe" }, "property": "Name", "pattern": "^[A-Z]{2}-PIP-[A-Za-z]+-[A-Z0-9]+$" } } ] }
            """);
        return (ws, "storm.bimpkg");
    }

    private static async Task<List<UiEvent>> WaitIdle(AgentSession s)
    {
        for (int i = 0; i < 200 && (s.Busy || s.EventsAfter(0).All(e => e.Type != "busy")); i++) await Task.Delay(25);
        for (int i = 0; i < 200 && s.Busy; i++) await Task.Delay(25);
        return s.EventsAfter(0);
    }

    [Fact]
    public async Task The_agent_runs_checks_and_records_only_the_fixes_the_person_approves()
    {
        var (ws, pkg) = Setup();
        var brain = new ScriptedBrain(h =>
        {
            int results = h.Count(t => t.Role == "user" && t.Blocks.Any(b => b.GetProperty("type").GetString() == "tool_result"));
            return results switch
            {
                0 => [Text("Checking."), Tool("run_checks", new JsonObject { ["package"] = pkg, ["rule_set"] = "demo.rules.json", ["include_geometry"] = false }, "t1")],
                1 => [Tool("propose_fixes", new JsonObject
                {
                    ["package"] = pkg, ["title"] = "Rename 1 pipe", ["why"] = "Underscores",
                    ["fixes"] = new JsonArray(
                        new JsonObject { ["element_id"] = "51B", ["property"] = "Name", ["proposed"] = "IF-PIP-Storm-CR68" },
                        new JsonObject { ["element_id"] = "51A", ["property"] = "Name", ["proposed"] = "SHOULD-NOT-BE-SAVED" }),
                }, "t2")],
                _ => [Text("Done.")],
            };
        });
        var session = new AgentSession(ws, () => brain, ctx => [new RunChecksTool(), new ProposeFixesTool()]);
        Assert.True(session.Send("QC it"));

        // Wait for the approval card, then approve only the first fix.
        UiEvent? card = null;
        for (int i = 0; i < 200 && card is null; i++) { await Task.Delay(25); card = session.EventsAfter(0).FirstOrDefault(e => e.Type == "approval"); }
        Assert.NotNull(card);
        Assert.Contains("/api/picture", card!.Data["items"]![0]!["picture"]!.GetValue<string>());
        Assert.True(session.Answer(card.Data["id"]!.GetValue<string>(), new() { ["f0"] = new ApprovalAnswer(true, null) }));

        var events = await WaitIdle(session);
        Assert.Contains(events, e => e.Type == "assistant" && e.Data["text"]!.GetValue<string>() == "Done.");
        Assert.DoesNotContain(events, e => e.Type == "error");

        // The check result went back to the brain from the engine.
        var runResult = brain.Calls[1].Last().Blocks[0];
        var text = runResult.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains("\"id\":\"DEMO-1\"", text);
        Assert.Contains("\"status\":\"Fail\"", text);

        var fixes = File.ReadAllText(Path.Combine(ws.Outputs, "Storm - approved fixes.json"));
        Assert.Contains("IF-PIP-Storm-CR68", fixes);
        Assert.DoesNotContain("SHOULD-NOT-BE-SAVED", fixes);
    }

    [Fact]
    public async Task A_tool_error_goes_back_to_the_brain_instead_of_stopping_the_chat()
    {
        var (ws, _) = Setup();
        var brain = new ScriptedBrain(h => h.Count == 1
            ? [Tool("run_checks", new JsonObject { ["package"] = "no-such-file" }, "t1")]
            : [Text("That file isn't there.")]);
        var session = new AgentSession(ws, () => brain, ctx => [new RunChecksTool()]);
        session.Send("QC it");
        var events = await WaitIdle(session);
        var result = brain.Calls[1].Last().Blocks[0];
        Assert.True(result.GetProperty("is_error").GetBoolean());
        Assert.Contains("storm.bimpkg", result.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Contains(events, e => e.Type == "activity_done" && e.Data["ok"]!.GetValue<bool>() == false);
    }

    [Fact]
    public async Task Without_an_API_key_the_person_is_told_where_to_add_it()
    {
        var (ws, _) = Setup();
        var session = new AgentSession(ws, () => null, ctx => []);
        session.Send("hello");
        var events = await WaitIdle(session);
        Assert.Contains(events, e => e.Type == "error" && e.Data["text"]!.GetValue<string>().Contains("Settings"));
    }

    [Fact]
    public void The_comment_sheet_has_one_row_per_issue_with_its_cause()
    {
        var (ws, pkgName) = Setup();
        var session = new AgentSession(ws, () => null, ctx => []);
        var (path, pkg) = session.Context.Package(pkgName);
        var rules = BimChecker.Core.Rules.RuleSetLoader.Load(Path.Combine(ws.Rules, "demo.rules.json"));
        var report = new CheckRunner(rules, new BimChecker.Core.Profiles.ProjectProfile(new JsonObject())).Run(pkg.Model);
        var run = new CheckRun(path, "demo.rules.json", null, report);
        var xlsx = Path.Combine(ws.Outputs, "c.xlsx");
        var rows = QcReport.CommentSheet(xlsx, "t", "s", [new Cause("Underscores", "e", "High", ["DEMO-1"], ["51B"], "Rename")], [], run, pkg);
        Assert.Equal(1, rows);
        using var wb = new ClosedXML.Excel.XLWorkbook(xlsx);
        var ws1 = wb.Worksheet("Comments");
        Assert.Equal("51B", ws1.Cell(2, 7).GetString());
        Assert.Equal("C1: Underscores", ws1.Cell(2, 6).GetString());
        Assert.Equal("High", ws1.Cell(2, 5).GetString());
        var html = QcReport.Html("t", "s", [new Cause("Underscores", "e", "High", ["DEMO-1"], ["51B"], "Rename")], [], [], run, pkg);
        Assert.Contains("Causes found", html);
        Assert.Contains("data:image/png;base64,", html);
    }
}
