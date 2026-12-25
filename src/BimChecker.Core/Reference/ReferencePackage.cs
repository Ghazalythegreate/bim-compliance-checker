using System.IO.Compression;
using System.Text;

namespace BimChecker.Core.Reference;

/// <summary>
/// The file "Collect reference model" saves: a zip with
///   reference.json            the geometry, network types and example status (<see cref="ReferenceModel"/>)
///   pictures/overview.svg     plan of the whole model
///   pictures/&lt;network&gt;.svg  plan of each network
///   README.txt                what the file is
/// The model file itself is never included.
/// </summary>
public static class ReferencePackage
{
    public const string Extension = ".zip";

    public static string DefaultFileName(ReferenceModel m) => SafeName(m.FileName) + " - reference model" + Extension;

    public static void Save(string path, ReferenceModel model)
    {
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            Write(zip, "reference.json", model.ToJson());
            Write(zip, "pictures/overview.svg", ReferencePictures.Overview(model));
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in model.Networks)
            {
                var name = SafeName(n.Name);
                var unique = name;
                for (int i = 2; !used.Add(unique); i++) unique = name + " (" + i + ")";
                Write(zip, "pictures/" + unique + ".svg", ReferencePictures.Network(model, n));
            }
            Write(zip, "README.txt", Readme(model));
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    public static ReferenceModel Load(string path)
    {
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return ReferenceModel.FromJson(File.ReadAllText(path));
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("reference.json") ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not a reference model file (no reference.json).");
        using var r = new StreamReader(entry.Open(), Encoding.UTF8);
        var m = ReferenceModel.FromJson(r.ReadToEnd());
        if (m.FormatName != ReferenceModel.Format) throw new InvalidDataException($"{Path.GetFileName(path)} is not a reference model file.");
        return m;
    }

    /// <summary>A few lines on what was collected, for the window and the command line.</summary>
    public static string Summary(ReferenceModel m)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{m.FileName}: {m.Networks.Count} network(s), {m.Parts.Count} parts, {m.Alignments.Count} alignment(s), {m.Surfaces.Count} surface(s), {m.Blocks.Count} block(s), {m.Lines.Count} line(s).");
        sb.AppendLine($"Example: {(m.Example.Status switch { "problems" => "has problems", ReferenceExample.NotSaid => "not said yet", _ => "approved" })}{(string.IsNullOrEmpty(m.Example.Comment) ? "" : " - " + m.Example.Comment)}");
        foreach (var n in m.Networks)
            sb.AppendLine($"  {n.Name} ({n.Kind}, {n.PartCount} parts): {(n.Type is null ? "type not set" : NetworkTypes.NameOf(n.Type))}{(n.Voltage is null ? "" : " " + n.Voltage)}. Suggested: {(n.SuggestedType is null ? "none" : NetworkTypes.NameOf(n.SuggestedType))}. {n.SuggestedReason}");
        foreach (var note in m.Notes) sb.AppendLine("  Note: " + note);
        return sb.ToString();
    }

    private static string Readme(ReferenceModel m) =>
        "Reference model collected by the BIM compliance checker (Civil 3D, \"Collect reference model\").\r\n" +
        "It holds the model's geometry (pipe and duct centrelines and outer sizes, structures, pressure parts, alignments,\r\n" +
        "profiles, ground levels under the parts, blocks and linework), the type of each network and whether it is an\r\n" +
        "approved example. It is used to learn what good networks of each type look like. The drawing itself is not included.\r\n\r\n" +
        Summary(m).Replace("\n", "\r\n");

    internal static void Write(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }

    public static string SafeFileName(string? name) => SafeName(name);

    internal static string SafeName(string? name)
    {
        var s = string.IsNullOrWhiteSpace(name) ? "model" : name!;
        foreach (var c in Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' })) s = s.Replace(c, '_');
        return s.Trim();
    }
}
