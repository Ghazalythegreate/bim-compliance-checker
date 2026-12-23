using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BimRevizto;

// Opens a page in the web browser and listens on this computer only. It reads from Revizto and never changes the project.
int port = int.TryParse(args.SkipWhile(a => a != "--port").Skip(1).FirstOrDefault(), out var p) ? p : 5066;
var url = $"http://127.0.0.1:{port}";
var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
var signIn = new SignIn(http);
ReviztoClient Client() => new(http, signIn.BaseUrl, signIn.Token);
var job = new Job();

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
builder.WebHost.UseUrls(url);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();

app.Use(async (ctx, next) =>
{
    // Other web sites must not be able to talk to this page.
    var origin = ctx.Request.Headers.Origin.ToString();
    if (ctx.Request.Host.Value != $"127.0.0.1:{port}" || (origin.Length > 0 && origin != url)) { ctx.Response.StatusCode = 403; return; }
    try { await next(); }
    catch (Exception ex) when (ex is ReviztoException or CheckStoppedException or HttpRequestException)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { message = ex.Message });
    }
});

app.MapGet("/", () => Results.Content(Page(), "text/html; charset=utf-8"));

app.MapGet("/api/state", () =>
{
    var c = Connection.Load();
    return Results.Json(new { regions = Regions.All, region = c.Region, clientId = c.ClientId, hasSecret = c.ClientSecret.Length > 0, ready = c.Complete, signedIn = signIn.SignedIn });
});

app.MapPost("/api/connection", async (HttpRequest req) =>
{
    var b = await JsonNode.ParseAsync(req.Body);
    var c = Connection.Load();
    c.Region = b?["region"]?.ToString() ?? "";
    c.ClientId = b?["clientId"]?.ToString().Trim() ?? "";
    if (b?["clientSecret"]?.ToString().Trim() is { Length: > 0 } secret) c.ClientSecret = secret;
    if (!c.Complete) return Results.BadRequest(new { message = "Fill in the region, client ID and client secret." });
    c.Save();
    signIn.SignOut();
    return Results.Ok();
});

app.MapGet("/signin", () => Connection.Load() is { Complete: true } c ? Results.Redirect(signIn.Start(c, url + "/callback")) : Results.Redirect("/"));
app.MapGet("/callback", async (string? code, string? state) =>
{
    try { await signIn.Finish(code, state); return Results.Redirect("/"); }
    catch (Exception ex) when (ex is ReviztoException or HttpRequestException)
    {
        return Results.Content($"<!DOCTYPE html><meta charset=\"utf-8\"><title>Sign-in failed</title><p>{WebUtility.HtmlEncode(ex.Message)}</p><p><a href=\"/\">Back</a></p>", "text/html; charset=utf-8");
    }
});

app.MapGet("/api/accounts", async (CancellationToken ct) => Results.Json(await Client().Accounts(ct)));
app.MapGet("/api/projects", async (string account, CancellationToken ct) => Results.Json(await Client().Projects(account, ct)));
app.MapGet("/api/folders", async (string project, CancellationToken ct) =>
{
    var nodes = await Client().SearchSets(project, ct);
    return Results.Json(new
    {
        total = nodes.Count(n => !n.IsFolder),
        folders = nodes.Where(n => n.IsFolder)
            .Select(f => new { uuid = f.Uuid, path = SearchSetCheck.PathOf(nodes, f.Uuid), sets = SearchSetCheck.Under(nodes, f.Uuid).Count, shared = f.Shared })
            .OrderBy(f => f.path, StringComparer.OrdinalIgnoreCase),
    });
});

app.MapPost("/api/run", async (HttpRequest req) =>
{
    var b = await JsonNode.ParseAsync(req.Body);
    var project = new Project(b?["project"]?.ToString() ?? "", b?["projectTitle"]?.ToString() ?? "");
    var folder = b?["folder"]?.ToString() is { Length: > 0 } f ? f : null;
    return job.Start((progress, ct) => SearchSetCheck.Run(Client(), project, folder, progress, ct))
        ? Results.Ok() : Results.Conflict(new { message = "A check is already running." });
});
app.MapPost("/api/stop", () => { job.Stop(); return Results.Ok(); });
app.MapGet("/api/run", () => Results.Json(new
{
    running = job.Running, done = job.Done, total = job.Total, error = job.Error,
    report = job.Report is { } r ? new
    {
        warnings = r.Warnings, total = r.Sets.Count, empty = r.Count(SetResult.Empty), notChecked = r.Count(SetResult.NotChecked), finds = r.Count(SetResult.FindsObjects),
        rows = r.Sets.Where(s => s.Result != SetResult.FindsObjects).Select(s => new { name = s.Name, folder = s.Folder, result = ReportFiles.Label(s.Result), note = s.Note }),
    } : null,
}));

app.MapGet("/report.{kind}", (string kind) =>
{
    if (job.Report is not { } r) return Results.NotFound();
    var name = $"Search set check {r.RunAt:yyyy-MM-dd HHmm}.{kind}";
    return kind switch
    {
        "html" => Results.File(Encoding.UTF8.GetBytes(ReportFiles.Html(r)), "text/html; charset=utf-8", name),
        "csv" => Results.File(Encoding.UTF8.GetBytes(ReportFiles.Csv(r)), "text/csv; charset=utf-8", name),
        "json" => Results.File(Encoding.UTF8.GetBytes(ReportFiles.Json(r)), "application/json", name),
        _ => Results.NotFound(),
    };
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"Revizto search set check is running at {url}/");
    Console.WriteLine("Keep this window open while you use it. Close it to stop.");
    if (!args.Contains("--no-browser")) Open(url + "/");
});
try { app.Run(); }
catch (IOException)
{
    Console.WriteLine($"It seems to be running already. Opening {url}/");
    Open(url + "/");
}

static string Page()
{
    using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("BimRevizto.wwwroot.index.html")!);
    return r.ReadToEnd();
}

static void Open(string target)
{
    try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
    catch (Exception) { /* no desktop: the address is printed in the window */ }
}

/// <summary>The one check that can run at a time, with its progress and last report.</summary>
class Job
{
    readonly object _lock = new();
    CancellationTokenSource? _cts;
    public bool Running { get; private set; }
    public int Done { get; private set; }
    public int Total { get; private set; }
    public string? Error { get; private set; }
    public SearchSetReport? Report { get; private set; }

    public bool Start(Func<Action<int, int>, CancellationToken, Task<SearchSetReport>> work)
    {
        lock (_lock)
        {
            if (Running) return false;
            (Running, Done, Total, Error, Report) = (true, 0, 0, null, null);
            _cts = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try { Report = await work((d, t) => { lock (_lock) { Done = Math.Max(Done, d); Total = t; } }, _cts.Token); }
            catch (OperationCanceledException) { Error = "Stopped. No report was made."; }
            catch (Exception ex) { Error = ex is ReviztoException or CheckStoppedException ? ex.Message : "Something went wrong: " + ex.Message; }
            finally { Running = false; }
        });
        return true;
    }

    public void Stop() { lock (_lock) if (Running) _cts?.Cancel(); }
}
