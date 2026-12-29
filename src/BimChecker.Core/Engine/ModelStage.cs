using System.Text.RegularExpressions;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;

namespace BimChecker.Core.Engine;

/// <summary>The design stage of a model, where it comes from, and what to tell the person when the sources do not agree.</summary>
public sealed class StageInfo
{
    /// <summary>The stage the checks use ("DCP3"): when the splash screen and the register differ, the higher one. Null: not known.</summary>
    public string? Code { get; set; }
    /// <summary>Where it comes from ("MIDP, Current Design Stage"); when it is not known, why.</summary>
    public string From { get; set; } = "";
    /// <summary>What the register says, and what the splash screen says; null when it says nothing.</summary>
    public string? Register { get; set; }
    public string? Splash { get; set; }
    /// <summary>"Splash screen says DCP3, MIDP says DCP1. ..." when the two differ; null when they agree or one is silent.</summary>
    public string? Warning { get; set; }
    /// <summary>Said when the register lists the model more than once with different stages, and which row was used.</summary>
    public string? RowsNote { get; set; }
    /// <summary>"DCP3 (from the splash screen; the MIDP says DCP1)" or "not known, no MIDP is loaded".</summary>
    public string Text => Code is null ? "not known, " + From : $"{Code} (from {From})";
}

/// <summary>
/// The design stage of a model (DCP1, DCP2, DCP3): from the register row of the file (MIDP column "Current Design Stage")
/// and from the splash screen (PROJECT STAGE, or the ending of the model number). When the two differ the higher stage
/// is used and the person is warned: nothing is skipped quietly as "not required". What is not required at the stage is
/// not highlighted.
/// </summary>
public static class ModelStage
{
    public static (string? Code, string From) Of(ModelSnapshot model, ProjectProfile profile, CheckOptions options)
    {
        var info = Info(model, profile, options);
        return (info.Code, info.From);
    }

    /// <summary>Of several register rows with one number, the checks use the one with the highest stage.</summary>
    public static void Prefer(DocumentRegister? register, ProjectProfile profile)
    {
        if (register is null || register.Rank is not null) return;
        var column = profile.Get("$profile.loin.stageColumn")?.ToString() ?? "Current Design Stage";
        register.Rank = row => row.TryGetValue(column, out var v) ? Number(Read(v)) : 0;
    }

    private static int Number(string? code) => code is null ? 0 : code[code.Length - 1] - '0';

    public static StageInfo Info(ModelSnapshot model, ProjectProfile profile, CheckOptions options)
    {
        var column = profile.Get("$profile.loin.stageColumn")?.ToString() ?? "Current Design Stage";
        var register = profile.Get("$profile.register.name")?.ToString() ?? "MIDP";
        Prefer(options.Register, profile);
        var info = new StageInfo();

        // The register: every row of this model. One number listed with several stages: the highest is used, and said.
        var rows = options.RegisterRow is { } one ? [one] : options.Register?.FindAll(model.FileName) ?? [];
        var stages = rows.Select(r => r.TryGetValue(column, out var v) ? Read(v) : null).Where(c => c is not null).Select(c => c!).ToList();
        info.Register = stages.OrderByDescending(Number).FirstOrDefault();
        if (rows.Count > 1 && stages.Distinct().Count() > 1)
            info.RowsNote = $"The {register} lists this model {rows.Count} times, with the stages {string.Join(", ", stages.Distinct().OrderBy(Number))}. The row with the highest stage, {info.Register}, was used.";
        string why = options.Register is null && options.RegisterRow is null ? $"no {register} is loaded" : rows.Count == 0 ? $"the model is not in the {register}" : $"the {register} gives no control point for it";

        // The splash screen: the stage written on it, or else the ending of the model number (-1, -2, -3).
        string? splashFrom = null;
        var stageFields = profile.ResolveList(["$profile.splashScreen.fields.projectStage"]).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var numberFields = profile.HasValue("$profile.splashScreen.fields.modelNumber") ? profile.ResolveList(["$profile.splashScreen.fields.modelNumber"]).Where(n => !string.IsNullOrWhiteSpace(n)).ToList() : [];
        var blocks = model.Elements.Where(e => e.Kind.Equals("TitleBlock", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var e in blocks)
        {
            foreach (var hit in CheckRunner.FindFields(e.Props, stageFields))
                if (Read(hit.Value) is { } c) { info.Splash = c; splashFrom = "its project stage"; break; }
            if (info.Splash is not null) break;
        }
        if (info.Splash is null && numberFields.Count > 0)
            foreach (var e in blocks)
            {
                foreach (var hit in CheckRunner.FindFields(e.Props, numberFields))
                    if (Ending(hit.Value, model.FileName, profile) is { } c) { info.Splash = c; splashFrom = $"the ending of its model number {hit.Value.Trim()}"; break; }
                if (info.Splash is not null) break;
            }

        if (info.Register is { } m && info.Splash is { } s && m != s)
        {
            bool splashHigher = Number(s) > Number(m);
            info.Code = splashHigher ? s : m;
            info.From = splashHigher ? $"the splash screen, {splashFrom}; the {register} says {m}" : $"{register}, {column}; the splash screen says {s}";
            info.Warning = $"Splash screen says {s}, {register} says {m}. The model was checked as {info.Code}, the higher stage, so nothing was left out as \"not required\". Correct the splash screen or the {register}, whichever is wrong.";
        }
        else if (info.Register is not null) (info.Code, info.From) = (info.Register, $"{register}, {column}");
        else if (info.Splash is not null) (info.Code, info.From) = (info.Splash, "the splash screen");
        else info.From = why;
        return info;
    }

    /// <summary>"P2426-1B1-EUT-DD-44051-3" on the splash screen of P2426-1B1-EUT-DD-44051 -> "DCP3" (profile splashScreen.stageSuffix).</summary>
    private static string? Ending(string? value, string? fileName, ProjectProfile profile)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(fileName)) return null;
        if (profile.Get("$profile.splashScreen.stageSuffix") is not System.Text.Json.Nodes.JsonObject suffixes) return null;
        var text = DocumentRegister.Normal(value);
        var name = DocumentRegister.Normal(Path.GetFileNameWithoutExtension(fileName!.Trim()));
        foreach (var kv in suffixes)
        {
            var suffix = DocumentRegister.Normal(kv.Value?.ToString());
            if (suffix.Length > 0 && text.EndsWith(suffix, StringComparison.Ordinal) && text.Length > suffix.Length && name.StartsWith(text.Substring(0, text.Length - suffix.Length), StringComparison.Ordinal) && Read(kv.Key) is { } code)
                return code;
        }
        return null;
    }

    /// <summary>"DCP2", "DETAIL DESIGN CONTROL POINT 2" -> "DCP2"; null for anything else (NS = not submitted).</summary>
    public static string? Read(string? text) =>
        Regex.Match(DocumentRegister.Normal(text), @"(?:CONTROLPOINT|DCP|CP)0*([1-9])(?!\d)") is { Success: true } m ? "DCP" + m.Groups[1].Value : null;
}
