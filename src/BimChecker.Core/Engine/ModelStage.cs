using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;

namespace BimChecker.Core.Engine;

/// <summary>
/// The design stage of a model (DCP1, DCP2, DCP3): from the register row of the file (MIDP column "Current Design Stage"),
/// otherwise from the stage written on the splash screen. What is not required at the stage is not highlighted.
/// </summary>
public static class ModelStage
{
    public static (string? Code, string From) Of(ModelSnapshot model, ProjectProfile profile, CheckOptions options)
    {
        var column = profile.Get("$profile.loin.stageColumn")?.ToString() ?? "Current Design Stage";
        var register = profile.Get("$profile.register.name")?.ToString() ?? "MIDP";
        var row = options.RegisterRow ?? options.Register?.Find(model.FileName);
        string why = options.Register is null ? $"no {register} is loaded" : row is null ? $"the model is not in the {register}" : $"the {register} gives no control point for it";
        if (row is not null && row.TryGetValue(column, out var v) && Read(v) is { } code) return (code, $"{register}, {column}");
        var names = profile.ResolveList(["$profile.splashScreen.fields.projectStage"]);
        foreach (var e in model.Elements)
        {
            if (!e.Kind.Equals("TitleBlock", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var hit in CheckRunner.FindFields(e.Props, names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList()))
                if (Read(hit.Value) is { } c) return (c, "the splash screen");
        }
        return (null, why);
    }

    /// <summary>"DCP2", "DETAIL DESIGN CONTROL POINT 2" -> "DCP2"; null for anything else (NS = not submitted).</summary>
    public static string? Read(string? text) =>
        Regex.Match(DocumentRegister.Normal(text), @"(?:CONTROLPOINT|DCP|CP)0*([1-9])(?!\d)") is { Success: true } m ? "DCP" + m.Groups[1].Value : null;
}
