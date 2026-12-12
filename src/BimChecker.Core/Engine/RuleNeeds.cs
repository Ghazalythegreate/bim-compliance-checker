using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Engine;

/// <summary>
/// What an add-in must read for a rule set: the parameter / property names the rules test,
/// with profile references and logical names (e.g. the classification parameter) resolved.
/// Reading only these keeps large models fast.
/// </summary>
public static class RuleNeeds
{
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "Name", "Category", "TypeName", "Layer", "Workset", "IsInPlace", "IsTemplate", "IsOnSheet", "SheetNumber", "Number",
        "OpenEnds", "DuplicateKey", "ReferenceSurface", "Positioning", "NetworkName",
    };

    public static HashSet<string> ParameterNames(RuleSet rules, ProjectProfile profile)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            if (ProjectProfile.IsReference(p)) { foreach (var v in profile.ResolveList([p!])) if (!string.IsNullOrWhiteSpace(v)) names.Add(v.Trim()); return; }
            if (p!.StartsWith("Classification.", StringComparison.OrdinalIgnoreCase)) { Add("$profile.classification.parameters"); return; }
            if (p.StartsWith("(")) return; // descriptive placeholders such as "(each empty parameter)"
            names.Add(p.Trim());
        }
        foreach (var r in rules.Rules)
        {
            if (r.Status == RuleStatus.Rejected || r.Check is not { } c) continue;
            if (c.Type is CheckTypes.DocumentValue or CheckTypes.CollectionContains or CheckTypes.CollectionMaxCount) continue;
            Add(c.Property);
            foreach (var p in c.Properties ?? []) Add(p);
            foreach (var k in c.Target?.Where?.Keys ?? Enumerable.Empty<string>()) Add(k);
            if (r.Fix?.Property is { } fp && r.Fix.Type == FixTypes.SetProperty) Add(fp);
        }
        names.ExceptWith(BuiltIn);
        return names;
    }
}
