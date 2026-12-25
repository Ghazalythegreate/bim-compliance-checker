using BimChecker.Core.Rules;

namespace BimChecker.Tests;

/// <summary>Test version 9.1: install backups and retired rule sets are never offered in the checker window.</summary>
public class RulesFolderTests
{
    [Fact]
    public void Backup_folders_are_not_listed_and_old_rule_sets_are_named()
    {
        var root = Fixtures.TempDir();
        var backup = Path.Combine(root, "backup-2026-12-21-2100");
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(root, "hsr-model.rules.json"), "{}");
        File.WriteAllText(Path.Combine(backup, "hsr-qa.rules.json"), "{}");
        File.WriteAllText(Path.Combine(backup, "hsr-model.rules.json"), "{}");

        var files = RuleSetLoader.FilesIn(root, "*.json");
        Assert.Equal([Path.Combine(root, "hsr-model.rules.json")], files);

        Assert.Null(RuleSetLoader.RetiredReason(Path.Combine(root, "hsr-model.rules.json")));
        Assert.Contains("replaced by one rule set per check", RuleSetLoader.RetiredReason(Path.Combine(root, "hsr-qa.rules.json")));
        Assert.NotNull(RuleSetLoader.RetiredReason(Path.Combine(root, "hsr-general.rules.json")));
        Assert.Contains("install backup folder", RuleSetLoader.RetiredReason(Path.Combine(backup, "hsr-model.rules.json")));
    }

    [Fact]
    public void Every_HSR_check_has_its_own_rule_set_and_no_rule_is_lost()
    {
        var dir = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var ids = new List<string>();
        foreach (var tool in new[] { "splash", "titleblocks", "model", "graphical", "nongraphical" })
        {
            var path = RuleSetLoader.FindTool(dir, tool);
            Assert.NotNull(path);
            var rules = RuleSetLoader.Load(path!);
            Assert.Equal(tool, rules.Tool);
            ids.AddRange(rules.Rules.Select(r => r.Id));
        }
        Assert.Equal(ids.Count, ids.Distinct().Count());           // no rule in two tabs
        Assert.Contains("HSR-CHECKLIST-1.7.5", ids);              // layers: Model
        Assert.Contains("HSR-CHECKLIST-1.6.2-C3D", ids);          // Uniclass: Non-graphical
        Assert.DoesNotContain(ids, id => id.StartsWith("HSR-CHECKLIST-1.8.") && id.CompareTo("HSR-CHECKLIST-1.8.6") < 0 && id.Length == 19); // sizes, levels, slopes: design criteria, not in the tabs
        Assert.Contains("HSR-CHECKLIST-1.7.10", ids);             // file size: Model
        Assert.Equal(16 + 13 + 42, ids.Count(id => !id.StartsWith("GEO-")));
        Assert.Equal(["GEO-C3D-3", "GEO-C3D-4"], ids.Where(id => id.StartsWith("GEO-"))); // levels and slopes: switched off, design criteria
        Assert.True(BimChecker.Core.Engine.BuiltInRules.TakesGeometry(RuleSetLoader.Load(RuleSetLoader.FindTool(dir, "graphical")!)));
        Assert.False(BimChecker.Core.Engine.BuiltInRules.TakesGeometry(RuleSetLoader.Load(RuleSetLoader.FindTool(dir, "model")!)));
    }
}
