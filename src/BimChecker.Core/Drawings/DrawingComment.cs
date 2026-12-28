using System.Text.RegularExpressions;

namespace BimChecker.Core.Drawings;

/// <summary>
/// Turns a drawing's findings into the short comment a reviewer would type in ACC: plain text, most important first,
/// what is there and what it should be, and "please check" for what is not certain. No rule numbers, no scores.
/// The wording changes from drawing to drawing (always the same for the same drawing), so a review does not read as a
/// list of template lines. No AI. The person reads and edits it before pasting.
/// </summary>
public static class DrawingComment
{
    public static string Write(DrawingResult d, string register)
    {
        var w = new Writer(d.Number, register);
        if (d.OnlyInRegister)
            return w.Pick($"This drawing is in the {register} but I can't find the DWG or the PDF. Is it still to come?",
                          $"I couldn't find a DWG or PDF for this one, but it is listed in the {register}. Please confirm if it is part of this submission.");
        var must = Must(d, w);
        var check = Check(d, w);
        if (must.Count == 0 && check.Count == 0)
            return d.Notes.Count > 0 ? "" : w.Pick("Checked, no comments from my side.", "All good on this one, no comments.", "Reviewed the title block and layers, no comments.");

        var please = check.Count == 0 ? null : check.Count == 1
            ? w.Pick("Please check {0}.", "Can you please check {0}?", "Please have a look at {0}.").Replace("{0}", check[0])
            : w.Pick("Please also check:", "A few things to check on your side:", "Can you please check:");
        if (must.Count == 0 && check.Count > 1) please = w.Pick("Please check:", "Nothing major, just please check:", "Can you please check:");

        // One or two points read as a sentence or two; more are easier to follow as a list.
        if (must.Count + check.Count <= 2 && check.Count <= 1)
            return string.Join(" ", must.Append(please).Where(x => x is not null));
        var lines = new List<string>();
        if (must.Count == 1) lines.Add(must[0]);
        else if (must.Count > 1)
        {
            lines.Add(w.Pick("Please update the following:", "Some points to fix before we can accept this one:", "Comments on this drawing:", "Please correct these points:"));
            lines.AddRange(must.Select(m => "- " + m));
        }
        if (check.Count == 1) lines.Add(please!);
        else if (check.Count > 1) { lines.Add(please!); lines.AddRange(check.Select(c => "- " + Capital(c))); }
        return string.Join("\r\n", lines);
    }

    /// <summary>The same points one by one, each a full sentence that stands on its own: the folder check's tick list.</summary>
    public static List<string> Points(DrawingResult d, string register)
    {
        var w = new Writer(d.Number, register) { EachAlone = true };
        return [.. Must(d, w), .. Check(d, w).Select(c => $"Please check {c}{(c.EndsWith(".") ? "" : ".")}")];
    }

    private sealed class Writer
    {
        /// <summary>Each sentence can be used without the others, so each says what it is compared with.</summary>
        public bool EachAlone;
        private uint _seed = 17;
        private bool _saidRegister;
        public string Register { get; }
        public Writer(string number, string register) { Register = register; foreach (var ch in number) _seed = _seed * 31 + ch; }
        /// <summary>One of the wordings: fixed for a drawing, different along its comment and between drawings.</summary>
        public string Pick(params string[] options) { _seed = _seed * 1103515245 + 12345; return options[(int)((_seed >> 16) % (uint)options.Length)]; }
        /// <summary>" as per the MIDP" the first time only.</summary>
        public string AsPer() { if (_saidRegister && !EachAlone) return ""; _saidRegister = true; return $" as per the {Register}"; }
        public void Said() => _saidRegister = true;
    }

    // ---------------- certain ----------------

    private static List<string> Must(DrawingResult d, Writer w)
    {
        var list = new List<string>();
        var left = d.Findings.Where(f => !f.ForReview).ToList();
        List<DrawingFinding> Take(params DrawingTopic[] topics) { var t = left.Where(f => topics.Contains(f.Topic)).ToList(); foreach (var f in t) left.Remove(f); return t; }

        if (Take(DrawingTopic.NotInRegister).Count > 0)
            list.Add(w.Pick($"I can't find this number in the {w.Register}. Please check the number, or have the drawing added to the {w.Register}.",
                            $"This drawing number is not in the {w.Register}, please check it or add it there."));

        // The revision box and the revision table usually go wrong together: say it once.
        var rev = Take(DrawingTopic.Revision);
        foreach (var g in rev.GroupBy(f => (N(f.Found), N(f.Expected))))
        {
            var f = g.First();
            var box = g.Any(x => x.Label == "revision"); var table = g.Any(x => x.Label != "revision");
            list.Add(Field(w, f, box && table ? "revision (title block and revision table)" : box ? "revision" : "latest row in the revision table", Where(g, d)));
        }
        foreach (var f in Take(DrawingTopic.Number, DrawingTopic.Title, DrawingTopic.Status, DrawingTopic.Stage, DrawingTopic.Package)) list.Add(Field(w, f, f.Label, Where([f], d)));

        foreach (var f in Take(DrawingTopic.Mismatch))
        {
            var should = string.IsNullOrEmpty(f.Expected) ? "" : N(f.Expected) == N(f.Found) ? " The DWG is right, so please replot the PDF."
                : N(f.Expected) == N(f.FoundInPdf) ? " The PDF is right, so please update the DWG." : $" It should be {V(f.Expected)}{w.AsPer()}.";
            list.Add(w.Pick($"The {f.Label} is {V(f.Found)} in the DWG but {V(f.FoundInPdf)} on the PDF.", $"DWG and PDF don't match on the {f.Label}: {V(f.Found)} in the DWG, {V(f.FoundInPdf)} on the PDF.") + should);
        }
        foreach (var f in Take(DrawingTopic.MissingFile))
            list.Add(w.Pick($"The {f.Label} is missing, please upload it.", $"I only have the {(f.Label == "DWG" ? "PDF" : "DWG")} for this one, please add the {f.Label} as well."));
        foreach (var f in Take(DrawingTopic.FileName))
            list.Add(w.Pick($"The {Files(f)} named {f.Found}, please rename to {f.Expected}.", $"File name should be {f.Expected}, at the moment the {Files(f)} called {f.Found}."));

        var row = Take(DrawingTopic.RevisionRow).Select(f => f.Label).Distinct().ToList();
        if (row.Count > 0) list.Add($"In the revision table the latest row has no {And(row, "or")}, please fill {(row.Count == 1 ? "it" : "them")} in.");
        var sign = Take(DrawingTopic.SignOff).Select(f => f.Label).Distinct().ToList();
        if (sign.Count > 0) list.Add(w.Pick($"{Capital(And(sign))} {(sign.Count == 1 ? "is" : "are")} not filled in yet in the title block.", $"Please fill in {And(sign)} in the title block."));

        foreach (var f in Take(DrawingTopic.Scale))
            list.Add(Empty(f) ? f.Expected is null ? "The scale is empty, please add it (or AS SHOWN / NTS)." : $"The scale is empty, it should be {f.Expected}{w.AsPer()}." : $"The scale is written as {V(f.Found)}, {(f.Expected is null ? "please use the normal format (1:500, AS SHOWN or NTS)" : $"it should be {f.Expected}{w.AsPer()}")}.");
        foreach (var f in Take(DrawingTopic.SheetNumber))
            list.Add(Empty(f) ? "The sheet number is empty, it should read like 1 OF 1." : $"The sheet number shows {V(f.Found)}, it should be written like 1 OF 2.");
        foreach (var f in Take(DrawingTopic.Size))
            list.Add(Empty(f) ? $"The original size is empty{(f.Expected is null ? "" : $", it should be {f.Expected}")}." : $"The original size shows {V(f.Found)}{(f.Expected is null ? "" : $", it should be {f.Expected}")}.");
        var longLines = Take(DrawingTopic.TitleLength);
        if (longLines.Count > 0)
        {
            var items = longLines.SelectMany(f => f.Items ?? []).Distinct().ToList();
            var max = longLines[0].Expected;
            var split = longLines.Select(f => f.Split).FirstOrDefault(s => s is not null);
            if (split is not null)
                list.Add($"The title is over the {max} characters per line, please split it as: {string.Join(" / ", split.Select(l => $"\"{l}\""))}.");
            else if (items.Count == 1)
                list.Add(w.Pick($"This title line is too long ({items[0].Length} characters, the limit is {max}): \"{items[0]}\". Please split or shorten it.",
                                $"The title line \"{items[0]}\" has {items[0].Length} characters and the limit is {max}, please split it."));
            else list.Add($"{Capital(Count(items.Count))} title lines are over the {max} character limit, please split or shorten them: {string.Join("; ", items.Select(i => $"\"{i}\" ({i.Length})"))}.");
        }
        foreach (var f in Take(DrawingTopic.Layers))
        {
            var n = f.Items?.Count ?? 0;
            list.Add(n == 1 ? $"Layer {f.Items![0]} doesn't follow the layer naming guide, please correct it."
                : w.Pick($"{Capital(Count(n))} layers don't follow the layer naming guide, please correct them: {Some(f.Items!)}.", $"Please correct the layer names, {Count(n)} are not as per the layer guide: {Some(f.Items!)}."));
        }
        foreach (var f in left) list.Add(f.Problem);
        return list;
    }

    private static string Files(DrawingFinding f) => f.Source == "DWG and PDF" ? "DWG and PDF are" : f.Source + " is";

    /// <summary>"The revision shows AA, it should be AB as per the MIDP."</summary>
    private static string Field(Writer w, DrawingFinding f, string label, string where)
    {
        if (string.IsNullOrEmpty(f.Expected)) return Empty(f) ? $"The {label} is empty{where}." : f.Problem;
        if (Empty(f)) return $"The {label} is empty{where}, it should be {V(f.Expected)}{w.AsPer()}.";
        if (f.Topic == DrawingTopic.Title)
        {
            w.Said();
            return w.Pick($"The title doesn't match the {w.Register}{where}. It reads {V(f.Found)} and should be {V(f.Expected)}.",
                          $"Please update the title{where}. The {w.Register} has {V(f.Expected)}, the drawing says {V(f.Found)}.");
        }
        switch (w.Pick("a", "b", "c"))
        {
            case "a": return $"The {label} shows {V(f.Found)}{where}, it should be {V(f.Expected)}{w.AsPer()}.";
            case "b": var per = w.AsPer(); return per == "" ? $"The {label} is {V(f.Found)}{where} but should be {V(f.Expected)}." : $"The {label} is {V(f.Found)}{where} but the {w.Register} has {V(f.Expected)}.";
            default: return $"Please change the {label}{where} from {V(f.Found)} to {V(f.Expected)}{w.AsPer()}.";
        }
    }

    // ---------------- to check ----------------

    /// <summary>What to check, each written to follow "please check".</summary>
    private static List<string> Check(DrawingResult d, Writer w)
    {
        var list = new List<string>();
        foreach (var f in d.Findings.Where(f => f.ForReview))
            list.Add(f.Topic switch
            {
                DrawingTopic.Unreadable => $"the {f.Source}, I couldn't read its title block",
                DrawingTopic.Stage => $"the project stage wording, it says {V(f.Found)} and the {w.Register} has {V(f.Expected)}",
                DrawingTopic.Mismatch => $"the {f.Label}, it is {V(f.Found)} in the DWG but {V(f.FoundInPdf)} on the PDF (maybe the PDF needs a replot)",
                DrawingTopic.ViewportScale => $"the scale, the title block says {f.Found} but the main viewport is at {f.Expected}",
                DrawingTopic.Xrefs => f.Items!.Count == 1 ? $"the xref {f.Items[0]}, it can't be found" : $"the xrefs, {Count(f.Items.Count)} can't be found ({Some(f.Items)})",
                DrawingTopic.PlotStamp when f.Label == "path" => f.Found == "WIP" ? "the plot stamp, it prints a local path from a WIP folder" : "the plot stamp, it prints a path from a local computer",
                DrawingTopic.PlotStamp => $"the plot stamp, it shows the file {f.Found}",
                _ => Lower(f.Problem.TrimEnd('.')),
            });
        return list;
    }

    // ---------------- words ----------------

    /// <summary>" (PDF only)" when the drawing has both files and only one is wrong.</summary>
    private static string Where(IEnumerable<DrawingFinding> group, DrawingResult d)
    {
        if (d.DwgPath is null || d.PdfPath is null) return "";
        var sources = group.Select(f => f.Source).Distinct().ToList();
        return sources.Count == 1 && sources[0] is "DWG" or "PDF" ? $" in the {sources[0]}" : "";
    }

    private static bool Empty(DrawingFinding f) => string.IsNullOrWhiteSpace(f.Found);
    private static string N(string? s) => Registers.DocumentRegister.Normal(s);

    /// <summary>A value in a sentence: short codes as they are, longer texts in quotes.</summary>
    private static string V(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return "empty";
        var s = Regex.Replace(v!.Replace(" / ", " "), @"\s+", " ").Trim();
        return s.IndexOf(' ') >= 0 && s.Length > 12 ? "\"" + s + "\"" : s;
    }

    private static string And(List<string> items, string word = "and") =>
        items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " " + word + " " + items[items.Count - 1];

    /// <summary>The first few names, then how many more.</summary>
    private static string Some(List<string> items) => items.Count <= 5 ? string.Join(", ", items) : string.Join(", ", items.Take(4)) + $" and {items.Count - 4} more";

    private static string Count(int n) => n switch { 1 => "one", 2 => "two", 3 => "three", 4 => "four", 5 => "five", 6 => "six", 7 => "seven", 8 => "eight", 9 => "nine", _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    private static string Lower(string s) => s.Length > 1 && char.IsLower(s[1]) ? char.ToLowerInvariant(s[0]) + s.Substring(1) : s;
}
