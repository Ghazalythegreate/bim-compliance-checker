using System.Text.RegularExpressions;

namespace BimChecker.Core.Engine;

/// <summary>A plain text (not an attribute) on a layout: its words, its insertion point and its height.</summary>
public sealed record TextItem(string Text, double X, double Y, double Height);

/// <summary>
/// Turns plain texts on a splash screen / title block layout into fields, for values that are not attributes:
/// "PKG. B1_SB1_HYW_002" (label and value in one text) and "C3D VERSION" with "2024" written beside or under it.
/// </summary>
public static class LooseText
{
    private static readonly Regex Inline = new(@"^(?<label>[A-Za-z][A-Za-z0-9 ]{1,28}?)\s*[.:]\s*(?<value>\S.*)$", RegexOptions.Compiled);

    /// <summary>Label → value. A label already in <paramref name="existing"/> (an attribute of the same name) is left alone.</summary>
    public static Dictionary<string, string> Fields(IReadOnlyList<TextItem> texts, ICollection<string>? existing = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool Taken(string label) => result.ContainsKey(label) || (existing?.Contains(label) ?? false);
        var items = texts.Where(t => !string.IsNullOrWhiteSpace(t.Text)).Select(t => t with { Text = t.Text.Trim() }).ToList();
        var used = new HashSet<TextItem>();

        // 1. Label and value in one text: "PKG. B1_SB1_HYW_002", "C3D VERSION: 2024".
        foreach (var t in items)
        {
            var m = Inline.Match(t.Text);
            if (!m.Success) continue;
            var label = m.Groups["label"].Value.Trim().ToUpperInvariant();
            if (!LooksLikeLabel(label) || Taken(label)) continue;
            result[label] = m.Groups["value"].Value.Trim();
            used.Add(t);
        }

        // 2. A label alone, with its value the nearest text on its right on the same line, or else just under it.
        foreach (var t in items)
        {
            if (used.Contains(t)) continue;
            var label = t.Text.TrimEnd(':', '.', ' ').ToUpperInvariant();
            if (!LooksLikeLabel(label) || Taken(label)) continue;
            var h = Math.Max(t.Height, 1e-6);
            var right = items.Where(o => o != t && !used.Contains(o) && o.X > t.X && Math.Abs(o.Y - t.Y) <= 0.6 * Math.Max(h, o.Height) && o.X - t.X <= 25 * h)
                .OrderBy(o => o.X - t.X).FirstOrDefault();
            var below = right is null
                ? items.Where(o => o != t && !used.Contains(o) && o.Y < t.Y && t.Y - o.Y <= 3 * h && Math.Abs(o.X - t.X) <= 3 * h)
                    .OrderBy(o => t.Y - o.Y).FirstOrDefault()
                : null;
            var value = right ?? below;
            if (value is null || LooksLikeLabel(value.Text.ToUpperInvariant()) && !value.Text.Any(char.IsDigit)) continue;
            result[label] = value.Text;
            used.Add(t);
            used.Add(value);
        }
        return result;
    }

    /// <summary>Short, mostly letters, no lower case sentence: "C3D VERSION", "PKG", "PACKAGE NO".</summary>
    private static bool LooksLikeLabel(string s) =>
        s.Length is >= 2 and <= 30 && s.Count(char.IsLetter) >= 2 && s.Count(char.IsLetter) >= s.Count(char.IsDigit) * 2;
}
