using System.Text.Json;
using System.Text.Json.Serialization;

namespace BimAgent;

/// <summary>
/// The BIM Agent's folder on this computer (Windows: Documents\\BIM Agent; Mac: your home folder/BIM Agent):
///   Packages   model packages exported from Revit / Civil 3D on the work PC
///   Rules      client rule sets (*.rules.json) and project profiles (*.json)
///   Documents  client documents to read (BEP, EIR, naming standard, LOIN, checklists)
///   Outputs    QC reports, comment sheets, approved fixes, review sheets
///   Log        conversation transcripts (everything the agent read, proposed and you approved)
/// </summary>
public sealed class Workspace
{
    public string Root { get; }
    public string Packages => Dir("Packages");
    public string Rules => Dir("Rules");
    public string Documents => Dir("Documents");
    public string Outputs => Dir("Outputs");
    public string Log => Dir("Log");

    public Workspace(string? root = null)
    {
        // Windows: Documents\BIM Agent. Mac: ~/BIM Agent (outside Documents, so macOS doesn't ask for folder permission).
        Root = root ?? Environment.GetEnvironmentVariable("BIM_AGENT_HOME")
               ?? (OperatingSystem.IsWindows()
                   ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIM Agent")
                   : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "BIM Agent"));
        Directory.CreateDirectory(Root);
        _ = Packages; _ = Rules; _ = Documents; _ = Outputs; _ = Log;
    }

    private string Dir(string name)
    {
        var d = Path.Combine(Root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    public enum Area { Packages, Rules, Documents, Outputs }

    public string Folder(Area a) => a switch
    {
        Area.Packages => Packages,
        Area.Rules => Rules,
        Area.Documents => Documents,
        _ => Outputs,
    };

    /// <summary>Where an uploaded file goes, by its type.</summary>
    public Area AreaFor(string fileName)
    {
        var n = fileName.ToLowerInvariant();
        if (n.EndsWith(".bimpkg")) return Area.Packages;
        if (n.EndsWith(".json")) return Area.Rules;
        return Area.Documents;
    }

    public sealed record FileEntry(string Area, string Name, long Size, DateTime Modified, string RelativePath);

    public List<FileEntry> List(Area a)
    {
        var folder = Folder(a);
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith('.') && !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new FileEntry(a.ToString(), Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'), f.Length, f.LastWriteTime,
                                       Path.GetRelativePath(Root, f.FullName).Replace('\\', '/')))
            .ToList();
    }

    /// <summary>
    /// Finds a file the agent or the user named: an exact relative path in an area, or a unique part of a file name.
    /// Never leaves the workspace folder.
    /// </summary>
    public string Resolve(Area a, string name)
    {
        var folder = Path.GetFullPath(Folder(a));
        if (string.IsNullOrWhiteSpace(name)) throw new AgentToolException($"No file name given. Files in {a}: {Names(a)}");
        var direct = Path.GetFullPath(Path.Combine(folder, name));
        if (direct.StartsWith(folder, StringComparison.Ordinal) && File.Exists(direct)) return direct;

        var matches = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains(Path.GetFileName(name), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
        {
            var exact = matches.Where(f => string.Equals(Path.GetFileName(f), Path.GetFileName(name), StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1) return exact[0];
            throw new AgentToolException($"\"{name}\" matches several files in {a}: {string.Join(", ", matches.Select(m => Path.GetRelativePath(folder, m)))}. Give the full name.");
        }
        throw new AgentToolException($"No file \"{name}\" in {a}. Files there: {Names(a)}");
    }

    private string Names(Area a)
    {
        var names = List(a).Select(f => f.Name).Take(40).ToList();
        return names.Count == 0 ? "(none)" : string.Join(", ", names);
    }

    /// <summary>A new file name in Outputs that doesn't overwrite anything.</summary>
    public string NewOutput(string baseName, string extension)
    {
        var safe = Safe(baseName);
        var path = Path.Combine(Outputs, safe + extension);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(Outputs, $"{safe} ({i}){extension}");
        return path;
    }

    public static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "file" : s.Length > 120 ? s[..120] : s;
    }

    public string RelativeToRoot(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

    // ---------------- settings ----------------

    public sealed class AgentSettings
    {
        public string? ApiKey { get; set; }
        /// <summary>Model id; default Claude Opus 5.5.</summary>
        public string? Model { get; set; }
    }

    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private string SettingsPath => Path.Combine(Root, "settings.json");

    public AgentSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(SettingsPath), SettingsJson) ?? new AgentSettings();
        }
        catch (JsonException) { }
        return new AgentSettings();
    }

    public void SaveSettings(AgentSettings s)
    {
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s, SettingsJson));
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(SettingsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (IOException) { }
        }
    }

    /// <summary>The API key: from settings, else the ANTHROPIC_API_KEY environment variable.</summary>
    public string? ApiKey => LoadSettings().ApiKey is { Length: > 0 } k ? k : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
}

/// <summary>A problem the agent should hear about (bad file name, missing value), returned to it as a tool error.</summary>
public sealed class AgentToolException(string message) : Exception(message);
