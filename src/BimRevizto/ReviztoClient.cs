using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace BimRevizto;

/// <summary>Revizto answered, but with an error. Code is Revizto's own result code.</summary>
public class ReviztoException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

public record Account(string Uuid, string Title, bool ApiAllowed);
public record Project(string Uuid, string Title);
public record PropertyStatus(string State, int Progress, int Revision, string? CompletedAt);

/// <summary>A search set or a search set folder, as Revizto lists them. ParentUuid is empty at the top level.</summary>
public record SearchNode(string Uuid, string Title, string ParentUuid, bool IsFolder, bool Shared);

/// <summary>The few read-only Revizto API calls this check needs (developer.revizto.com, v5).</summary>
public class ReviztoClient(HttpClient http, string baseUrl, Func<string?, CancellationToken, Task<string>> token)
{
    public const int ConditionNotSupported = -1703;
    const int TokenExpired = -206, TokenExpiredOld = -22;

    /// <summary>Waiting time before a retry; tests shorten it.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public async Task<List<Account>> Accounts(CancellationToken ct = default)
    {
        var data = await Call(HttpMethod.Get, "/v5/user/accounts", null, ct);
        return Items(data, "entities").Select(a => new Account(Text(a, "uuid"), Text(a, "title"),
            (a["options"] as JsonObject)?["isApiAccessAllowed"]?.GetValue<bool>() ?? true)).ToList();
    }

    public async Task<List<Project>> Projects(string account, CancellationToken ct = default)
    {
        var all = new List<Project>();
        for (int page = 0; ; page++)
        {
            var data = await Call(HttpMethod.Get, $"/v5/accounts/{Uri.EscapeDataString(account)}/projects?limit=100&sorting=name%2B&page={page}", null, ct);
            var items = Items(data, "data");
            all.AddRange(items.Select(p => new Project(Text(p, "uuid"), Text(p, "title"))));
            if (items.Count == 0 || page + 1 >= (data["pages"]?.GetValue<int>() ?? 0)) return all;
        }
    }

    public async Task<List<SearchNode>> SearchSets(string project, CancellationToken ct = default)
    {
        var all = new List<SearchNode>();
        string? cursor = null;
        do
        {
            var data = await Call(HttpMethod.Get, $"/v5/project/{Uri.EscapeDataString(project)}/search-sets?limit=200"
                + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), null, ct);
            all.AddRange(Items(data, "entities").Select(n => new SearchNode(Text(n, "uuid"), Text(n, "title"), Text(n, "parentUuid"),
                n["nodeRole"]?.GetValue<int>() == 2, n["visibility"]?.GetValue<int>() == 1)));
            cursor = Next(data, cursor);
        } while (cursor is not null);
        return all;
    }

    public async Task<PropertyStatus> ObjectStatus(string project, CancellationToken ct = default)
    {
        var d = await Call(HttpMethod.Get, $"/v5/project/{Uri.EscapeDataString(project)}/object-properties/import-status", null, ct);
        return new PropertyStatus(Text(d, "objectTreeStatus"), d["objectTreeProgress"]?.GetValue<int>() ?? 0,
            d["revision"]?.GetValue<int>() ?? 0, d["completedAt"]?.GetValue<string>());
    }

    /// <summary>True when the project gives this user any model element at all.</summary>
    public Task<bool> HasElements(string project, CancellationToken ct = default) => AnyObject(project, null, ct);

    /// <summary>True when the search set finds at least one object. One object is enough, so only one is asked for.</summary>
    public Task<bool> FindsObjects(string project, string searchSet, CancellationToken ct = default) => AnyObject(project, searchSet, ct);

    async Task<bool> AnyObject(string project, string? searchSet, CancellationToken ct)
    {
        string? cursor = null;
        do
        {
            var body = new JsonObject
            {
                ["limit"] = 1,
                ["cursor"] = cursor,
                ["propertyFilters"] = new JsonArray(new JsonObject { ["category"] = "Revizto", ["name"] = "Revizto Name" }),
                // Without a search set this asks "is there any real element?", so grouping nodes must not count.
                ["elementsOnly"] = searchSet is null,
            };
            if (searchSet is not null) body["nodeFilters"] = new JsonObject { ["node"] = "search_set", ["uuid"] = searchSet };
            var data = await Call(HttpMethod.Post, $"/v5/project/{Uri.EscapeDataString(project)}/object-properties/get-tree", body, ct);
            if (Items(data, "items").Count > 0) return true;
            cursor = Next(data, cursor);   // an empty page with more to come is not yet an empty search set
        } while (cursor is not null);
        return false;
    }

    async Task<JsonObject> Call(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        bool renewed = false;
        for (int attempt = 1; ; attempt++)
        {
            HttpResponseMessage res;
            var access = await token(null, ct);
            try
            {
                using var req = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + path);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                res = await http.SendAsync(req, ct);
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
            {
                if (attempt >= 4) throw new ReviztoException(0, "Revizto could not be reached: " + ex.Message);
                await Task.Delay(RetryDelay * attempt, ct);
                continue;
            }
            using (res)
            {
                if ((res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500) && attempt < 4)
                {
                    await Task.Delay(RetryDelay * attempt, ct);
                    continue;
                }
                var text = await res.Content.ReadAsStringAsync(ct);
                JsonObject? json = null;
                try { json = JsonNode.Parse(text) as JsonObject; } catch (System.Text.Json.JsonException) { }
                // Revizto reports errors with HTTP 200 and a negative "result", so both must be checked.
                int? result = json?["result"] is JsonValue v && v.TryGetValue<int>(out var r) ? r : null;
                if ((result is TokenExpired or TokenExpiredOld || res.StatusCode == HttpStatusCode.Unauthorized) && !renewed)
                {
                    renewed = true;
                    await token(access, ct);
                    continue;
                }
                if (res.IsSuccessStatusCode && result == 0 && json!["data"] is JsonObject data) return data;
                throw new ReviztoException(result ?? 0, Explain(result, (json?["message"] as JsonValue)?.ToString(), (int)res.StatusCode));
            }
        }
    }

    static string Explain(int? code, string? message, int http) => code switch
    {
        ConditionNotSupported => "This search set has a condition that the Revizto API cannot run.",
        -10 => "Revizto no longer has this item. It may have been deleted.",
        -12 => "Revizto cannot find this project.",
        -20 => "Revizto refused access: " + (message ?? "not enough rights") + ".",
        -25 => "The company account requires two-factor sign-in. Turn it on for your Revizto user, then sign in again.",
        -55 => "The Revizto licence is suspended because one of its limits has been exceeded.",
        -204 => "API access is switched off for this Revizto account. An account owner or admin can switch it on.",
        -205 => "This account is in a different Revizto region. Change the region in the connection settings.",
        -21 or -31 or TokenExpired or TokenExpiredOld => "The Revizto sign-in has expired. Please sign in again.",
        -2011 => "A Revizto option this check needs is switched off for this licence.",
        null or 0 => $"Revizto gave an answer this tool could not read (HTTP {http}).",
        _ => $"Revizto error {code}: {message}",
    };

    // A missing list must be an error: read as "no objects" it would report a good search set as empty.
    static List<JsonObject> Items(JsonObject data, string name) => data[name] is JsonArray a
        ? a.OfType<JsonObject>().ToList()
        : throw new ReviztoException(0, $"Revizto gave an answer this tool could not read (no \"{name}\" list).");

    static string Text(JsonObject o, string name) => o[name]?.ToString() ?? "";

    static string? Next(JsonObject data, string? current)
    {
        var next = data["cursor"]?.ToString();
        if (string.IsNullOrEmpty(next)) return null;
        return next != current ? next : throw new ReviztoException(0, "Revizto repeated the same page of results.");
    }
}
