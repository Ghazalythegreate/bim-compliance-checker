using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Engine;

/// <summary>
/// What the model is about, for the names of its objects: the discipline (TRN, DRA, UTI) from the register row of the file
/// (MIDP column "Discipline Name"), otherwise from the discipline code in the file name, which is the same code the MIDP uses
/// (EBH = Hydrology and Drainage Design). The asset number in the file name can also say the utility service (47 = gas).
/// Table: "naming.civil3d.modelDiscipline" in the project profile.
/// </summary>
public sealed class ModelDiscipline
{
    /// <summary>Discipline and where it comes from, the strongest first. Empty: the file does not say it.</summary>
    public List<(string Disc, string Why)> Clues { get; } = [];
    public string? Service { get; private set; }
    public string ServiceWhy { get; private set; } = "";

    public static ModelDiscipline Of(ModelSnapshot model, ProjectProfile profile, CheckOptions? options)
    {
        var d = new ModelDiscipline();
        if (profile.Get("$profile.naming.civil3d.modelDiscipline") is not JsonObject o) return d;
        var register = profile.Get("$profile.register.name")?.ToString() ?? "MIDP";
        var column = o["column"]?.ToString() ?? "Discipline Name";
        var row = options?.RegisterRow ?? options?.Register?.Find(model.FileName);
        if (row is not null && row.TryGetValue(column, out var said) && said.Trim().Length > 0 && Find(o["byName"], said) is { } byName)
            d.Clues.Add((byName, $"the {register} ({column} '{said.Trim()}')"));

        var m = Regex.Match(model.FileName ?? "", o["fileName"]?.ToString() ?? "$^", RegexOptions.IgnoreCase);
        if (!m.Success) return d;
        var code = m.Groups["disc"].Value.ToUpperInvariant();
        var name = (o["byCode"] as JsonObject)?[code]?.ToString();
        if (name is not null && Find(o["byName"], name) is { } byCode) d.Clues.Add((byCode, $"the file name ({code} is '{name}' in the {register})"));
        var asset = m.Groups["asset"].Value;
        if ((o["serviceByAsset"] as JsonObject)?[asset]?.ToString() is { Length: > 0 } service)
            (d.Service, d.ServiceWhy) = (service, $"the asset number {asset} in the file name");
        return d;
    }

    private static string? Find(JsonNode? table, string name) =>
        (table as JsonObject)?.FirstOrDefault(kv => Registers.DocumentRegister.Normal(kv.Key) == Registers.DocumentRegister.Normal(name)).Value?.ToString();
}
