using System.Text.Json;
using System.Text.RegularExpressions;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Review;

/// <summary>One comment of an earlier review of the same document, and what became of it.</summary>
public sealed class EarlierLine
{
    public string Part { get; set; } = "";
    /// <summary>The words as they were sent.</summary>
    public string Text { get; set; } = "";
    public string Status { get; set; } = "";
    /// <summary>Why it has this status: the reason it could not be checked, or which rule was corrected.</summary>
    public string? Note { get; set; }
    /// <summary>The finding as it reads now, for "still open" and "changed, still wrong".</summary>
    public string? Now { get; set; }
}

/// <summary>The earlier review a returned document is compared with.</summary>
public sealed class EarlierReview
{
    public DateTime At { get; set; }
    public string Version { get; set; } = "";
    /// <summary>The folder of that run, under the reviews folder.</summary>
    public string? Run { get; set; }
    public List<EarlierLine> Lines { get; set; } = [];

    public int Count(string status) => Lines.Count(l => l.Status == status);

    /// <summary>"2 still open, 1 changed, 3 fixed", in the order that matters.</summary>
    public string InShort()
    {
        var parts = new List<string>();
        foreach (var (status, word) in new[] { (CommentHistory.Open, "still open"), (CommentHistory.Changed, "changed, still wrong"), (CommentHistory.CouldNotCheck, "could not check"), (CommentHistory.NotFoundAgain, "to check by eye"), (CommentHistory.Fixed, "fixed"), (CommentHistory.Withdrawn, "withdrawn") })
            if (Count(status) is > 0 and var n) parts.Add($"{n} {word}");
        return string.Join(", ", parts);
    }
}

/// <summary>A check of an earlier version that was wrong and has been corrected: its findings are withdrawn, not "fixed".</summary>
public sealed class Correction
{
    /// <summary>Findings of versions before this one ("10.8").</summary>
    public string Before { get; set; } = "";
    /// <summary>The part of the review ("Drawing", "Model"), or empty for any.</summary>
    public string? Part { get; set; }
    /// <summary>A pattern the words of the old comment must match.</summary>
    public string Match { get; set; } = "";
    /// <summary>What was wrong with the check, in plain words.</summary>
    public string Reason { get; set; } = "";

    /// <summary>The corrections of a client, from "&lt;client&gt;.corrections.json" in the rules folder; none when there is no such file.</summary>
    public static List<Correction> Load(string rulesFolder, string client)
    {
        try
        {
            var path = Rules.RuleSetLoader.FilesIn(rulesFolder, "*.corrections.json").FirstOrDefault(f => ModelCheckSet.Word(f) == client);
            if (path is null) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("corrections", out var list) ? JsonSerializer.Deserialize<List<Correction>>(list.GetRawText(), ModelSnapshot.JsonOptions) ?? [] : [];
        }
        catch (Exception) { return []; }
    }
}

/// <summary>
/// The memory of the reviews. When a model or drawing comes back, the comments that were copied for it in the last
/// review are looked up by document number (revision and stage ending ignored) and each gets a status: fixed, still
/// open, changed but still wrong, could not check, or withdrawn because the checker's own rule was corrected. Only
/// copied comments are followed: what was not copied was not sent. Works on the runs kept in the reviews folder by every
/// version since 10.0; nothing else is stored.
/// </summary>
public static class CommentHistory
{
    public const string Fixed = "Fixed", Open = "Still open", Changed = "Changed, still wrong", CouldNotCheck = "Could not check",
        Withdrawn = "Withdrawn, our rule changed", NotFoundAgain = "Not found again, check by eye", New = "New", NotSent = "Seen before, not sent";

    /// <summary>The comment lines of an entry that were copied (sent): marked since 10.10, before that the lines found in the copied text.</summary>
    public static List<ReviewLine> Sent(ReviewEntry e)
    {
        if (e.Lines.Any(l => l.Sent)) return e.Lines.Where(l => l.Sent).ToList();
        if (e.Copied is not { Length: > 0 } copied) return [];
        return e.Lines.Where(l => l.Shown.Trim().Length > 0 && copied.IndexOf(l.Shown.Trim(), StringComparison.Ordinal) >= 0).ToList();
    }

    /// <summary>The document number in a file or drawing name, without revision or stage ending; the name itself when the project has no pattern.</summary>
    public static string Number(string name, ProjectProfile? profile)
    {
        const string key = "$profile.drawings.numberPattern";
        var stem = Regex.Replace(name.Trim(), @"\.(dwg|rvt|pdf)$", "", RegexOptions.IgnoreCase);
        if (profile?.HasValue(key) == true && Regex.Match(stem, profile.ResolveString(key)!, RegexOptions.IgnoreCase) is { Success: true } m) return m.Value.ToUpperInvariant();
        return stem.ToUpperInvariant();
    }

    private sealed record Source(ReviewEntry Entry, DateTime At, string Version, string? Run);

    /// <summary>
    /// Gives every entry of the run its history. Safe to call again: it starts from the runs on disk each time.
    /// </summary>
    /// <returns>How many documents have comments from an earlier review.</returns>
    public static int Apply(FolderReview run, string runsFolder, ProjectProfile? profile, IReadOnlyList<Correction>? corrections = null, Action<string>? log = null)
    {
        var sources = new List<Source>();
        foreach (var p in run.Past) sources.Add(new Source(p.Entry, p.At, p.Version, Path.GetFileName(run.Folder)));
        if (Directory.Exists(runsFolder))
            foreach (var d in Directory.GetDirectories(runsFolder))
            {
                if (string.Equals(Path.GetFullPath(d).TrimEnd('\\', '/'), Path.GetFullPath(run.Folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                FolderReview? old;
                try { old = FolderReview.Open(d); } catch (Exception ex) { log?.Invoke($"Comment history: {Path.GetFileName(d)} could not be read ({ex.Message})."); continue; }
                if (old is null || old.StartedAt >= run.StartedAt) continue;
                // A run of another client is another project. Runs before 10.10 do not say their client: they are taken.
                if (old.Client is { Length: > 0 } c && run.Client is { Length: > 0 } mine && !c.Equals(mine, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var e in old.Entries) sources.Add(new Source(e, e.CopiedAt ?? old.StartedAt, old.CheckerVersion, Path.GetFileName(d)));
                foreach (var p in old.Past) sources.Add(new Source(p.Entry, p.At, p.Version, Path.GetFileName(d)));
            }

        int with = 0;
        foreach (var e in run.Entries)
        {
            foreach (var l in e.Lines) { l.Key ??= LineKeys.Of(l.Part, l.Text); l.Since = null; l.Before = null; }
            e.Earlier = null;
            var number = Number(e.Name, profile);
            var last = sources.Where(s => s.Entry.Drawing == e.Drawing && Number(s.Entry.Name, profile) == number && Sent(s.Entry).Count > 0).OrderByDescending(s => s.At).FirstOrDefault();
            if (last is null) continue;
            with++;
            e.Earlier = Compare(e, last, corrections ?? []);
            log?.Invoke($"Comment history | {e.Name} | earlier review {last.At:yyyy-MM-dd HH:mm}, version {last.Version} | {e.Earlier.InShort()}");
        }
        return with;
    }

    private static EarlierReview Compare(ReviewEntry now, Source last, IReadOnlyList<Correction> corrections)
    {
        var review = new EarlierReview { At = last.At, Version = last.Version, Run = last.Run };
        var sent = Sent(last.Entry);
        bool sameVersion = last.Version == ToolVersion.Number;
        var free = now.Lines.Where(l => l.Finding).ToList();
        // First the comments that read exactly the same now, so two findings of the same kind are not crossed.
        var pairs = new List<(ReviewLine Old, ReviewLine? Now)>();
        foreach (var o in sent)
        {
            var same = free.FirstOrDefault(c => c.Part == o.Part && LineKeys.Normal(c.Text) == LineKeys.Normal(o.Text));
            if (same is not null) free.Remove(same);
            pairs.Add((o, same));
        }
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i].Now is not null) continue;
            var o = pairs[i].Old;
            var key = o.Key ?? LineKeys.Of(o.Part, o.Text);
            var match = free.FirstOrDefault(c => c.Key == key);
            if (match is not null) { free.Remove(match); pairs[i] = (o, match); }
        }

        foreach (var (o, c) in pairs)
        {
            var line = new EarlierLine { Part = o.Part, Text = o.Shown.Trim() };
            review.Lines.Add(line);
            if (c is not null)
            {
                bool same = LineKeys.Normal(c.Text) == LineKeys.Normal(o.Text);
                line.Status = c.Since = same ? Open : Changed;
                line.Now = c.Text;
                if (!same) c.Before = o.Text;
                continue;
            }
            var key = o.Key ?? LineKeys.Of(o.Part, o.Text, out _);
            LineKeys.Of(o.Part, o.Text, out bool known);
            if (corrections.FirstOrDefault(x => Applies(x, last.Version, o)) is { } fix) { line.Status = Withdrawn; line.Note = fix.Reason; }
            else if (WhyNotChecked(now, o, key) is { } why) { line.Status = CouldNotCheck; line.Note = Capital(why) + "."; }
            else if (!known && !sameVersion) { line.Status = NotFoundAgain; line.Note = $"This comment is not found again, but its words come from version {last.Version} and this kind of comment is not one the checker can follow between versions. Please look at it once."; }
            else line.Status = Fixed;
        }

        // What is found now and was not among the sent comments: new, or seen then and not sent.
        var notSent = last.Entry.Lines.Where(l => l.Finding && !sent.Contains(l)).ToList();
        foreach (var c in free)
        {
            bool seen = notSent.Any(o => o.Part == c.Part && (LineKeys.Normal(o.Text) == LineKeys.Normal(c.Text) || (o.Key ?? LineKeys.Of(o.Part, o.Text)) == c.Key));
            c.Since = seen ? NotSent : New;
        }
        return review;
    }

    private static bool Applies(Correction x, string version, ReviewLine o)
    {
        if (x.Match.Length == 0 || !Older(version, x.Before)) return false;
        if (x.Part is { Length: > 0 } part && !part.Equals(o.Part, StringComparison.OrdinalIgnoreCase)) return false;
        try { return Regex.IsMatch(o.Text, x.Match, RegexOptions.IgnoreCase) || Regex.IsMatch(o.Shown, x.Match, RegexOptions.IgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>"10.9" is older than "10.10": compared number by number.</summary>
    public static bool Older(string version, string than)
    {
        int[] Parts(string v) => Regex.Matches(v, @"\d+").Cast<Match>().Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToArray();
        int[] a = Parts(version), b = Parts(than);
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y) return x < y;
        }
        return false;
    }

    /// <summary>Why the check behind an earlier comment did not run this time, or null when it ran.</summary>
    private static string? WhyNotChecked(ReviewEntry now, ReviewLine o, string key)
    {
        string? Find(string k) => now.NotChecked.TryGetValue(k, out var why) ? why : null;
        if (Find("*") is { } all) return all;
        if (Find(o.Part + ": *") is { } part) return part;
        if (Find(key) is { } own) return own;
        if (o.Rule is { Length: > 0 } rule && Find(AccSummary.RuleKey(o.Part, rule)) is { } byRule) return byRule;
        return null;
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1).TrimEnd('.');
}
