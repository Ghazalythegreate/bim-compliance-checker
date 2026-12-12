using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using BimAgent;
using BimAgent.Tools;
using BimChecker.Core.Packages;

// BIM Agent: runs on your own computer and opens in the browser at http://localhost:5055.
// It listens on this computer only. Claude is reached over the internet with your API key.

var ws = new Workspace(args.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault());
SeedFromInstallFolder(ws);
int port = int.TryParse(args.SkipWhile(a => a != "--port").Skip(1).FirstOrDefault(), out var p) ? p : 5055;
bool openBrowser = !args.Contains("--no-browser");

var session = new AgentSession(ws,
    () => ws.ApiKey is { Length: > 0 } key ? new ClaudeBrain(key, ws.LoadSettings().Model) : null,
    AllTools);
session.Context.Client = () => ws.ApiKey is { Length: > 0 } key ? Clients.Make(key) : null;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024L * 1024 * 1024);
var app = builder.Build();

// Only pages served from this computer may call the app (protects against other web sites talking to it).
app.Use(async (ctx, next) =>
{
    var host = ctx.Request.Host.Host;
    if (host is not ("127.0.0.1" or "localhost")) { ctx.Response.StatusCode = 403; return; }
    if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Headers.Origin.ToString() is { Length: > 0 } origin
        && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Host is "127.0.0.1" or "localhost"))
    { ctx.Response.StatusCode = 403; return; }
    await next();
});

app.MapGet("/", () => Results.Content(Resource("index.html"), "text/html; charset=utf-8"));

app.MapGet("/api/state", () => Results.Json(new
{
    hasKey = ws.ApiKey is { Length: > 0 },
    keyHint = ws.ApiKey is { Length: > 8 } k ? k[..7] + "..." + k[^4..] : null,
    model = ws.LoadSettings().Model ?? ClaudeBrain.DefaultModel,
    folder = ws.Root,
    busy = session.Busy,
    usage = session.Usage(),
    version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),
}));

app.MapGet("/api/events", (int after, int? wait) =>
{
    var events = session.EventsAfter(after, Math.Clamp(wait ?? 0, 0, 20000));
    return Results.Json(events.Select(e => new { seq = e.Seq, type = e.Type, data = e.Data, at = e.At.ToString("HH:mm") }));
});

app.MapPost("/api/send", async (HttpRequest req) =>
{
    var body = await JsonNode.ParseAsync(req.Body);
    var text = body?["text"]?.GetValue<string>()?.Trim();
    if (string.IsNullOrEmpty(text)) return Results.BadRequest();
    return session.Send(text) ? Results.Ok() : Results.Conflict(new { message = "Still working on the last message." });
});

app.MapPost("/api/stop", () => { session.Stop(); return Results.Ok(); });
app.MapPost("/api/reset", () => { session.Reset(); return Results.Ok(); });

app.MapPost("/api/approve", async (HttpRequest req) =>
{
    var body = await JsonNode.ParseAsync(req.Body);
    var id = body?["id"]?.GetValue<string>() ?? "";
    var answers = new Dictionary<string, ApprovalAnswer>();
    if (body?["answers"] is JsonObject a)
        foreach (var kv in a)
            answers[kv.Key] = new ApprovalAnswer(kv.Value?["approved"]?.GetValue<bool>() ?? false, kv.Value?["note"]?.GetValue<string>() is { Length: > 0 } n ? n : null);
    return session.Answer(id, answers) ? Results.Ok() : Results.NotFound();
});

app.MapGet("/api/files", () => Results.Json(Enum.GetValues<Workspace.Area>().ToDictionary(
    a => a.ToString().ToLowerInvariant(),
    a => ws.List(a).Select(f => new { name = f.Name, path = f.RelativePath, kb = Math.Max(1, f.Size / 1024), modified = f.Modified.ToString("yyyy-MM-dd HH:mm") }))));

app.MapPost("/api/upload", async (HttpRequest req) =>
{
    if (!req.HasFormContentType) return Results.BadRequest();
    var form = await req.ReadFormAsync();
    var saved = new List<object>();
    foreach (var file in form.Files)
    {
        var name = Workspace.Safe(Path.GetFileName(file.FileName));
        var area = ws.AreaFor(name);
        var dest = Path.Combine(ws.Folder(area), name);
        await using (var s = File.Create(dest)) await file.CopyToAsync(s);
        if (area == Workspace.Area.Packages)
        {
            try { ModelPackage.Load(dest); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
            {
                File.Delete(dest);
                return Results.BadRequest(new { message = $"{name} is not a model package: {ex.Message}" });
            }
        }
        saved.Add(new { name, area = area.ToString().ToLowerInvariant() });
    }
    return Results.Json(saved);
});

app.MapGet("/api/file", (string path, bool? download) =>
{
    var full = Path.GetFullPath(Path.Combine(ws.Root, path));
    if (!full.StartsWith(Path.GetFullPath(ws.Root), StringComparison.Ordinal) || !File.Exists(full)) return Results.NotFound();
    var ext = Path.GetExtension(full).ToLowerInvariant();
    var type = ext switch
    {
        ".html" => "text/html; charset=utf-8",
        ".png" => "image/png",
        ".json" => "application/json",
        ".md" => "text/plain; charset=utf-8",
        ".pdf" => "application/pdf",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => "application/octet-stream",
    };
    var inline = download != true && ext is ".html" or ".png" or ".pdf" or ".md";
    return Results.File(full, type, inline ? null : Path.GetFileName(full));
});

app.MapGet("/api/picture", (string package, string id) =>
{
    try
    {
        var (_, pkg) = session.Context.Package(Path.GetFileName(package));
        return pkg.Pictures.TryGetValue(id, out var png) ? Results.File(png, "image/png") : Results.NotFound();
    }
    catch (AgentToolException) { return Results.NotFound(); }
});

app.MapPost("/api/settings", async (HttpRequest req) =>
{
    var body = await JsonNode.ParseAsync(req.Body);
    var s = ws.LoadSettings();
    if (body?["apiKey"]?.GetValue<string>() is { } key) s.ApiKey = key.Trim().Length == 0 ? null : key.Trim();
    if (body?["model"]?.GetValue<string>() is { } model) s.Model = model.Trim().Length == 0 ? null : model.Trim();
    ws.SaveSettings(s);
    return Results.Ok();
});

app.MapPost("/api/open-folder", (string? area) =>
{
    var folder = area is null ? ws.Root : ws.Folder(Enum.Parse<Workspace.Area>(area, ignoreCase: true));
    OpenInSystem(folder);
    return Results.Ok();
});

var url = $"http://127.0.0.1:{port}/";
app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"BIM Agent is running at {url}");
    Console.WriteLine($"Your files are in {ws.Root}");
    Console.WriteLine("Keep this window open while you use the BIM Agent. Close it to stop.");
    if (openBrowser) OpenInSystem(url);
});

try { app.Run(); }
catch (IOException ex) when (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase) || ex.InnerException is System.Net.Sockets.SocketException)
{
    Console.WriteLine($"The BIM Agent seems to be running already. Opening {url}");
    OpenInSystem(url);
}
return;

static List<AgentTool> AllTools(AgentContext ctx) =>
[
    new ListFilesTool(), new OpenPackageTool(), new RunChecksTool(), new GetFindingsTool(), new SearchElementsTool(),
    new InspectElementTool(), new ViewPicturesTool(), new ComparePackagesTool(), new ProposeFixesTool(), new WriteQcReportTool(),
    new ReadChecklistTool(), new ApproveRulesTool(), new ReadStandardsTool(), new ApproveValuesTool(),
];

static string Resource(string name)
{
    var asm = Assembly.GetExecutingAssembly();
    var res = asm.GetManifestResourceNames().Single(n => n.EndsWith(name, StringComparison.Ordinal));
    using var r = new StreamReader(asm.GetManifestResourceStream(res)!);
    return r.ReadToEnd();
}

static void OpenInSystem(string target)
{
    try
    {
        if (OperatingSystem.IsMacOS()) Process.Start("open", $"\"{target}\"");
        else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        else Process.Start("xdg-open", target);
    }
    catch (Exception) { /* no desktop: the address is printed in the window */ }
}

// Rule sets, profiles and sample packages shipped next to the program are copied into the BIM Agent folder
// the first time (existing files are never overwritten).
static void SeedFromInstallFolder(Workspace ws)
{
    // The program sits in a subfolder (mac-apple-silicon, mac-intel, windows); Rules and Samples are beside that folder.
    var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    foreach (var (sub, area) in new[] { ("Rules", Workspace.Area.Rules), ("Samples", Workspace.Area.Packages) })
    {
        var src = new[] { Path.Combine(baseDir, sub), Path.Combine(Path.GetDirectoryName(baseDir) ?? baseDir, sub) }.FirstOrDefault(Directory.Exists);
        if (src is null) continue;
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(ws.Folder(area), Path.GetRelativePath(src, f));
            if (File.Exists(dest)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
    }
}
