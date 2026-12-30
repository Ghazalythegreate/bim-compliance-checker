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

    /// <summary>The client whose rules are used ("hsr"): the first word of its rule set and profile file names.</summary>
    public string Client { get; private set; } = "";
    /// <summary>Its name for people: the client or project name of the profile, else the word in capitals.</summary>
    public string ClientName { get; private set; } = "";
    /// <summary>Checks of earlier versions that were wrong: their old findings are withdrawn, not called fixed.</summary>
    public List<Correction> Corrections { get; private set; } = [];

    /// <summary>One client found in the rules folder, and whether "Check a folder" can use its rules.</summary>
    public sealed class ClientChoice
    {
        public string Word { get; init; } = "";
        public string Name { get; init; } = "";
        /// <summary>Rule sets made for one of the checks of a folder (splash screen, model, graphical, non-graphical, title blocks).</summary>
        public int RuleSets { get; init; }
        public string? ProfilePath { get; init; }
        /// <summary>Why the folder check cannot use this client, or null when it can.</summary>
        public string? Problem { get; init; }
        public bool Usable => Problem is null;
        public override string ToString() => Usable ? $"{Name} ({RuleSets} rule sets)" : Name + " (only for \"Check the open model\")";
    }

    /// <summary>Every client with rule sets in the rules folder: the ones the folder check can use first.</summary>
    public static List<ClientChoice> Clients(string rulesFolder)
    {
        var files = RuleSetLoader.FilesIn(rulesFolder, "*.json").Where(f => RuleSetLoader.RetiredReason(f) is null).ToList();
        var list = new List<ClientChoice>();
        foreach (var g in files.Where(IsRules).GroupBy(Word).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            int tools = 0;
            foreach (var f in g)
                try { if (RuleSetLoader.Load(f).Tool is { Length: > 0 } t && (t.Equals("titleblocks", StringComparison.OrdinalIgnoreCase) || AccSummary.Parts4.Any(p => p.Tool.Equals(t, StringComparison.OrdinalIgnoreCase)))) tools++; }
                catch (Exception) { }
            var profile = files.FirstOrDefault(f => !IsRules(f) && Word(f) == g.Key && Path.GetFileName(f).IndexOf("profile", StringComparison.OrdinalIgnoreCase) >= 0);
            string name = g.Key.ToUpperInvariant();
            if (profile is not null)
                try
                {
                    var p = ProjectProfile.Load(profile);
                    foreach (var key in new[] { "$profile.project.client", "$profile.project.code", "$profile.project.name" })
                        if (p.HasValue(key) && p.ResolveString(key) is { Length: > 0 and < 60 } v) { name = $"{g.Key.ToUpperInvariant()}, {v}"; break; }
                }
                catch (Exception) { }
            string? problem = tools == 0 ? $"The rules of {name} are one rule set made for \"Check the open model\". They have no rule sets for a folder check (splash screen, model, graphical, non-graphical, title blocks) yet."
                : profile is null ? $"No project profile was found for {name} in {rulesFolder}." : null;
            list.Add(new ClientChoice { Word = g.Key, Name = name, RuleSets = tools, ProfilePath = profile, Problem = problem });
        }
        return list.OrderBy(c => c.Usable ? 0 : 1).ToList();
    }

    private static bool IsRules(string f) => f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Finds the project in the rules folder: the rule set of each check, and the project profile that goes with them
    /// (same first word in the file name, "hsr-..." with "hsr.project-profile.json"). The rules of one client are never
    /// used in place of another's without it being said: a client that cannot be used, or no choice among several,
    /// stops here with the reason.
    /// </summary>
    /// <param name="client">The client's word ("hsr"), or one of its files. Null: the only client the folder check can use.</param>
    public static ModelCheckSet Load(string rulesFolder, string? registerPath, string? client = null)
    {
        var set = new ModelCheckSet();
        var clients = Clients(rulesFolder);
        var usable = clients.Where(c => c.Usable).ToList();
        if (clients.Count == 0) throw new InvalidDataException($"No rule sets were found in {rulesFolder}. Run Install.cmd again from the latest zip.");
        var word = string.IsNullOrWhiteSpace(client) ? null : Word(client!);
        var chosen = word is null ? null : clients.FirstOrDefault(c => c.Word == word);
        if (chosen is { Usable: false }) throw new InvalidDataException(chosen.Problem + " Use \"Check the open model\" for this client.");
        if (chosen is null)
        {
            if (usable.Count == 0) throw new InvalidDataException(clients[0].Problem + " Use \"Check the open model\" for this client.");
            if (usable.Count > 1) throw new InvalidDataException("Rules of several clients are installed (" + string.Join(", ", usable.Select(c => c.Name)) + "). Pick the client in the box \"Rules of\" first.");
            chosen = usable[0];
        }
        set.Client = chosen.Word;
        set.ClientName = chosen.Name;
        set.Corrections = Correction.Load(rulesFolder, chosen.Word);
        foreach (var f in RuleSetLoader.FilesIn(rulesFolder, "*.json").Where(f => RuleSetLoader.RetiredReason(f) is null && IsRules(f) && Word(f) == chosen.Word))
        {
            RuleSet rules;
            try { rules = RuleSetLoader.Load(f); } catch (Exception) { continue; }
            if (rules.Tool is not { Length: > 0 } tool) continue;
            if (tool.Equals("titleblocks", StringComparison.OrdinalIgnoreCase)) set.TitleBlocks ??= rules;
            else if (AccSummary.Parts4.Any(p => p.Tool.Equals(tool, StringComparison.OrdinalIgnoreCase)) && !set._rules.ContainsKey(tool))
                set._rules[tool] = BuiltInRules.TakesGeometry(rules) ? BuiltInRules.WithGeometry(rules) : rules;
        }
        set.Profile = ProjectProfile.Load(chosen.ProfilePath!);
        if (!string.IsNullOrWhiteSpace(registerPath))
        {
            string? Setting(string key) => set.Profile.HasValue(key) ? set.Profile.ResolveString(key) : null;
            set.Register = DocumentRegister.Load(registerPath!, registerPath!.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? null : Setting("$profile.register.sheet"), Setting("$profile.register.keyColumn"));
        }
        return set;
    }

    /// <summary>The client's word of a file name ("hsr" of hsr-model.rules.json), or the word itself.</summary>
    public static string Word(string path) => new string(Path.GetFileName(path).TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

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
