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
        Assert.Contains("split into one rule set per tool", RuleSetLoader.RetiredReason(Path.Combine(root, "hsr-qa.rules.json")));
        Assert.Contains("install backup folder", RuleSetLoader.RetiredReason(Path.Combine(backup, "hsr-model.rules.json")));
    }
}
