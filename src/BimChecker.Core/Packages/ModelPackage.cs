using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BimChecker.Core.Engine;

namespace BimChecker.Core.Packages;

/// <summary>
/// A model package (.bimpkg): everything the BIM Agent needs from one model, exported by the Revit or Civil 3D add-in
/// on the work PC (which has no AI and no internet) and opened by the BIM Agent on another computer.
/// It is a zip with:
///   manifest.json          what was exported, when, by which product
///   model.json             the model data (<see cref="ModelSnapshot"/>), the same as "Save model data"
///   rules/...              the rule set and project profile chosen on the work PC (so the agent knows what was used)
///   pictures/&lt;id&gt;.png     zoomed pictures of elements with geometry problems, by element id
/// Model files themselves are never included.
/// </summary>
public sealed class ModelPackage
{
    public const string Extension = ".bimpkg";
    public const string Format = "bim-agent-model-package";
    public const int Version = 1;

    public PackageManifest Manifest { get; set; } = new();
    public ModelSnapshot Model { get; set; } = new();
    /// <summary>Files under rules/ by file name: the rule set and profile used on the work PC.</summary>
    public Dictionary<string, string> RuleFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Name of the register (MIDP export, as CSV) among the rule files, when one was used.</summary>
    public const string RegisterFileName = "register.csv";
    /// <summary>PNG pictures by element id.</summary>
    public Dictionary<string, byte[]> Pictures { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static readonly JsonSerializerOptions JsonOptions = ModelSnapshot.JsonOptions;

    public void Save(string path)
    {
        Manifest.Format = Format;
        Manifest.Version = Version;
        Manifest.ModelFile = string.IsNullOrEmpty(Manifest.ModelFile) ? Model.FileName : Manifest.ModelFile;
        Manifest.Platform = string.IsNullOrEmpty(Manifest.Platform) ? Model.Platform : Manifest.Platform;
        Manifest.ReadBy ??= Model.ReadBy;
        Manifest.ElementCount = Model.Elements.Count;
        Manifest.PictureCount = Pictures.Count;
        Manifest.RuleFiles = RuleFiles.Keys.ToList();

        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", JsonSerializer.Serialize(Manifest, JsonOptions));
            WriteText(zip, "model.json", Model.ToJson());
            foreach (var kv in RuleFiles) WriteText(zip, "rules/" + SafeName(kv.Key), kv.Value);
            foreach (var kv in Pictures)
            {
                var entry = zip.CreateEntry("pictures/" + PictureName(kv.Key), CompressionLevel.NoCompression);
                using var s = entry.Open();
                s.Write(kv.Value, 0, kv.Value.Length);
            }
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    public static ModelPackage Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var manifestEntry = zip.GetEntry("manifest.json") ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not a model package (no manifest.json).");
        var pkg = new ModelPackage
        {
            Manifest = JsonSerializer.Deserialize<PackageManifest>(ReadText(manifestEntry), JsonOptions) ?? new PackageManifest(),
        };
        if (pkg.Manifest.Format != Format) throw new InvalidDataException($"{Path.GetFileName(path)} is not a BIM Agent model package.");
        var modelEntry = zip.GetEntry("model.json") ?? throw new InvalidDataException($"{Path.GetFileName(path)} has no model.json.");
        pkg.Model = ModelSnapshot.FromJson(ReadText(modelEntry));

        foreach (var e in zip.Entries)
        {
            if (e.FullName.StartsWith("rules/", StringComparison.OrdinalIgnoreCase) && e.Name.Length > 0)
                pkg.RuleFiles[e.Name] = ReadText(e);
            else if (e.FullName.StartsWith("pictures/", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                pkg.Pictures[IdFromPictureName(e.Name)] = ms.ToArray();
            }
        }
        return pkg;
    }

    /// <summary>Element ids can hold characters a file name can't (rare); they are escaped as _xHH_.</summary>
    public static string PictureName(string elementId)
    {
        var sb = new StringBuilder();
        foreach (var c in elementId)
            sb.Append(char.IsLetterOrDigit(c) || c == '-' ? c.ToString() : $"_x{(int)c:X2}_");
        return sb + ".png";
    }

    public static string IdFromPictureName(string fileName)
    {
        var stem = fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? fileName.Substring(0, fileName.Length - 4) : fileName;
        return System.Text.RegularExpressions.Regex.Replace(stem, "_x([0-9A-F]{2,4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
    }

    private static string SafeName(string name) =>
        new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray());

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }

    private static string ReadText(ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }
}

public sealed class PackageManifest
{
    public string Format { get; set; } = ModelPackage.Format;
    public int Version { get; set; } = ModelPackage.Version;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    /// <summary>Product that exported it, e.g. "Civil 3D 2025".</summary>
    public string? ReadBy { get; set; }
    public string Platform { get; set; } = "";
    public string ModelFile { get; set; } = "";
    /// <summary>Rule set and profile file names chosen on the work PC (copies are under rules/).</summary>
    public string? RuleSet { get; set; }
    public string? Profile { get; set; }
    public List<string> RuleFiles { get; set; } = [];
    public int ElementCount { get; set; }
    public int PictureCount { get; set; }
    /// <summary>Result counts from the check on the work PC, for a quick look ("pass 12, fail 6...").</summary>
    public Dictionary<string, int>? CheckSummary { get; set; }
    public string? Note { get; set; }
}
