using System.Text.RegularExpressions;

namespace BimChecker.Core.Review;

/// <summary>
/// What a comment line is about, worked out from its words alone, so a comment of an earlier review (any version since
/// 10.0, which kept only the words) can be found again in a later one. The same finding with other counts, examples or
/// values gives the same key. A line whose kind is not recognised gets a key from its first sentence and is "not known":
/// such a line of an older version is never called fixed, only "not found again".
/// </summary>
public static class LineKeys
{
    public const string Splash = "Splash screen", Model = "Model", Graphical = "Graphical", NonGraphical = "Non-graphical", Drawing = "Drawing";
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The key of a line of this part of the review.</summary>
    /// <param name="known">True when the line is one of the kinds the checker writes in fixed words.</param>
    public static string Of(string part, string text, out bool known)
    {
        var kind = Kind(part, (text ?? "").Trim());
        known = kind is not null;
        return part + ": " + (kind ?? Signature(text ?? ""));
    }

    public static string Of(string part, string text) => Of(part, text, out _);

    private static string? Kind(string part, string t)
    {
        switch (part)
        {
            case FolderReview.StagePart: return "design stage";
            case Splash:
                if (Regex.IsMatch(t, @"not found in the|is not in the \w+,? so its values", I)) return "not in the register";
                if (Regex.IsMatch(t, @"values? (does|do) not match the", I)) return "wrong values";
                if (Regex.IsMatch(t, @"values? (is|are) not filled in", I)) return "empty values";
                return null;
            case Model:
                if (Regex.IsMatch(t, @"^(one|\d+) of (one|\d+) objects? (does|do) not follow", I)) return "object names";
                if (Regex.IsMatch(t, @"unused items? needs? to be purged", I)) return "unused items";
                if (Regex.IsMatch(t, @"layer names? (does|do) not follow the layer guide", I)) return "layer names";
                return null;
            case Graphical:
                foreach (var (id, pattern) in GraphicalKinds.Value) if (pattern.IsMatch(t)) return id;
                return Regex.Match(t, @"^(.{3,80}?): \d+, e\.g\. ") is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
            case NonGraphical:
                if (Regex.Match(t, @"^(IFC entity, IFC enumeration and clash test code|COBie values|Uniclass codes and titles) (is|are) not filled in", I) is { Success: true } f) return "not filled in, " + f.Groups[1].Value.ToLowerInvariant();
                if (t.IndexOf("small spelling difference in its title", StringComparison.OrdinalIgnoreCase) >= 0) return "title spelling";
                if (Regex.IsMatch(t, @"code or title that is not the one in the", I)) return "other code or title";
                return null;
            case Drawing: return DrawingKind(t);
            case DrawingMatch.DrawingMatchOutput.Part:
                // "Drawing against model X, No. 3 on the marked PDF (team to confirm): the finding": the number of the mark is not part of it.
                var own = Regex.Replace(t, @"^Drawing against model .+?, No\. \d+ on the marked PDF(?: \(team to confirm\))?: ", "", I);
                return own.Length < t.Length ? Signature(own) : null;
            default: return null;
        }
    }

    /// <summary>The kinds of the graphical part, from the checker's own sentences: the words before the first name.</summary>
    private static readonly Lazy<List<(string Id, Regex Pattern)>> GraphicalKinds = new(() =>
    {
        var list = new List<(string, Regex)>();
        foreach (var (id, one, more) in AccSummary.GraphicalPhrases)
            foreach (var phrase in new[] { one, more })
            {
                int cut = new[] { "{a}", "{b}", "{p}" }.Select(p => phrase.IndexOf(p, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(phrase.Length).Min();
                var head = phrase.Substring(0, cut).TrimEnd(' ', '.');
                if (head.Length < 8) continue;
                list.Add((id.ToLowerInvariant(), new Regex("^" + Regex.Escape(head).Replace(@"\{n}", @"\d+"), I)));
            }
        // The longest first: "One pipe has no structure" must not be taken by a shorter start.
        return list.OrderByDescending(x => x.Item2.ToString().Length).ToList();
    });

    private static readonly string[] Labels = ["drawing number", "title", "document status", "project stage", "package number", "revision", "sheet number", "scale", "original size",
        "drawn by name", "checked by name", "approved by name", "drawn date", "checked date", "approved date"];

    /// <summary>The kind of a line of the drawing check (title block and layers), from the sentences of <see cref="Drawings.DrawingComment"/>.</summary>
    private static string? DrawingKind(string t)
    {
        bool Has(string pattern) => Regex.IsMatch(t, pattern, I);
        string? Label(string pattern) => Regex.Match(t, pattern, I) is { Success: true } m && Labels.Contains(m.Groups[1].Value.ToLowerInvariant()) ? m.Groups[1].Value.ToLowerInvariant() : null;

        if (Has(@"^Please check the (DWG|PDF), I couldn't read its title block")) return "not read";
        if (Has(@"can't find this number in the|drawing number is not in the|not found in the")) return "not in the register";
        if (Label(@"^DWG and PDF don't match on the (.+?):") is { } a) return "DWG and PDF differ, " + a;
        if (Label(@"^(?:The|Please check the) (.+?),? (?:it )?is .+ in the DWG but .+ on the PDF") is { } b) return "DWG and PDF differ, " + b;
        if (Has(@"^The (DWG|PDF) is missing, please upload|^I only have the (DWG|PDF) for this one")) return "file missing";
        if (Has(@"^In the \w+ for package .+ no DWG or PDF|couldn't find a DWG or PDF|can't find the DWG or the PDF")) return "file missing";
        if (Has(@"^The (DWG and PDF are|DWG is|PDF is) named .+ please rename to|^File name should be")) return "file name";
        if (Has(@"^In the revision table the latest row has no")) return "revision table row";
        if (Has(@"not filled in yet in the title block|^Please fill in .+ in the title block")) return "sign-off";
        if (Has(@"^The title is over the|^This title line is too long|^The title line "".*"" has|title lines are over the")) return "title length";
        if (Has(@"doesn't follow the layer naming guide|layers don't follow the layer naming guide|^Please correct the layer names")) return "layers";
        if (Has(@"^Please check the project stage wording")) return "project stage";
        if (Has(@"^Please check the scale, the title block says")) return "scale of the viewport";
        if (Has(@"^Please check the xrefs?,")) return "xrefs";
        if (Has(@"^The title doesn't match the|^Please update the title")) return "title";
        if (Has(@"^(The|Please change the) (revision \(title block and revision table\)|latest row in the revision table)")) return "revision";
        if (Label(@"^(?:The|Please change the) (.+?)(?: in the (?:DWG|PDF))? (?:is|shows|from) ") is { } c) return c is "drawn by name" or "checked by name" or "approved by name" or "drawn date" or "checked date" or "approved date" ? "sign-off" : c;
        return null;
    }

    /// <summary>Numbers that are values become "#"; numbers that are part of a name (MH-20, 55001-2) stay.</summary>
    public static string Mask(string text) => Regex.Replace(text, @"(?<![\w\-.])[-+]?\d+(?:[.,]\d+)*(?![\w\-]|\.\d)", "#");

    /// <summary>The first sentence of a line, in small letters, with its values masked: the same finding with other values reads the same.</summary>
    public static string Signature(string text)
    {
        var s = Regex.Replace(Mask(text.Trim()), @"\s+", " ").ToLowerInvariant();
        foreach (var stop in new[] { ", e.g.", ": ", ". ", "; " })
            if (s.IndexOf(stop, StringComparison.Ordinal) is var i and > 12) s = s.Substring(0, i);
        return (s.Length > 140 ? s.Substring(0, 140) : s).TrimEnd('.', ' ', ':');
    }

    /// <summary>For "are the words the same": small letters, single spaces, no full stop at the end.</summary>
    public static string Normal(string? text) => Regex.Replace((text ?? "").Trim(), @"\s+", " ").TrimEnd('.').ToLowerInvariant();
}
