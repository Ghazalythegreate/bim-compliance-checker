using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Review;

/// <summary>
/// The four model checks (splash screen, model, graphical, non-graphical) of one project, run on one model without a
/// window: the folder check uses it. Same rule sets, project profile and MIDP as the checker's own tabs.
/// </summary>
public sealed class ModelCheckSet
{
    /// <summary>Every finding goes into the Excel; this only stops a runaway list.</summary>
    private const int MaxFindings = 5000;

    private readonly Dictionary<string, RuleSet> _rules = new(StringComparer.OrdinalIgnoreCase);
    public ProjectProfile Profile { get; private set; } = null!;
    public DocumentRegister? Register { get; private set; }
    /// <summary>The rule set of the title blocks, for the drawings; null when the project has none.</summary>
    public RuleSet? TitleBlocks { get; private set; }
    public RuleSet? ModelRules => _rules.TryGetValue("model", out var r) ? r : null;
    public bool IncludeProposed { get; set; } = true;

    /// <summary>
    /// Finds the project in the rules folder: the rule set of each check, and the project profile that goes with them
    /// (same first word in the file name, "hsr-..." with "hsr.project-profile.json").
    /// </summary>
    /// <param name="preferred">A rule set or profile used last: its project wins when there are several.</param>
    public static ModelCheckSet Load(string rulesFolder, string? registerPath, string? preferred = null)
    {
        var set = new ModelCheckSet();
        var files = RuleSetLoader.FilesIn(rulesFolder, "*.json").Where(f => RuleSetLoader.RetiredReason(f) is null).ToList();
        var tools = new List<(string Word, string Tool, RuleSet Rules)>();
        foreach (var f in files.Where(f => f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase)))
        {
            RuleSet rules;
            try { rules = RuleSetLoader.Load(f); } catch (Exception) { continue; }
            if (rules.Tool is { Length: > 0 } tool) tools.Add((Word(f), tool, rules));
        }
        if (tools.Count == 0) throw new InvalidDataException($"No rule sets were found in {rulesFolder}. Run Install.cmd again from the latest zip.");
        var word = preferred is null ? null : Word(preferred);
        if (word is null || !tools.Any(t => t.Word == word)) word = tools.GroupBy(t => t.Word).OrderByDescending(g => g.Count()).First().Key;
        foreach (var t in tools.Where(t => t.Word == word))
            if (t.Tool.Equals("titleblocks", StringComparison.OrdinalIgnoreCase)) set.TitleBlocks ??= t.Rules;
            else if (AccSummary.Parts4.Any(p => p.Tool.Equals(t.Tool, StringComparison.OrdinalIgnoreCase)) && !set._rules.ContainsKey(t.Tool))
                set._rules[t.Tool] = BuiltInRules.TakesGeometry(t.Rules) ? BuiltInRules.WithGeometry(t.Rules) : t.Rules;
        var profile = files.FirstOrDefault(f => !f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase) && Word(f) == word && Path.GetFileName(f).IndexOf("profile", StringComparison.OrdinalIgnoreCase) >= 0)
            ?? throw new InvalidDataException($"No project profile was found for {word} in {rulesFolder}.");
        set.Profile = ProjectProfile.Load(profile);
        if (!string.IsNullOrWhiteSpace(registerPath))
        {
            string? Setting(string key) => set.Profile.HasValue(key) ? set.Profile.ResolveString(key) : null;
            set.Register = DocumentRegister.Load(registerPath!, registerPath!.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? null : Setting("$profile.register.sheet"), Setting("$profile.register.keyColumn"));
        }
        return set;
    }

    private static string Word(string path) => new string(Path.GetFileName(path).TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>All parameters the four checks ask for, so the model is read once.</summary>
    public HashSet<string> ParameterNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rules.Values) names.UnionWith(RuleNeeds.ParameterNames(r, Profile));
        return names;
    }

    public Dictionary<string, double> Tolerances() => new(GeometryTolerances.From(Profile));

    /// <summary>
    /// Runs the four checks on a model that was read. A check that stops with an error is "not checked", with a line in the
    /// log, and the others still run.
    /// </summary>
    /// <param name="justificationsFolder">Where the reasons written for minor findings are kept (they are applied again).</param>
    public AccSummary Run(ModelSnapshot model, string modelName, string? justificationsFolder = null, Action<string>? log = null, Action<string>? step = null)
    {
        model.Tolerances = Tolerances();
        var options = new CheckOptions { IncludeProposed = IncludeProposed, Register = Register, MaxFindingsPerRule = MaxFindings };
        var reports = new Dictionary<string, CheckReport?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tool, name) in AccSummary.Parts4)
        {
            reports[tool] = null;
            if (!_rules.TryGetValue(tool, out var rules)) continue;
            step?.Invoke("Checking: " + name + "...");
            try
            {
                var report = new CheckRunner(rules, Profile, options).Run(model);
                if (justificationsFolder is not null)
                    try { Justifications.Load(justificationsFolder, report.Model.FileName).Apply(report); }
                    catch (Exception ex) { log?.Invoke("Justifications: " + ex); }
                reports[tool] = report;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log?.Invoke($"Folder check, {name} on {modelName}: {ex}"); }
        }
        string? stage = null;
        try
        {
            var (code, from) = ModelStage.Of(model, Profile, options);
            stage = code is null ? "not known, " + from : $"{code} (from {from})";
        }
        catch (Exception ex) { log?.Invoke("Folder check, stage: " + ex); }
        return AccSummary.From(reports, modelName, stage);
    }
}
