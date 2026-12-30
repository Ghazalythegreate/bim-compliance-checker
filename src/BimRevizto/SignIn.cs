using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BimRevizto;

/// <summary>What the Revizto account admin hands over after adding the app in the Developer portal.</summary>
public class Connection
{
    public string Region { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public bool Complete => Regions.All.ContainsKey(Region) && ClientId.Length > 0 && ClientSecret.Length > 0;

    static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".revizto-search-set-check", "connection.json");

    public static Connection Load()
    {
        try { return JsonSerializer.Deserialize<Connection>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var s = new StreamWriter(File, options);
        s.Write(JsonSerializer.Serialize(this));
    }
}

public static class Regions
{
    public static readonly Dictionary<string, string> All = new()
    {
        ["ksa"] = "Kingdom of Saudi Arabia", ["frankfurt"] = "UAE (hosted in Germany)", ["ireland"] = "Europe (Ireland)",
        ["london"] = "United Kingdom", ["zurich"] = "Switzerland", ["virginia"] = "North America (USA)", ["canada"] = "Canada",
        ["saopaulo"] = "South America (Brazil)", ["singapore"] = "Southeast Asia (Singapore)", ["sydney"] = "Australia",
        ["tokyo"] = "Japan", ["shanghai"] = "China",
    };

    public static string Url(string region) =>
        Environment.GetEnvironmentVariable("REVIZTO_API_URL") is { Length: > 0 } test ? test.TrimEnd('/') : $"https://api.{region}.revizto.com";
}

/// <summary>Revizto sign-in (OAuth with PKCE). The password is typed on Revizto's own page; tokens stay in memory only.</summary>
public class SignIn(HttpClient http)
{
    readonly SemaphoreSlim _gate = new(1, 1);
    string? _state, _verifier, _redirect, _access, _refresh;
    DateTime _expires;
    Connection _connection = new();

    public bool SignedIn => _refresh is not null;
    public string BaseUrl => Regions.Url(_connection.Region);

    public string Start(Connection connection, string redirect)
    {
        _access = _refresh = null;
        _connection = connection;
        _redirect = redirect;
        _state = Random();
        _verifier = Random();
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = connection.ClientId, ["redirect_uri"] = redirect, ["state"] = _state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier))), ["code_challenge_method"] = "S256",
        };
        return BaseUrl + "/v5/oauth2/authorize?" + string.Join("&", q.Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value)));
    }

    public async Task Finish(string? code, string? state)
    {
        if (string.IsNullOrEmpty(code) || _state is null || state != _state)
            throw new ReviztoException(0, "This sign-in link is out of date. Please press Sign in again.");
        _state = null;
        await Exchange(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = _redirect!, ["code_verifier"] = _verifier! }, default);
    }

    public void SignOut() => _access = _refresh = null;

    /// <summary>A valid access token. Revizto replaces the refresh token on each use, so only one renewal may run at a time.
    /// Pass the token Revizto just rejected to get a new one.</summary>
    public async Task<string> Token(string? rejected, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_access is null || DateTime.UtcNow >= _expires || _access == rejected)
            {
                if (_refresh is null) throw new ReviztoException(-21, "Please sign in to Revizto.");
                await Exchange(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = _refresh }, ct);
            }
            return _access!;
        }
        finally { _gate.Release(); }
    }

    async Task Exchange(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = _connection.ClientId;
        form["client_secret"] = _connection.ClientSecret;
        using var res = await http.PostAsync(BaseUrl + "/v5/oauth2/token", new FormUrlEncodedContent(form), ct);
        JsonObject? json = null;
        try { json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonObject; } catch (JsonException) { }
        if (!res.IsSuccessStatusCode || json?["access_token"]?.ToString() is not { Length: > 0 } access)
        {
            _access = _refresh = null;
            throw new ReviztoException(-21, "Revizto did not accept the sign-in: "
                + (json?["hint"] ?? json?["error_description"] ?? json?["message"] ?? $"HTTP {(int)res.StatusCode}") + ". Check the client ID, client secret and region.");
        }
        _access = access;
        _refresh = json["refresh_token"]?.ToString() ?? _refresh;
        _expires = DateTime.UtcNow.AddSeconds((json["expires_in"]?.GetValue<int>() ?? 3600) - 60);
    }

    static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));
    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
