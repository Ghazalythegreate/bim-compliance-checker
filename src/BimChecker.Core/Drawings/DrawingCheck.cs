using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Drawings;

/// <summary>What a finding is about. The order is the order of importance in lists and comments.</summary>
public enum DrawingTopic
{
    Unreadable, NotInRegister, Number, Revision, Title, Status, Stage, Package, Mismatch, MissingFile, FileName,
    RevisionRow, SignOff, Scale, SheetNumber, Size, TitleLength, Layers, ViewportScale, Xrefs, Other,
}

/// <summary>One thing found on one drawing.</summary>
public sealed class DrawingFinding
{
    public DrawingTopic Topic { get; set; }
    /// <summary>"DWG", "PDF" or "DWG and PDF".</summary>
    public string Source { get; set; } = "";
    /// <summary>The field in plain words: "revision", "checked date".</summary>
    public string Label { get; set; } = "";
    public string Problem { get; set; } = "";
    public string? Found { get; set; }
    public string? Expected { get; set; }
    /// <summary>For a DWG / PDF difference: what the PDF shows (Found is the DWG's value).</summary>
    public string? FoundInPdf { get; set; }
    /// <summary>A person should look at it; it is not certainly wrong.</summary>
    public bool ForReview { get; set; }
    /// <summary>Layer names, xref names or long title lines.</summary>
    public List<string>? Items { get; set; }
    /// <summary>A title over the limit: the lines it fits in.</summary>
    public List<string>? Split { get; set; }
    public string? RuleId { get; set; }
    /// <summary>Why the DWG's value may not be what people see on the sheet, or null when it is sure.</summary>
    public string? Unsure { get; set; }
    /// <summary>The title block attribute the finding is about (DRAWINGNUMBER), when there is one.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Tag { get; set; }
}

/// <summary>One drawing: its DWG and PDF, what was found, and the comment for ACC.</summary>
public sealed class DrawingResult
{
    public string Number { get; set; } = "";
    public string? Title { get; set; }
    public string? DwgPath { get; set; }
    public string? PdfPath { get; set; }
    /// <summary>In the register, but with no file in the folder.</summary>
    public bool OnlyInRegister { get; set; }
    public List<DrawingFinding> Findings { get; set; } = [];
    /// <summary>What could not be checked, and why.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>The comment to paste in ACC.</summary>
    public string Comment { get; set; } = "";
    /// <summary>
    /// The kinds of comment line (see <see cref="Review.LineKeys"/>) that could not be checked on this drawing, with the
    /// reason: a comment of an earlier review that is not found again is then "could not check", not "fixed". "*" = all.
    /// </summary>
    public Dictionary<string, string> NotChecked { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int Wrong => Findings.Count(f => !f.ForReview);
    public int ToCheck => Findings.Count(f => f.ForReview);
    public string Files => OnlyInRegister ? "none" : DwgPath is not null && PdfPath is not null ? "DWG + PDF" : DwgPath is not null ? "DWG only" : "PDF only";
    public string Status => Wrong > 0 ? "Fail" : ToCheck > 0 ? "Review" : Notes.Count > 0 ? "Partly checked" : "OK";
}

public sealed class DrawingCheckReport
{
    public const string Schema = "bimcheck.drawings/1";
    public DateTime RunAt { get; set; } = DateTime.Now;
    public string? Folder { get; set; }
    public string? Register { get; set; }
    public List<DrawingResult> Drawings { get; set; } = [];
    /// <summary>Files that are not drawings (no title block), such as xrefs in the same folder.</summary>
    public List<string> Skipped { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(new { schema = Schema, checkerVersion = ToolVersion.Number, runAt = RunAt, folder = Folder, register = Register, drawings = Drawings, skipped = Skipped },
        new JsonSerializerOptions(ModelSnapshot.JsonOptions) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } });

    /// <summary>Every comment, one after the other, each under its drawing number.</summary>
    public string AllComments() => string.Join("\r\n\r\n", Drawings.Where(d => d.Comment.Length > 0).Select(d => d.Number + "\r\n" + d.Comment));
}

/// <summary>
/// Checks issued drawings (DWG and PDF): each sheet's title block with the project's title block rules against its
/// register (MIDP) row, the DWG's layers, and six extra checks that can each be switched off.
/// No model checks: no Uniclass and no 3D elements. Read-only.
/// </summary>
public sealed class DrawingCheck
{
    /// <summary>The extra checks: id and the name shown to people.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> Extras = new[]
    {
        ("pairs", "DWG and PDF both there, with the same values"),
        ("filename", "File name is the MIDP number"),
        ("scale", "Scale matches the main viewport"),
        ("xrefs", "Missing xrefs"),
        ("register", "Drawings in the MIDP with no file in the folder"),
    };

    private readonly RuleSet _titleBlocks;
    private readonly RuleSet? _layers;
    private readonly ProjectProfile _profile;
    private readonly DocumentRegister? _register;
    private readonly HashSet<string> _off;
    private readonly string _reg;
    private readonly Regex? _number;

    /// <param name="titleBlockRules">The "titleblocks" rule set.</param>
    /// <param name="layerRules">A rule set that holds the layer rule (the "model" one); only its layer rules are used.</param>
    /// <param name="off">Ids of the <see cref="Extras"/> that are switched off.</param>
    public DrawingCheck(RuleSet titleBlockRules, RuleSet? layerRules, ProjectProfile profile, DocumentRegister? register, IEnumerable<string>? off = null)
    {
        _titleBlocks = titleBlockRules;
        _layers = layerRules is null ? null : layerRules with { Rules = layerRules.Rules.Where(r => r.Check is { Type: CheckTypes.PropertyInList, Target.Kind: "Layer" }).ToList() };
        _profile = profile;
        _register = register;
        _off = new HashSet<string>(off ?? [], StringComparer.OrdinalIgnoreCase);
        _reg = profile.HasValue("$profile.register.name") ? profile.ResolveString("$profile.register.name")! : "register";
        if (profile.HasValue("$profile.drawings.numberPattern")) _number = new Regex(profile.ResolveString("$profile.drawings.numberPattern")!, RegexOptions.IgnoreCase);
    }

    private bool On(string extra) => !_off.Contains(extra);

    /// <summary>One side of a drawing: a sheet and the file it is in.</summary>
    private sealed class Side
    {
        public DrawingFile File = null!;
        public DrawingSheet? Sheet;
        /// <summary>The file has several sheets, each its own drawing.</summary>
        public bool Shared;
        public bool First;
        public SnapshotElement? Block => Sheet?.TitleBlock;
    }

    private sealed class Drawing
    {
        public string Number = "";
        public Side? Dwg, Pdf;
        public Dictionary<string, string>? Row;
    }

    public DrawingCheckReport Run(IReadOnlyList<DrawingFile> files, string? folder = null)
    {
        var report = new DrawingCheckReport { Folder = folder, Register = _register?.ToString() };
        var drawings = Group(files, report);
        foreach (var d in drawings) report.Drawings.Add(Check(d));
        if (On("register") && _register is not null) report.Drawings.AddRange(MissingFromFolder(drawings));
        foreach (var d in report.Drawings) d.Comment = DrawingComment.Write(d, _reg);
        report.Drawings = report.Drawings.OrderBy(d => d.OnlyInRegister).ThenBy(d => d.Number, StringComparer.OrdinalIgnoreCase).ToList();
        return report;
    }

    // ---------------- which files belong together ----------------

    private List<Drawing> Group(IReadOnlyList<DrawingFile> files, DrawingCheckReport report)
    {
        var list = new List<Drawing>();
        foreach (var file in files.OrderBy(f => f.IsPdf).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var sheets = file.Sheets.Where(s => s.TitleBlock is not null).ToList();
            if (sheets.Count == 0)
            {
                // A DWG without a title block next to the drawings is normally an xref. A PDF, or a file named as a drawing, is not.
                if (!file.IsPdf && file.Error is null && Base(file.Name) is null) { report.Skipped.Add(file.Path + ": no title block in it."); continue; }
                Place(new Side { File = file, Sheet = file.Sheets.FirstOrDefault(), First = true }, Base(file.Name) ?? file.Name);
                continue;
            }
            for (int i = 0; i < sheets.Count; i++)
            {
                var side = new Side { File = file, Sheet = sheets[i], Shared = sheets.Count > 1, First = i == 0 };
                var written = Value(sheets[i].TitleBlock!, "drawingNumber");
                // One sheet: the file name says which drawing it should be. Several: only the sheets themselves can.
                var number = !side.Shared ? Base(file.Name) ?? Base(written)
                    : NotSure(sheets[i].TitleBlock, "drawingNumber") is null ? Base(written) : Base(sheets[i].Name) ?? Base(written);
                Place(side, number ?? (side.Shared ? file.Name + " " + sheets[i].Name : file.Name));
            }
        }
        return list;

        void Place(Side side, string number)
        {
            var key = DocumentRegister.Normal(number);
            var d = list.FirstOrDefault(x => DocumentRegister.Normal(x.Number) == key && (side.File.IsPdf ? x.Pdf : x.Dwg) is null);
            if (d is null) list.Add(d = new Drawing { Number = number, Row = _register?.Find(number) });
            if (side.File.IsPdf) d.Pdf = side; else d.Dwg = side;
        }
    }

    /// <summary>The document number inside a file name or drawing number, without stage ending, revision or "_name": null when there is none.</summary>
    private string? Base(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (_register?.Find(text) is { } row) return row[_register.KeyColumn].Trim();
        return _number?.Match(text!) is { Success: true } m ? m.Value.ToUpperInvariant() : null;
    }

    // ---------------- one drawing ----------------

    private DrawingResult Check(Drawing d)
    {
        var any = d.Dwg ?? d.Pdf!;
        var r = new DrawingResult { Number = d.Number, DwgPath = d.Dwg?.File.Path, PdfPath = d.Pdf?.File.Path };
        r.Title = d.Row is not null && d.Row.TryGetValue("Description", out var desc) ? desc : (d.Dwg?.Block ?? d.Pdf?.Block) is { } b ? Value(b, "drawingTitle")?.Replace("\n", " ") : null;

        foreach (var side in Sides(d)) Readable(r, side);
        if (_register is null) r.Notes.Add($"Not compared with the {_reg}: no {_reg} export was picked.");
        else if (d.Row is null)
        {
            // Always said, and said first: every comparison with the register depends on it.
            var file = Path.GetFileName(_register.SourcePath);
            r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.NotInRegister, Source = Both(d), Label = "drawing number", Found = d.Number, Expected = file,
                Problem = $"Drawing not found in the {_reg}: {d.Number} is not in {file}. Check the drawing number, or have the drawing added to the {_reg}." });
            var left = _titleBlocks.Rules.Where(NeedsRow).Select(x => x.Title).ToList();
            r.Notes.Add(left.Count == 0 ? $"Not checked against the {_reg}: the drawing is not in the {_reg}."
                : $"Not checked, drawing is not in the {_reg}: {string.Join("; ", left)}.");
        }

        foreach (var side in Sides(d)) if (side.Block is not null) TitleBlock(r, d, side);
        if (On("pairs")) Pair(r, d);
        // What only the DWG says, with a value that may be old, is not proven.
        foreach (var f in r.Findings)
            if (f.Source == "DWG" && f.RuleId is not null && !f.ForReview && d.Dwg?.Block?.Unsure is { } unsure && Reason(unsure, f) is { } why)
            {
                f.ForReview = true;
                f.Unsure = why;
                f.Problem = $"{f.Problem.TrimEnd()} To check in the open DWG: {why}.";
            }
        if (On("filename")) foreach (var side in Sides(d)) FileName(r, d, side);
        if (d.Dwg is { } dwg)
        {
            if (dwg.First) Layers(r, dwg.File);
            if (On("scale")) Scale(r, dwg);
            if (On("xrefs") && dwg.First) Xrefs(r, dwg.File);
        }

        NotCheckedKinds(r, d);
        r.Findings = r.Findings.OrderBy(f => f.ForReview).ThenBy(f => f.Topic).ThenBy(f => f.Label, StringComparer.Ordinal).ToList();
        r.Notes = r.Notes.Distinct().ToList();
        return r;
    }

    /// <summary>What could not be checked this time, by kind of comment line.</summary>
    private void NotCheckedKinds(DrawingResult r, Drawing d)
    {
        void No(string why, params string[] kinds) { foreach (var k in kinds) if (!r.NotChecked.ContainsKey(k)) r.NotChecked[k] = why; }
        string[] row = ["drawing number", "title", "document status", "project stage", "package number", "revision", "file name"];
        string[] dwgOnly = ["layers", "scale of the viewport", "xrefs"];
        bool dwgRead = d.Dwg?.Block is not null, pdfRead = d.Pdf?.Block is not null;
        if (!dwgRead && !pdfRead) { No("the title block could not be read this time", "*"); return; }
        if (_register is null) No($"no {_reg} export was picked this time", row);
        else if (d.Row is null) No($"the drawing is not in the {_reg}", row);
        if (d.Dwg is null) No("there is no DWG of this drawing in this review", dwgOnly);
        else if (d.Dwg.File.Error is not null) No("the DWG could not be read this time", dwgOnly);
        if (!dwgRead || !pdfRead)
            foreach (var f in Fields) No(d.Dwg is null || d.Pdf is null ? $"there is no {(d.Dwg is null ? "DWG" : "PDF")} of this drawing in this review" : $"the {(dwgRead ? "PDF" : "DWG")} could not be read this time", "DWG and PDF differ, " + f.Label);
        if (!On("pairs")) { No("the check \"DWG and PDF both there, with the same values\" was switched off", "file missing"); foreach (var f in Fields) No("the check \"DWG and PDF both there, with the same values\" was switched off", "DWG and PDF differ, " + f.Label); }
        if (!On("filename")) No("the check of the file name was switched off", "file name");
        if (!On("scale")) No("the check of the viewport scale was switched off", "scale of the viewport");
        if (!On("xrefs")) No("the check of the xrefs was switched off", "xrefs");
    }

    private static IEnumerable<Side> Sides(Drawing d) { if (d.Dwg is not null) yield return d.Dwg; if (d.Pdf is not null) yield return d.Pdf; }
    private static string Both(Drawing d) => d.Dwg is not null && d.Pdf is not null ? "DWG and PDF" : d.Dwg is not null ? "DWG" : "PDF";

    private static void Readable(DrawingResult r, Side side)
    {
        if (side.Block is not null) return;
        var why = side.File.Error ?? side.Sheet?.Note ?? "No title block was found in it.";
        r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.Unreadable, Source = side.File.Kind, Label = side.File.Kind, ForReview = true, Problem = $"{side.File.Kind} not checked. {why}" });
    }

    /// <summary>The project's title block rules on one sheet, with the drawing's own register row.</summary>
    private void TitleBlock(DrawingResult r, Drawing d, Side side)
    {
        // Rules that need the register row are left out when there is none: one "not in the MIDP" says it all.
        var rules = _titleBlocks with { Rules = _titleBlocks.Rules.Where(x => d.Row is not null || !NeedsRow(x)).ToList() };
        var m = Snapshot(side.File);
        m.Elements.Add(side.Block!);
        var report = new CheckRunner(rules, _profile, new CheckOptions { Register = _register, RegisterRow = d.Row }).Run(m);
        foreach (var x in report.Results)
        {
            if (x.Status == ResultStatus.NotChecked) { r.Notes.Add($"{x.Rule.Title} ({side.File.Kind}): {x.Message}"); continue; }
            if (x.Status is not (ResultStatus.Fail or ResultStatus.Review)) continue;
            foreach (var f in x.Findings)
            {
                var (topic, label) = Topic(x.Rule, f.FixProperty);
                var n = new DrawingFinding { Topic = topic, Label = label, Source = side.File.Kind, Problem = Named(f.Problem, f.FixProperty, label), Found = f.Found, Expected = f.Suggested, ForReview = f.ForReview || x.Status == ResultStatus.Review, RuleId = x.Rule.Id, Tag = f.FixProperty };
                if (topic == DrawingTopic.TitleLength && x.Rule.Check?.MaxLineLength is int max)
                {
                    n.Items = Lines(Value(side.Block!, "drawingTitle")).Where(l => l.Length > max).ToList();
                    n.Expected = max.ToString(CultureInfo.InvariantCulture);
                    n.Problem = $"Title line longer than {max} characters: " + string.Join("; ", n.Items.Select(l => $"'{l}' ({l.Length})")) + ".";
                    if (f.Suggested is { Length: > 0 })
                    {
                        n.Split = f.Suggested.Split(new[] { " / " }, StringSplitOptions.None).ToList();
                        n.Problem += " It fits as " + string.Join(", ", n.Split.Select((l, i) => $"line {i + 1} '{l}'")) + ".";
                    }
                }
                Add(r, n);
            }
        }
    }

    /// <summary>A rule that compares with the drawing's own register row.</summary>
    private static bool NeedsRow(Rule x) => x.Check?.Expected?.Contains("{") == true;

    /// <summary>"NR1 is 'AA'" → "Revision is 'AA'": people know the box, not the attribute's tag.</summary>
    private static string Named(string problem, string? tag, string label) =>
        tag is { Length: > 0 } && problem.StartsWith(tag, StringComparison.OrdinalIgnoreCase) ? char.ToUpperInvariant(label[0]) + label.Substring(1) + problem.Substring(tag.Length) : problem;

    /// <summary>The same thing on the DWG and the PDF is one finding.</summary>
    private static void Add(DrawingResult r, DrawingFinding n)
    {
        var same = r.Findings.FirstOrDefault(f => f.Topic == n.Topic && f.Label == n.Label && f.RuleId == n.RuleId && f.Source != n.Source
            && Same(f.Found, n.Found) && Same(f.Expected, n.Expected));
        if (same is null) r.Findings.Add(n); else same.Source = "DWG and PDF";
    }

    private static string? Reason(Dictionary<string, string> unsure, DrawingFinding f)
    {
        // The title is read from several attributes; one old line is enough.
        if (f.Topic is DrawingTopic.Title or DrawingTopic.TitleLength) return unsure.FirstOrDefault(kv => CheckRunner.FieldKey(kv.Key).Contains("TITLE")).Value;
        if (f.Tag is null) return null;
        var key = CheckRunner.FieldKey(f.Tag);
        return unsure.FirstOrDefault(kv => CheckRunner.FieldKey(kv.Key) == key).Value;
    }

    /// <summary>Why the value of this title block field may be old or from another block, or null when it is sure.</summary>
    private string? NotSure(SnapshotElement? block, string field) =>
        block?.Unsure is not { Count: > 0 } unsure ? null
            : CheckRunner.FindFields(block.Props, _profile.ResolveList(["$profile.titleBlock.fields." + field])).Select(h => unsure.TryGetValue(h.Key, out var why) ? why : null).FirstOrDefault(w => w is not null);

    private static bool Same(string? a, string? b) => DocumentRegister.Normal(a) == DocumentRegister.Normal(b);

    private static readonly (string Field, DrawingTopic Topic, string Label)[] Fields =
    [
        ("drawingNumber", DrawingTopic.Number, "drawing number"), ("drawingTitle", DrawingTopic.Title, "title"), ("revision", DrawingTopic.Revision, "revision"),
        ("documentStatus", DrawingTopic.Status, "document status"), ("projectStage", DrawingTopic.Stage, "project stage"), ("packageNumber", DrawingTopic.Package, "package number"),
        ("sheetNumber", DrawingTopic.SheetNumber, "sheet number"), ("scale", DrawingTopic.Scale, "scale"), ("size", DrawingTopic.Size, "original size"),
        ("drawnBy", DrawingTopic.SignOff, "drawn by name"), ("checkedBy", DrawingTopic.SignOff, "checked by name"), ("approvedBy", DrawingTopic.SignOff, "approved by name"),
        ("drawnDate", DrawingTopic.SignOff, "drawn date"), ("checkedDate", DrawingTopic.SignOff, "checked date"), ("approvedDate", DrawingTopic.SignOff, "approved date"),
    ];

    private (DrawingTopic, string) Topic(Rule rule, string? tag)
    {
        var c = rule.Check;
        if (c?.MaxLineLength is not null) return (DrawingTopic.TitleLength, "title");
        if (c?.Property == RevisionTable.LatestRev) return (DrawingTopic.Revision, "latest revision row");
        if (c?.Properties?.Any(p => p.StartsWith("RevisionTable.", StringComparison.OrdinalIgnoreCase)) == true)
        {
            var col = Regex.Replace(tag ?? "", @"[\d_]+$", "").ToUpperInvariant();
            return (DrawingTopic.RevisionRow, col switch { "REV" => "revision", "DAY" or "DATE" => "date", "DESCR" or "DESCRIPTION" => "description", "DWR" or "DRAW" => "drawn by", "CHK" or "CHKD" => "checked by", "APP" or "APPD" => "approved by", _ => col.ToLowerInvariant() });
        }
        foreach (var f in Fields)
        {
            var reference = "$profile.titleBlock.fields." + f.Field;
            if (c?.Property == reference) return (f.Topic, f.Label);
            if (c?.Properties?.Contains(reference) == true && _profile.ResolveList([reference]).Any(n => CheckRunner.FieldKey(n) == CheckRunner.FieldKey(tag ?? ""))) return (f.Topic, f.Label);
        }
        return (DrawingTopic.Other, ReviewLabel(tag) ?? rule.Title);
    }

    private static string? ReviewLabel(string? tag) => Review.ReviewComments.FieldLabel(tag)?.ToLowerInvariant();

    /// <summary>A title block field by its name in the profile (titleBlock.fields); title lines joined with line breaks. Null: no such field.</summary>
    private string? Value(SnapshotElement block, string field)
    {
        var hits = CheckRunner.FindFields(block.Props, _profile.ResolveList(["$profile.titleBlock.fields." + field]));
        if (hits.Count == 0) return null;
        return field == "drawingTitle" ? string.Join("\n", hits.SelectMany(h => Lines(h.Value))) : CheckRunner.OneLine(hits);
    }

    private static IEnumerable<string> Lines(string? v) => (v ?? "").Replace("\\P", "\n").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    private static string Show(string? v) => string.Join(" ", Lines(v));

    // ---------------- the extra checks ----------------

    private void Pair(DrawingResult r, Drawing d)
    {
        if (d.Dwg is null || d.Pdf is null)
        {
            var missing = d.Dwg is null ? "DWG" : "PDF";
            r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.MissingFile, Source = Both(d), Label = missing, Problem = $"No {missing} for this drawing in the folder." });
            return;
        }
        if (d.Dwg.Block is not { } a || d.Pdf.Block is not { } b) return;
        foreach (var f in Fields)
        {
            string? x = Value(a, f.Field), y = Value(b, f.Field);
            if (x is null || y is null) continue;
            if (f.Field == "drawingTitle" ? Same(Joined(x), Joined(y)) : Same(x, y)) continue;
            // One finding tells the whole story: it takes in what the rules already said about this field.
            var rule = r.Findings.Where(q => q.Topic == f.Topic && q.Label == f.Label && q.RuleId is not null).ToList();
            var expected = rule.Select(q => q.Expected).FirstOrDefault(e => !string.IsNullOrEmpty(e));
            foreach (var q in rule) r.Findings.Remove(q);
            // "To fix" needs proof: a rule that fails on what the PDF shows, or on a DWG value that is sure. A value that is
            // empty in the DWG but printed on the PDF was missed by the reader or typed after the plot: not proof either.
            var unsure = NotSure(a, f.Field) ?? (string.IsNullOrWhiteSpace(x) ? "it is printed on the PDF, so it may be filled in the DWG in a way this check cannot read" : null);
            bool proven = rule.Any(q => !q.ForReview && (q.Source != "DWG" || unsure is null));
            r.Findings.Add(new DrawingFinding
            {
                Topic = DrawingTopic.Mismatch, Source = "DWG and PDF", Label = f.Label, Found = Show(x), FoundInPdf = Show(y), Expected = expected, ForReview = !proven, Unsure = proven ? null : unsure,
                Problem = $"The {f.Label} is {Quote(x)} in the DWG and {Quote(y)} on the PDF" + (expected is null ? "." : $"; it should be '{expected}'.")
                    + (proven || unsure is null ? "" : $" To check in the open DWG: {unsure}."),
            });
        }
    }

    private static string Joined(string v) => string.Concat(Lines(v)).Replace("_", "");
    private static string Quote(string? v) => string.IsNullOrWhiteSpace(v) ? "empty" : "'" + Show(v) + "'";

    /// <summary>The file is named with the register number; the stage ending and a revision ending ("-AA") may follow.</summary>
    private void FileName(DrawingResult r, Drawing d, Side side)
    {
        if (side.Shared || Base(d.Number) is null) return;
        var name = side.File.Name;
        var number = d.Row is not null ? d.Row[_register!.KeyColumn].Trim() : d.Number;
        if (Regex.IsMatch(name, "^" + Regex.Escape(number) + @"(-\d)?(-[A-Z]{2})?$", RegexOptions.IgnoreCase)) return;
        Add(r, new DrawingFinding { Topic = DrawingTopic.FileName, Source = side.File.Kind, Label = "file name", Found = name, Expected = number, Problem = $"The file is named '{name}'; the {_reg} number is '{number}'." });
    }

    private void Layers(DrawingResult r, DrawingFile file)
    {
        if (_layers is not { Rules.Count: > 0 } || file.Error is not null) return;
        var m = Snapshot(file);
        m.Collection("kinds.Layer");
        m.Elements.AddRange(file.Layers.Where(l => l.Get("OnDrawing") != "false")); // unused layers left in the file say nothing about the drawing
        foreach (var x in new CheckRunner(_layers, _profile, new CheckOptions()).Run(m).Results)
        {
            if (x.Status == ResultStatus.NotChecked) { r.Notes.Add($"Layers: {x.Message}"); continue; }
            var wrong = x.Findings;
            if (wrong.Count > 0) r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.Layers, Source = "DWG", Label = "layers", RuleId = x.Rule.Id, Items = wrong.Select(f => f.Found ?? "").ToList(), Problem = $"{wrong.Count} layer(s) with elements on them do not follow the layer naming guide: {string.Join(", ", wrong.Select(f => f.Found))}." });
        }
    }

    /// <summary>The scale written in the title block against the main viewport (the largest, and any nearly as large).</summary>
    private void Scale(DrawingResult r, Side dwg)
    {
        if (dwg.Block is null || dwg.Sheet!.Viewports.Count == 0) return;
        var written = Value(dwg.Block, "scale") ?? "";
        var scales = Regex.Matches(written, @"1\s*:\s*(\d+(?:\.\d+)?)").Cast<Match>().Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        if (scales.Count == 0) return; // AS SHOWN, NTS or empty: the title block rule covers those
        var largest = dwg.Sheet.Viewports.Max(v => v.Area);
        var main = dwg.Sheet.Viewports.Where(v => v.Area >= largest * 0.5 && v.Scales.Count > 0).OrderByDescending(v => v.Area).ToList();
        if (main.Count == 0 || main.Any(v => v.Scales.Any(s => scales.Any(w => Math.Abs(s - w) <= w * 0.01)))) return;
        var real = "1:" + Math.Round(main[0].Scales[0], main[0].Scales[0] < 10 ? 1 : 0).ToString(CultureInfo.InvariantCulture);
        r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.ViewportScale, Source = "DWG", Label = "scale", ForReview = true, Found = written, Expected = real, Problem = $"The title block says {written}; the main viewport is at {real}." });
    }

    private static void Xrefs(DrawingResult r, DrawingFile file)
    {
        var missing = file.Xrefs.Where(x => !x.Found).Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
            r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.Xrefs, Source = "DWG", Label = "xrefs", ForReview = true, Items = missing, Problem = $"{missing.Count} xref(s) not found from this computer: {string.Join(", ", missing)}. They may be missing, or not downloaded yet." });
    }

    /// <summary>Register rows of the same packages and document type as the drawings in the folder, with no file here.</summary>
    private IEnumerable<DrawingResult> MissingFromFolder(List<Drawing> drawings)
    {
        var column = _profile.HasValue("$profile.drawings.packageColumn") ? _profile.ResolveString("$profile.drawings.packageColumn")! : "";
        string Package(Dictionary<string, string> row) => row.TryGetValue(column, out var p) ? DocumentRegister.Normal(p) : "";
        string Type(string number) { var parts = number.Split('-'); return parts.Length > 3 ? parts[3].ToUpperInvariant() : ""; }
        var rows = drawings.Where(d => d.Row is not null).Select(d => d.Row!).ToList();
        var packages = new HashSet<string>(rows.Select(Package).Where(p => p.Length > 0));
        var types = new HashSet<string>(rows.Select(x => Type(x[_register!.KeyColumn])));
        var here = new HashSet<string>(rows.Select(x => DocumentRegister.Normal(x[_register!.KeyColumn])));
        foreach (var row in _register!.Rows)
        {
            var number = row[_register.KeyColumn].Trim();
            if (here.Contains(DocumentRegister.Normal(number)) || !packages.Contains(Package(row)) || !types.Contains(Type(number))) continue;
            var r = new DrawingResult { Number = number, OnlyInRegister = true, Title = row.TryGetValue("Description", out var t) ? t : null };
            r.Findings.Add(new DrawingFinding { Topic = DrawingTopic.MissingFile, Label = "DWG and PDF", ForReview = true, Found = row.TryGetValue(column, out var p) ? p : null, Problem = $"In the {_reg} for package {row[column]}, but there is no DWG or PDF in this folder." });
            yield return r;
        }
    }

    private static ModelSnapshot Snapshot(DrawingFile file)
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = file.Name, FilePath = file.Path };
        m.Document["FileName"] = file.Name;
        m.Collection("kinds.TitleBlock");
        return m;
    }
}
