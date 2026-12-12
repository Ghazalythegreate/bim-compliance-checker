using BimChecker.Core;
using System.Text;
using System.Text.RegularExpressions;

namespace BimChecker.Core.Standards;

/// <summary>
/// One field of a naming convention, e.g. "Discipline" (from a code list), "Category" (code list that depends on the
/// discipline) or "Descriptor" (free text in PascalCase).
/// </summary>
public sealed record NamingField
{
    public string Name { get; init; } = "";
    /// <summary>Text written before this field (e.g. "-" or "_"). Null or empty for the first field.</summary>
    public string? Separator { get; init; }
    /// <summary>Code lists (keys under "codes" in the project profile) whose codes are allowed here.</summary>
    public List<string>? CodeLists { get; init; }
    /// <summary>Allowed values written directly in the standard (e.g. ["S0","S1"]).</summary>
    public List<string>? Values { get; init; }
    /// <summary>Regex for free-text fields (without ^ and $), e.g. "[A-Z][A-Za-z0-9]*" for PascalCase.</summary>
    public string? Pattern { get; init; }
    /// <summary>Name of an earlier field whose code picks the code list for this one (e.g. Category depends on Discipline).</summary>
    public string? DependsOn { get; init; }
    /// <summary>Earlier field code -> code list key, used with DependsOn.</summary>
    public Dictionary<string, string>? CodeListByValue { get; init; }
    public bool Optional { get; init; }
    /// <summary>Value written when the field does not apply (e.g. "n/a" means the field is left out, "ZZ" or "XX" is written).</summary>
    public string? NotApplicable { get; init; }
    public string? Description { get; init; }
}

/// <summary>
/// A naming convention read from a client standard (BEP table, naming-convention workbook...).
/// It produces the regex the checker tests names with, the template shown in suggested fixes,
/// and a per-field diagnosis that explains what is wrong with a name and proposes a corrected one.
/// </summary>
public sealed record NamingScheme
{
    public string Name { get; init; } = "";
    /// <summary>What the scheme names: "Revit family", "Civil 3D object", "model file", "material"...</summary>
    public List<string>? AppliesTo { get; init; }
    public List<NamingField> Fields { get; init; } = [];
    public int? MaxLength { get; init; }
    /// <summary>Regex character class for the whole name, e.g. "[A-Za-z0-9_-]".</summary>
    public string? AllowedCharacters { get; init; }
    public List<string>? Examples { get; init; }
    public string? Notes { get; init; }

    public string ToTemplate()
    {
        var sb = new StringBuilder();
        foreach (var f in Fields)
        {
            var part = $"{f.Separator}{{{f.Name}}}";
            sb.Append(f.Optional ? $"[{part}]" : part);
        }
        return sb.ToString();
    }

    /// <summary>Anchored regex for the whole name. Code-list fields become an alternation of their codes.</summary>
    public string ToRegex(ICodeLists codes)
    {
        var sb = new StringBuilder("^");
        if (MaxLength is int max) sb.Append($"(?=.{{1,{max}}}$)");
        foreach (var f in Fields)
        {
            var body = $"{Regex.Escape(f.Separator ?? "")}{FieldRegex(f, codes, null)}";
            sb.Append(f.Optional ? $"(?:{body})?" : body);
        }
        sb.Append('$');
        return sb.ToString();
    }

    internal static string FieldRegex(NamingField f, ICodeLists codes, IReadOnlyCollection<string>? allowed)
    {
        var values = allowed ?? AllowedValues(f, codes, null);
        if (values.Count > 0)
            return "(?:" + string.Join("|", values.OrderByDescending(v => v.Length).ThenBy(v => v, StringComparer.Ordinal).Select(Regex.Escape)) + ")";
        return string.IsNullOrEmpty(f.Pattern) ? "[A-Za-z0-9]+" : $"(?:{f.Pattern})";
    }

    /// <summary>Codes allowed in a field; with a known earlier code, only the dependent list.</summary>
    internal static IReadOnlyCollection<string> AllowedValues(NamingField f, ICodeLists codes, string? dependsOnCode)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (f.Values is { } v) set.UnionWith(v);
        if (dependsOnCode is not null && f.CodeListByValue is { } map && map.TryGetValue(dependsOnCode, out var oneList))
        {
            set.UnionWith(codes.Codes(oneList).Keys);
            return set;
        }
        foreach (var list in (f.CodeLists ?? []).Concat(f.CodeListByValue?.Values ?? Enumerable.Empty<string>()).Distinct())
            set.UnionWith(codes.Codes(list).Keys);
        if (f.NotApplicable is { Length: > 0 } na && na != "n/a" && set.Count > 0) set.Add(na);
        return set;
    }

    /// <summary>Checks a name field by field and suggests a corrected name.</summary>
    public NameDiagnosis Diagnose(string name, ICodeLists codes)
    {
        // Optional fields make a name ambiguous ("FP-APP-GateValve": is GateValve a sub-category or the descriptor?).
        // Try the name with and without each optional field and keep the reading with the fewest problems.
        var optional = Enumerable.Range(0, Fields.Count).Where(i => Fields[i].Optional).Take(4).ToList();
        NameDiagnosis? best = null;
        for (int mask = 0; mask < 1 << optional.Count; mask++)
        {
            var dropped = optional.Where((_, b) => (mask & (1 << b)) != 0).ToHashSet();
            var variant = this with { Fields = Fields.Select((f, i) => dropped.Contains(i) ? null : f with { Optional = false }).Where(f => f is not null).Select(f => f!).ToList() };
            var d = variant.DiagnoseExact(name, codes);
            // Report skipped optional fields as empty but fine.
            var fields = Fields.Select(f => d.Fields.FirstOrDefault(r => r.Field.Name == f.Name) is { } r ? r with { Field = f } : new FieldResult(f, null, true, null, null)).ToList();
            d = d with { Fields = fields };
            if (best is null || d.Problems.Count < best.Problems.Count) best = d;
            if (d.Ok) break;
        }
        return best ?? DiagnoseExact(name, codes);
    }

    private NameDiagnosis DiagnoseExact(string name, ICodeLists codes)
    {
        var problems = new List<string>();
        var parts = new List<FieldResult>();

        var cleaned = name.Trim();
        if (MaxLength is int max && cleaned.Length > max) problems.Add($"Name is {cleaned.Length} characters; the limit is {max}.");
        if (AllowedCharacters is { Length: > 0 } chars)
        {
            var bad = cleaned.Where(c => !Regex.IsMatch(c.ToString(), chars)).Distinct().ToList();
            if (bad.Count > 0) problems.Add("Not allowed characters: " + string.Join(" ", bad.Select(c => c == ' ' ? "(space)" : c.ToString())));
        }

        // Split on the scheme's separators, in order. Separators can repeat (e.g. "-" between several fields),
        // so each field takes text up to the next field's separator.
        int pos = 0;
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Fields.Count; i++)
        {
            var f = Fields[i];
            var sep = f.Separator ?? "";
            if (sep.Length > 0)
            {
                if (NextSeparatorAt(cleaned, pos, sep)) pos += sep.Length;
                else if (f.Optional) { parts.Add(new(f, null, true, null, null)); continue; }
                else if (pos < cleaned.Length && "-_./ ".IndexOf(cleaned[pos]) >= 0)
                {
                    // Wrong separator: skip it so the field can still be diagnosed.
                    problems.Add($"'{f.Name}' should follow '{sep}', found '{cleaned[pos]}'.");
                    pos++;
                }
                else if (pos < cleaned.Length) problems.Add($"Missing '{sep}' before '{f.Name}'.");
            }

            var nextSep = Fields.Skip(i + 1).Select(n => n.Separator).FirstOrDefault(s => !string.IsNullOrEmpty(s));
            string value;
            if (pos >= cleaned.Length) value = "";
            else
            {
                var dependsCode = f.DependsOn is { } d && known.TryGetValue(d, out var dv) ? dv : null;
                var allowed = AllowedValues(f, codes, dependsCode);
                // Prefer the longest allowed code that sits at this position and is followed by a separator or the end.
                // A field glued to the next one (no separator, e.g. WBS code + lifecycle letter) ends wherever its code or pattern ends.
                bool adjacent = i < Fields.Count - 1 && string.IsNullOrEmpty(Fields[i + 1].Separator);
                var codeHit = allowed.Where(a => string.CompareOrdinal(cleaned, pos, a, 0, a.Length) == 0 &&
                                                 (adjacent || pos + a.Length == cleaned.Length || "-_./ ".IndexOf(cleaned[pos + a.Length]) >= 0))
                                     .OrderByDescending(a => a.Length).FirstOrDefault();
                Match? patternHit = codeHit is null && !string.IsNullOrEmpty(f.Pattern) && i < Fields.Count - 1
                    ? Regex.Match(cleaned.Substring(pos), $"^(?:{f.Pattern})") : null;
                if (codeHit is not null) value = codeHit;
                else if (patternHit is { Success: true, Length: > 0 } ph &&
                         (adjacent || nextSep is not null && NextSeparatorAt(cleaned, pos + ph.Length, nextSep) ||
                          // A wrong separator (JCB_UTI_... for JCB-UTI-...) still ends the field; the next field reports it.
                          nextSep is not null && pos + ph.Length < cleaned.Length && "-_./ ".IndexOf(cleaned[pos + ph.Length]) >= 0 &&
                          cleaned.IndexOf(nextSep, pos, StringComparison.Ordinal) != pos + ph.Length))
                    value = ph.Value;
                else if (adjacent && allowed.Count > 0 && allowed.Select(a => a.Length).Distinct().Count() == 1 &&
                         pos + allowed.First().Length < cleaned.Length)
                    // Fixed-width codes glued to the next field: a wrong code still has the code's width.
                    value = cleaned.Substring(pos, allowed.First().Length);
                else
                {
                    int end = i == Fields.Count - 1 || nextSep is null ? cleaned.Length : FindSeparator(cleaned, pos, nextSep);
                    value = cleaned.Substring(pos, end - pos);
                }
            }
            pos += value.Length;
            parts.Add(Check(f, value, codes, known));
            if (value.Length > 0) known[f.Name] = value;
        }
        if (pos < cleaned.Length && Fields.Count > 0)
        {
            // Extra text: allowed only when the last field is free text (it already took it), otherwise report it.
            problems.Add($"Unexpected text at the end: '{cleaned.Substring(pos)}'.");
        }

        problems.InsertRange(0, parts.Where(p => !p.Ok).Select(p => p.Problem!));
        var suggested = BuildSuggestion(parts, cleaned);
        bool ok = problems.Count == 0;
        return new NameDiagnosis(name, ok, problems, parts, ok ? null : suggested);
    }

    private static bool NextSeparatorAt(string s, int pos, string sep) => pos < s.Length && s.Substring(pos).StartsWith(sep, StringComparison.Ordinal);

    private static int FindSeparator(string s, int from, string sep)
    {
        var idx = s.IndexOf(sep, from, StringComparison.Ordinal);
        return idx < 0 ? s.Length : idx;
    }

    private FieldResult Check(NamingField f, string value, ICodeLists codes, Dictionary<string, string> known)
    {
        if (value.Length == 0)
            return f.Optional ? new(f, null, true, null, null) : new(f, value, false, $"'{f.Name}' is missing.", Placeholder(f));

        // "n/a" in the standard means "leave the field out", not "write n/a".
        if (string.Equals(f.NotApplicable, "n/a", StringComparison.OrdinalIgnoreCase) && string.Equals(value, "n/a", StringComparison.OrdinalIgnoreCase))
            return new(f, value, false, $"Leave '{f.Name}' out when it does not apply; do not write '{value}'.", "");

        var dependsCode = f.DependsOn is { } d && known.TryGetValue(d, out var dv) ? dv : null;
        var allowed = AllowedValues(f, codes, dependsCode);
        if (allowed.Count > 0)
        {
            if (allowed.Contains(value)) return new(f, value, true, null, null);
            var suggestion = ClosestCode(value, f, codes, dependsCode, allowed);
            var listNote = dependsCode is not null && f.CodeListByValue?.ContainsKey(dependsCode) == true ? $" for {f.DependsOn} {dependsCode}" : "";
            return new(f, value, false, $"'{value}' is not a valid {f.Name} code{listNote}.", suggestion);
        }

        if (!string.IsNullOrEmpty(f.Pattern) && !Regex.IsMatch(value, $"^(?:{f.Pattern})$"))
            return new(f, value, false, $"'{value}' does not match the {f.Name} format{(f.Description is { } desc ? $" ({desc})" : "")}.", ToPascal(value));
        return new(f, value, true, null, null);
    }

    /// <summary>Closest code by spelling, or the code whose meaning matches the text (e.g. "Pipe" -> "PIP").</summary>
    private static string? ClosestCode(string value, NamingField f, ICodeLists codes, string? dependsCode, IReadOnlyCollection<string> allowed)
    {
        var upper = value.ToUpperInvariant();
        var exactCase = allowed.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase));
        if (exactCase is not null) return exactCase;

        var lists = dependsCode is not null && f.CodeListByValue?.TryGetValue(dependsCode, out var one) == true
            ? [one!]
            : (f.CodeLists ?? []).Concat(f.CodeListByValue?.Values ?? Enumerable.Empty<string>()).Distinct().ToList();
        foreach (var list in lists)
            foreach (var kv in codes.Codes(list))
                if (Normalize(kv.Value) == Normalize(value)) return kv.Key;

        var best = allowed.Select(a => (a, d: Levenshtein(upper, a.ToUpperInvariant()))).OrderBy(t => t.d).ThenBy(t => t.a.Length).FirstOrDefault();
        // Long codes (WBS numbers, contract codes) only get a suggestion for a typo or two, not a different code.
        return best.a is not null && best.d <= Math.Max(1, Math.Min(2, best.a.Length / 2)) ? best.a : null;
    }

    private static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string Placeholder(NamingField f) => $"<{f.Name}>";

    private string BuildSuggestion(List<FieldResult> parts, string original)
    {
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            if (p.Value is null && p.Field.Optional) continue;
            if (!p.Ok && p.Suggestion == "") continue;   // suggestion is to drop the field
            sb.Append(p.Field.Separator);
            // A "suggestion" that is the same wrong value is no suggestion: leave a placeholder to fill in.
            sb.Append(p.Ok ? p.Value : p.Suggestion is { } sug && sug != p.Value ? sug : Placeholder(p.Field));
        }
        var s = sb.ToString();
        if (AllowedCharacters is { Length: > 0 } chars)
            s = new string(s.Where(c => c == '<' || c == '>' || Regex.IsMatch(c.ToString(), chars)).ToArray());
        if (MaxLength is int max && s.Length > max && !s.Contains('<')) s = s.Substring(0, max);
        return s.Length == 0 ? original : s;
    }

    /// <summary>"pipe network structure" / "pipe_network" -> "PipeNetworkStructure".</summary>
    public static string ToPascal(string text)
    {
        var words = Regex.Split(text.Trim(), "[^A-Za-z0-9]+").Where(w => w.Length > 0);
        return string.Concat(words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
    }

    private static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}

public sealed record FieldResult(NamingField Field, string? Value, bool Ok, string? Problem, string? Suggestion);

public sealed record NameDiagnosis(string Name, bool Ok, List<string> Problems, List<FieldResult> Fields, string? SuggestedName);

/// <summary>Code lists available to naming schemes (usually the "codes" section of the project profile).</summary>
public interface ICodeLists
{
    /// <summary>code -> meaning for a list key; empty when the list is unknown.</summary>
    IReadOnlyDictionary<string, string> Codes(string listKey);
}

public sealed class DictionaryCodeLists(Dictionary<string, Dictionary<string, string>> lists) : ICodeLists
{
    private static readonly Dictionary<string, string> Empty = new();
    public IReadOnlyDictionary<string, string> Codes(string listKey) => lists.TryGetValue(listKey, out var l) ? l : Empty;
}
