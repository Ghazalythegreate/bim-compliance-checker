using System.Net;
using System.Text.Json.Nodes;
using BimRevizto;
using Xunit;

namespace BimRevizto.Tests;

/// <summary>A made-up Revizto that answers in the shapes shown on developer.revizto.com.</summary>
class FakeRevizto : HttpMessageHandler
{
    public string State = "SUCCESS";
    public bool ObjectsVisible = true;
    public int RevisionAfterFirstRead = 4;
    public int Failures429;
    public bool ExpireFirstToken;
    public int Renewals;
    public List<string> Bodies = [];
    int _statusReads;

    // Clash (folder) > Pipes (folder) > "Storm" finds, "Old sewer" empty, "Paged" finds on page 2
    //                > "Odd" cannot be run; "Loose" is at the top level and empty
    static readonly (string Id, string Title, string Parent, int Role)[] Nodes =
    [
        ("f1", "Clash", "", 2), ("f2", "Pipes", "f1", 2), ("f3", "Other", "", 2),
        ("s1", "Storm", "f2", 1), ("s2", "Old sewer", "f2", 1), ("s3", "Odd", "f1", 1), ("s4", "Paged", "f2", 1), ("s5", "Loose", "", 1),
    ];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        await Task.Yield();
        if (Interlocked.Decrement(ref Failures429) >= 0) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (ExpireFirstToken && req.Headers.Authorization!.Parameter == "old") return Reply(-206, null);
        var path = req.RequestUri!.PathAndQuery;
        if (path.Contains("import-status"))
            return Reply(0, new JsonObject { ["objectTreeStatus"] = State, ["objectTreeProgress"] = 40, ["revision"] = _statusReads++ == 0 ? 4 : RevisionAfterFirstRead, ["startedAt"] = "2026-12-23T08:00:00+00:00", ["completedAt"] = null });
        if (path.Contains("/search-sets"))
        {
            bool second = path.Contains("cursor=Mg%3D%3D");
            var page = second ? Nodes.Skip(4) : Nodes.Take(4);
            return Reply(0, new JsonObject
            {
                ["entities"] = new JsonArray(page.Select(n => (JsonNode)new JsonObject { ["uuid"] = n.Id, ["title"] = n.Title, ["parentUuid"] = n.Parent, ["nodeRole"] = n.Role, ["visibility"] = 1 }).ToArray()),
                ["cursor"] = second ? null : "Mg==",
            });
        }
        var text = await req.Content!.ReadAsStringAsync(ct);
        lock (Bodies) Bodies.Add(text);
        var body = JsonNode.Parse(text)!;
        var set = body["nodeFilters"]?["uuid"]?.ToString();
        if (set == "s3") return Reply(-1703, null);
        bool any = set switch { null => ObjectsVisible, "s1" => true, "s4" => body["cursor"] is not null, _ => false };
        return Reply(0, new JsonObject
        {
            ["items"] = any ? new JsonArray(new JsonObject { ["objectReviztoId"] = 5976508160119129000 }) : new JsonArray(),
            ["cursor"] = set == "s4" && !any ? "next" : null,
        });
    }

    static HttpResponseMessage Reply(int result, JsonObject? data) =>
        new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["result"] = result, ["data"] = data, ["message"] = "m" }.ToJsonString()) };

    public ReviztoClient Client()
    {
        var current = "old";
        return new(new HttpClient(this), "https://revizto.test", (rejected, _) => { if (rejected is not null) { current = "new"; Renewals++; } return Task.FromResult(current); }) { RetryDelay = TimeSpan.Zero };
    }
}

public class SearchSetCheckTests
{
    static readonly Project Project = new("p1", "Demo");

    [Fact]
    public async Task Reports_empty_sets_in_the_folder_and_its_subfolders_only()
    {
        var r = await SearchSetCheck.Run(new FakeRevizto().Client(), Project, "f1");
        Assert.Equal(["Old sewer"], r.Sets.Where(s => s.Result == SetResult.Empty).Select(s => s.Name));
        Assert.Equal("Clash / Pipes", r.Sets[0].Folder);
        Assert.Equal(["Paged", "Storm"], r.Sets.Where(s => s.Result == SetResult.FindsObjects).Select(s => s.Name));
        Assert.DoesNotContain(r.Sets, s => s.Name == "Loose");
        Assert.Equal(5, r.ProjectVersion);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task A_set_Revizto_cannot_run_is_not_checked_and_never_empty()
    {
        var r = await SearchSetCheck.Run(new FakeRevizto().Client(), Project, null);
        var odd = Assert.Single(r.Sets, s => s.Result == SetResult.NotChecked);
        Assert.Equal("Odd", odd.Name);
        Assert.Contains("condition", odd.Note);
        Assert.Equal(["Loose", "Old sewer"], r.Sets.Where(s => s.Result == SetResult.Empty).Select(s => s.Name));
    }

    [Fact]
    public async Task Stops_when_the_project_hides_its_objects()
    {
        var ex = await Assert.ThrowsAsync<CheckStoppedException>(() => SearchSetCheck.Run(new FakeRevizto { ObjectsVisible = false }.Client(), Project, null));
        Assert.Contains("Extended API access", ex.Message);
    }

    [Theory, InlineData("UPDATING"), InlineData("NOT_STARTED"), InlineData("INTERRUPTED_NEW_REVISION"), InlineData("")]
    public Task Stops_while_Revizto_is_still_preparing_the_objects(string state) =>
        Assert.ThrowsAsync<CheckStoppedException>(() => SearchSetCheck.Run(new FakeRevizto { State = state }.Client(), Project, null));

    [Theory, InlineData("NOT_STARTED", "sync a new version"), InlineData("", "sync a new version"), InlineData("UPDATING", "40% done")]
    public async Task Says_whether_to_wait_or_to_sync(string state, string expected)
    {
        var ex = await Assert.ThrowsAsync<CheckStoppedException>(() => SearchSetCheck.Run(new FakeRevizto { State = state }.Client(), Project, null));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task Warns_when_the_project_is_synced_during_the_check()
    {
        var r = await SearchSetCheck.Run(new FakeRevizto { RevisionAfterFirstRead = 5 }.Client(), Project, null);
        Assert.Single(r.Warnings);
    }

    [Fact]
    public async Task Retries_when_Revizto_is_busy_and_renews_an_expired_sign_in()
    {
        var fake = new FakeRevizto { Failures429 = 2, ExpireFirstToken = true };
        var r = await SearchSetCheck.Run(fake.Client(), Project, "f2");
        Assert.Equal(3, r.Sets.Count);
        Assert.Equal(1, fake.Renewals);
    }

    [Fact]
    public async Task Stops_when_the_folder_is_gone() =>
        await Assert.ThrowsAsync<CheckStoppedException>(() => SearchSetCheck.Run(new FakeRevizto().Client(), Project, "gone"));

    [Fact]
    public async Task An_unreadable_answer_is_an_error_not_an_empty_set()
    {
        var client = new ReviztoClient(new HttpClient(new Fixed("{\"result\":0,\"data\":{}}")), "https://revizto.test", (_, _) => Task.FromResult("t")) { RetryDelay = TimeSpan.Zero };
        await Assert.ThrowsAsync<ReviztoException>(() => client.FindsObjects("p", "s"));
    }

    class Fixed(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
    }

    [Fact]
    public void Report_files_keep_odd_names_harmless()
    {
        var r = new SearchSetReport { Project = "A<b>", Sets = [new("1", "=SUM(1)", "F \"x\"", SetResult.Empty, "n"), new("2", "<script>", "", SetResult.Empty, "")] };
        Assert.Contains("\"'=SUM(1)\",\"F \"\"x\"\"\"", ReportFiles.Csv(r));
        Assert.DoesNotContain("<script>", ReportFiles.Html(r));
        Assert.Contains("\"result\": \"empty\"", ReportFiles.Json(r));
    }
}
