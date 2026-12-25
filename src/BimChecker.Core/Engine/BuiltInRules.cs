using BimChecker.Core.Rules;

namespace BimChecker.Core.Engine;

/// <summary>Rules shipped with the checker that run with every client rule set (geometry and connections).</summary>
public static class BuiltInRules
{
    public static RuleSet Geometry()
    {
        using var stream = typeof(BuiltInRules).Assembly.GetManifestResourceStream("BimChecker.geometry.rules.json")
            ?? throw new InvalidDataException("The built-in geometry rules are missing from the add-in.");
        using var reader = new StreamReader(stream);
        return RuleSetLoader.Parse(reader.ReadToEnd());
    }

    /// <summary>Checking tools: id and the name shown to people.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> Tools = new[]
    {
        ("splash", "Splash screen"), ("titleblocks", "Title blocks"), ("model", "Model"),
        ("graphical", "Graphical elements"), ("nongraphical", "Non-graphical elements"),
    };

    public static string ToolName(string? tool) =>
        Tools.FirstOrDefault(t => string.Equals(t.Id, tool, StringComparison.OrdinalIgnoreCase)).Name ?? "All checks";

    /// <summary>Geometry and connection checks belong to the graphical elements check (or to a rule set that holds everything).</summary>
    public static bool TakesGeometry(RuleSet rules) => rules.Tool is null
        || rules.Tool.Equals("graphical", StringComparison.OrdinalIgnoreCase) || rules.Tool.Equals("general", StringComparison.OrdinalIgnoreCase);

    /// <summary>The client rule set plus the built-in geometry rules it does not already have.</summary>
    public static RuleSet WithGeometry(RuleSet rules)
    {
        var ids = new HashSet<string>(rules.Rules.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        var merged = rules.Rules.Concat(Geometry().Rules.Where(r => !ids.Contains(r.Id))).ToList();
        return rules with { Rules = merged };
    }
}
