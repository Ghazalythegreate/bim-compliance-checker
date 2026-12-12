using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Packages;

namespace BimAgent;

/// <summary>Something to show in the chat window.</summary>
public sealed record UiEvent(int Seq, string Type, JsonObject Data, DateTime At);

/// <summary>One approval card: the person approves or rejects each item; the tool waits for the answer.</summary>
public sealed class ApprovalRequest
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Intro { get; init; }
    public required List<ApprovalItem> Items { get; init; }
    public TaskCompletionSource<Dictionary<string, ApprovalAnswer>> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record ApprovalItem(string Id, string Label, string? Detail = null, string? Current = null, string? Proposed = null, string? Picture = null);
public sealed record ApprovalAnswer(bool Approved, string? Note);

/// <summary>What tools share: the workspace, opened packages, the last check of each, and the way to ask the person.</summary>
public sealed class AgentContext(Workspace workspace, AgentSession session)
{
    public Workspace Workspace { get; } = workspace;
    public AgentSession Session { get; } = session;
    /// <summary>A Claude client for tools that make their own call (reading a checklist or a standards document); null without an API key.</summary>
    public Func<Anthropic.AnthropicClient?> Client { get; set; } = () => null;

    private readonly Dictionary<string, (DateTime Stamp, ModelPackage Package)> _packages = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Last check per package path, with the rule set and profile it used.</summary>
    public Dictionary<string, CheckRun> Checks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public (string Path, ModelPackage Package) Package(string name)
    {
        var path = Workspace.Resolve(Workspace.Area.Packages, name);
        var stamp = File.GetLastWriteTimeUtc(path);
        if (!_packages.TryGetValue(path, out var cached) || cached.Stamp != stamp)
        {
            try { cached = (stamp, ModelPackage.Load(path)); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
            { throw new AgentToolException($"Could not open {Path.GetFileName(path)}: {ex.Message}"); }
            _packages[path] = cached;
        }
        return (path, cached.Package);
    }

    public CheckRun LastCheck(string packageName)
    {
        var (path, _) = Package(packageName);
        return Checks.TryGetValue(path, out var run) ? run : throw new AgentToolException($"No check has been run on {Path.GetFileName(path)} yet. Use run_checks first.");
    }

    public string PictureUrl(string packagePath, string elementId) =>
        $"/api/picture?package={Uri.EscapeDataString(Workspace.RelativeToRoot(packagePath))}&id={Uri.EscapeDataString(elementId)}";
}

public sealed record CheckRun(string PackagePath, string RuleSetPath, string? ProfilePath, CheckReport Report);

/// <summary>
/// The conversation and the agent loop: send the history to the brain, run the tools it asks for, repeat until it answers.
/// Tools that change anything wait on an approval card. Every turn is written to the Log folder.
/// </summary>
public sealed class AgentSession
{
    private readonly Workspace _ws;
    private readonly Func<IBrain?> _brain;
    private readonly List<AgentTool> _tools;
    private readonly List<Turn> _history = [];
    private readonly List<UiEvent> _events = [];
    private readonly ConcurrentDictionary<string, ApprovalRequest> _approvals = new();
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly object _eventLock = new();
    private string _logPath;
    private CancellationTokenSource? _cts;
    private int _seq;

    public AgentContext Context { get; }
    public bool Busy { get; private set; }
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }
    public long CacheReadTokens { get; private set; }
    public long CacheWriteTokens { get; private set; }
    /// <summary>Most tool rounds in one answer, so a confused loop can't run up costs.</summary>
    public int MaxRounds { get; set; } = 40;

    public AgentSession(Workspace ws, Func<IBrain?> brain, Func<AgentContext, List<AgentTool>> tools)
    {
        _ws = ws;
        _brain = brain;
        Context = new AgentContext(ws, this);
        _tools = tools(Context);
        _logPath = Path.Combine(ws.Log, $"conversation {DateTime.Now:yyyy-MM-dd HHmmss}.md");
    }

    public IReadOnlyList<AgentTool> Tools => _tools;

    // ---------------- events ----------------

    public UiEvent Emit(string type, JsonObject data)
    {
        lock (_eventLock)
        {
            var e = new UiEvent(++_seq, type, data, DateTime.Now);
            _events.Add(e);
            Monitor.PulseAll(_eventLock);
            return e;
        }
    }

    public List<UiEvent> EventsAfter(int seq, int waitMs = 0)
    {
        lock (_eventLock)
        {
            if (waitMs > 0 && (_events.Count == 0 || _events[^1].Seq <= seq)) Monitor.Wait(_eventLock, waitMs);
            return _events.Where(e => e.Seq > seq).ToList();
        }
    }

    // ---------------- approvals ----------------

    /// <summary>Shows an approval card and waits for the person. Rejected or unanswered items are never applied.</summary>
    public async Task<Dictionary<string, ApprovalAnswer>> AskApprovalAsync(string title, string? intro, List<ApprovalItem> items, CancellationToken ct)
    {
        var req = new ApprovalRequest { Id = "ap" + Guid.NewGuid().ToString("N")[..10], Title = title, Intro = intro, Items = items };
        _approvals[req.Id] = req;
        Emit("approval", new JsonObject
        {
            ["id"] = req.Id,
            ["title"] = title,
            ["intro"] = intro,
            ["items"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject
            {
                ["id"] = i.Id, ["label"] = i.Label, ["detail"] = i.Detail, ["current"] = i.Current, ["proposed"] = i.Proposed, ["picture"] = i.Picture,
            }).ToArray()),
        });
        Log($"**Approval requested:** {title}\n" + string.Join("\n", items.Select(i => $"- {i.Label}: {i.Current} -> {i.Proposed}")));
        using var reg = ct.Register(() => req.Answer.TrySetCanceled());
        try
        {
            var answer = await req.Answer.Task;
            Log("**Approval answered:** " + string.Join(", ", answer.Select(a => $"{a.Key}={(a.Value.Approved ? "approved" : "rejected")}{(a.Value.Note is null ? "" : $" ({a.Value.Note})")}")));
            return answer;
        }
        finally { _approvals.TryRemove(req.Id, out _); }
    }

    public bool Answer(string approvalId, Dictionary<string, ApprovalAnswer> answers)
    {
        if (!_approvals.TryGetValue(approvalId, out var req)) return false;
        // Anything the person didn't tick counts as rejected.
        var full = req.Items.ToDictionary(i => i.Id, i => answers.TryGetValue(i.Id, out var a) ? a : new ApprovalAnswer(false, null));
        Emit("approval_answered", new JsonObject
        {
            ["id"] = approvalId,
            ["approved"] = full.Count(a => a.Value.Approved),
            ["rejected"] = full.Count(a => !a.Value.Approved),
            ["answers"] = new JsonObject(full.Select(a => KeyValuePair.Create(a.Key, (JsonNode?)a.Value.Approved))),
        });
        return req.Answer.TrySetResult(full);
    }

    // ---------------- the loop ----------------

    public void Stop() => _cts?.Cancel();

    /// <summary>Starts an answer to the person's message in the background. Returns false when the agent is still busy.</summary>
    public bool Send(string text)
    {
        if (!_turnLock.Wait(0)) return false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Busy = true;
        Emit("user", new JsonObject { ["text"] = text });
        Emit("busy", new JsonObject { ["busy"] = true });
        Log($"## You ({DateTime.Now:HH:mm})\n{text}");
        _ = Task.Run(async () =>
        {
            try { await RunAsync(text, ct); }
            catch (OperationCanceledException) { Emit("notice", new JsonObject { ["text"] = "Stopped." }); }
            catch (Exception ex)
            {
                Emit("error", new JsonObject { ["text"] = Explain(ex) });
                Log("**Error:** " + ex);
            }
            finally
            {
                Busy = false;
                Emit("busy", new JsonObject { ["busy"] = false });
                _turnLock.Release();
            }
        });
        return true;
    }

    private async Task RunAsync(string text, CancellationToken ct)
    {
        var brain = _brain() ?? throw new InvalidOperationException("NO_KEY");
        _history.Add(Turn.UserText(text));

        for (int round = 0; round < MaxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var reply = await brain.NextAsync(SystemPrompt.Text(_ws), _tools, _history, ct);
            InputTokens += reply.InputTokens; OutputTokens += reply.OutputTokens;
            CacheReadTokens += reply.CacheReadTokens; CacheWriteTokens += reply.CacheWriteTokens;
            Emit("usage", Usage());
            _history.Add(new Turn { Role = "assistant", Blocks = reply.Blocks });

            var toolUses = new List<JsonElement>();
            foreach (var b in reply.Blocks)
            {
                var type = b.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type == "text" && b.TryGetProperty("text", out var tx) && tx.GetString() is { Length: > 0 } said)
                {
                    Emit("assistant", new JsonObject { ["text"] = said });
                    Log($"## Agent\n{said}");
                }
                else if (type == "tool_use") toolUses.Add(b);
            }

            if (reply.StopReason == "refusal")
            {
                Emit("error", new JsonObject { ["text"] = "Claude declined this request. Try rephrasing it." });
                _history.RemoveRange(_history.Count - 2, 2);
                return;
            }
            if (toolUses.Count == 0)
            {
                if (reply.StopReason == "max_tokens") Emit("notice", new JsonObject { ["text"] = "The answer was cut short because it got very long. Ask me to continue." });
                return;
            }

            var results = new List<JsonElement>();
            foreach (var use in toolUses)
                results.Add(await RunToolAsync(use, ct));
            _history.Add(new Turn { Role = "user", Blocks = results });
        }
        Emit("notice", new JsonObject { ["text"] = $"I stopped after {MaxRounds} steps to keep the cost in check. Say \"continue\" if you want me to carry on." });
    }

    private async Task<JsonElement> RunToolAsync(JsonElement use, CancellationToken ct)
    {
        var id = use.GetProperty("id").GetString()!;
        var name = use.GetProperty("name").GetString()!;
        var input = use.TryGetProperty("input", out var inp) ? inp : default;
        var tool = _tools.FirstOrDefault(t => t.Name == name);

        ToolOutput output;
        var activityId = "act" + id;
        var label = tool?.Activity(input) ?? name;
        Emit("activity", new JsonObject { ["id"] = activityId, ["text"] = label });
        Log($"- *{label}*  `{name} {Truncate(input.ValueKind == JsonValueKind.Undefined ? "" : input.GetRawText(), 400)}`");
        try
        {
            output = tool is null ? ToolOutput.Error($"There is no tool called {name}.") : await tool.RunAsync(input, Context, ct);
        }
        catch (AgentToolException ex) { output = ToolOutput.Error(ex.Message); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            output = ToolOutput.Error($"The tool failed: {ex.Message}");
            Log($"**Tool error** {name}: {ex}");
        }
        Emit("activity_done", new JsonObject { ["id"] = activityId, ["ok"] = !output.IsError, ["text"] = output.IsError ? Truncate(output.Text, 300) : null });

        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = output.Text.Length == 0 ? "(done)" : output.Text } };
        foreach (var png in output.Pictures)
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(png) },
            });
        var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = content };
        if (output.IsError) block["is_error"] = true;
        return Turn.Json(block);
    }

    // ---------------- helpers ----------------

    /// <summary>Approximate cost so far, at Opus 5.5 prices ($4 / $20 per million tokens; cache reads $0.20, writes $5).</summary>
    public JsonObject Usage()
    {
        var dollars = (InputTokens * 4.0 + OutputTokens * 20.0 + CacheReadTokens * 0.20 + CacheWriteTokens * 5.0) / 1_000_000;
        return new JsonObject
        {
            ["input"] = InputTokens, ["output"] = OutputTokens, ["cacheRead"] = CacheReadTokens, ["cacheWrite"] = CacheWriteTokens,
            ["dollars"] = Math.Round(dollars, 2),
        };
    }

    private static string Explain(Exception ex)
    {
        if (ex is InvalidOperationException { Message: "NO_KEY" })
            return "I need a Claude API key before I can answer. Open Settings (top right) and paste it in.";
        var msg = ex.Message;
        if (msg.Contains("401") || msg.Contains("authentication", StringComparison.OrdinalIgnoreCase))
            return "Claude refused the API key. Check it in Settings.";
        if (msg.Contains("credit", StringComparison.OrdinalIgnoreCase) || msg.Contains("billing", StringComparison.OrdinalIgnoreCase))
            return "The Claude account has no credit left. Add credit at platform.claude.com, then try again.";
        if (ex is HttpRequestException || msg.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return "I couldn't reach Claude. Check the internet connection and try again.";
        return "Something went wrong: " + msg;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    private void Log(string text)
    {
        try { File.AppendAllText(_logPath, text + "\n\n", Encoding.UTF8); } catch (IOException) { }
    }

    /// <summary>Starts a new conversation (the old one stays in the Log folder).</summary>
    public void Reset()
    {
        if (Busy) return;
        _history.Clear();
        lock (_eventLock) _events.Clear();
        InputTokens = OutputTokens = CacheReadTokens = CacheWriteTokens = 0;
        _logPath = Path.Combine(_ws.Log, $"conversation {DateTime.Now:yyyy-MM-dd HHmmss}.md");
        Emit("reset", new JsonObject());
    }
}
