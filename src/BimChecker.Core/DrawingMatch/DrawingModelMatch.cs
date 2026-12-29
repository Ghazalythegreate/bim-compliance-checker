using System.Globalization;
using System.Text.RegularExpressions;
using BimChecker.Core.Reference;

namespace BimChecker.Core.DrawingMatch;

/// <summary>One difference between a sheet and its model, with where it is on the sheet.</summary>
public sealed class DrawingDifference
{
    public int Number { get; set; }
    /// <summary>True: the drawing and the model differ. False: the team has to confirm (there may be a good reason).</summary>
    public bool Sure { get; set; }
    /// <summary>Short heading, e.g. "Tank SKY-PH1A-11_01: length".</summary>
    public string Subject { get; set; } = "";
    public string OnDrawing { get; set; } = "";
    public string InModel { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>The whole finding in plain sentences: what, the two values, what to do.</summary>
    public string Text { get; set; } = "";
    /// <summary>Page of the PDF, from 1.</summary>
    public int Page { get; set; } = 1;
    /// <summary>The point on the sheet, in PDF points from the top left corner of the page.</summary>
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>The area on the sheet around the difference: x, y pairs in the same points.</summary>
    public double[] Outline { get; set; } = [];
    /// <summary>The same point on the ground.</summary>
    public double Easting { get; set; }
    public double Northing { get; set; }
}

public sealed class DrawingMatchReport
{
    public const string Compared = "compared", NotPlaced = "could not place", NotCompared = "could not compare", OtherModel = "not drawn from this model";
    public string Sheet { get; set; } = "";
    public string Model { get; set; } = "";
    public string Status { get; set; } = Compared;
    /// <summary>Why it was not compared, in plain words.</summary>
    public string? Reason { get; set; }
    /// <summary>The attached file on the sheet that the model is drawn through.</summary>
    public string? SourceFile { get; set; }
    public int Crosses { get; set; }
    public double MaxError { get; set; }
    public double Scale { get; set; }
    public double PageWidth { get; set; }
    public double PageHeight { get; set; }
    /// <summary>The part of the page that shows the model: left, top, right, bottom, in PDF points from the top left corner.</summary>
    public double[] View { get; set; } = [];
    /// <summary>The date of the model data the sheet was compared with.</summary>
    public DateTime? ModelDate { get; set; }
    public string ModelDateWord { get; set; } = "saved";
    public List<DrawingDifference> Differences { get; set; } = [];
    /// <summary>What was compared and found the same, one plain line per kind.</summary>
    public List<string> Same { get; set; } = [];
    /// <summary>What is on the sheet and was not compared, and why.</summary>
    public List<string> Left { get; set; } = [];
    /// <summary>The sheet's revision date and the model's date, when they are not the same day.</summary>
    public string? DateNote { get; set; }

    public bool WasCompared => Status == Compared;
}

public sealed class DrawingMatchOptions
{
    public string Sheet = "", Model = "";
    public DateTime? ModelDate;
    /// <summary>"saved" or "collected".</summary>
    public string ModelDateWord = "saved";
}

/// <summary>
/// Compares a layout plan (its PDF) with the 3D model it is drawn from, both ways: what is drawn must be in the model
/// at the same place, and what the model has inside the sheet's view must be drawn. Printed text (names, levels, sizes,
/// lengths) is compared only when the sheet prints it. It only reads and reports.
/// </summary>
public static class DrawingModelMatch
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The attached file on the sheet that this model is drawn through, or null.</summary>
    public static string? SourceFile(SheetGeometry sheet, string model, DrawingMatchSettings s)
    {
        var want = model.Replace(s.ModelNamePart, s.SheetFilePart);
        return sheet.Files.FirstOrDefault(f => f.Equals(want, StringComparison.OrdinalIgnoreCase)) ?? (want == model ? null : sheet.Files.FirstOrDefault(f => f.EndsWith(want, StringComparison.OrdinalIgnoreCase)));
    }

    public static DrawingMatchReport Compare(SheetGeometry sheet, ReferenceModel model, DrawingMatchSettings s, DrawingMatchOptions o)
    {
        var r = new DrawingMatchReport { Sheet = o.Sheet, Model = o.Model, PageWidth = sheet.Width, PageHeight = sheet.Height, ModelDate = o.ModelDate, ModelDateWord = o.ModelDateWord };
        if (sheet.Error is not null) { r.Status = DrawingMatchReport.NotCompared; r.Reason = sheet.Error; return r; }
        if (!sheet.HasLayers)
        {
            r.Status = DrawingMatchReport.NotCompared;
            r.Reason = "The PDF was plotted without layer information, so the drainage cannot be told from the background. Plot it with \"Include layer information\" switched on.";
            return r;
        }
        var file = SourceFile(sheet, o.Model, s);
        if (file is null)
        {
            r.Status = DrawingMatchReport.OtherModel;
            r.Reason = $"Nothing on this sheet is drawn from model {o.Model}: the sheet has no layers of the file {o.Model.Replace(s.ModelNamePart, s.SheetFilePart)}.";
            return r;
        }
        r.SourceFile = file;
        var place = SheetPlacement.Fit(sheet, s);
        r.Crosses = place.Crosses; r.MaxError = place.MaxError; r.Scale = place.Scale;
        if (!place.Placed) { r.Status = DrawingMatchReport.NotPlaced; r.Reason = place.Reason; return r; }
        new Run(sheet, model, s, o, r, place, file).Go();
        return r;
    }

    private sealed class Run(SheetGeometry sheet, ReferenceModel model, DrawingMatchSettings s, DrawingMatchOptions o, DrawingMatchReport r, SheetPlacement place, string file)
    {
        private double _x0, _y0, _x1, _y1;       // the view: where the sheet shows the model
        private double M => place.MetresPerPoint;
        private readonly List<SheetPath> _own = sheet.Paths.Where(p => p.File.Equals(file, StringComparison.OrdinalIgnoreCase)).ToList();
        private List<SheetLabel> _labels = [], _blocks = [];
        private readonly List<(RefPart Part, double X, double Y)> _structures = [];
        private readonly List<(RefPart Part, List<(double X, double Y)> Line)> _pipes = [];
        private readonly List<(RefAlignment A, List<(double X, double Y)> Line)> _alignments = [];

        private bool In(double x, double y) => x > _x0 && x < _x1 && y > _y0 && y < _y1;
        private bool Layer(SheetPath p, string name) => p.Short.Equals(name, StringComparison.OrdinalIgnoreCase);
        private static string F(double v, string f = "0.000") => v.ToString(f, Inv);

        public void Go()
        {
            View();
            r.View = [Math.Round(_x0, 1), Math.Round(_y0, 1), Math.Round(_x1, 1), Math.Round(_y1, 1)];
            _blocks = sheet.Labels();
            foreach (var p in model.Parts)
            {
                if (p.Kind == "Structure" && p.Location is { Length: >= 2 } l) { var (x, y) = place.ToSheet(l[0], l[1]); _structures.Add((p, x, y)); }
                if (p.Kind == "Pipe" && p.Start is { Length: >= 2 } a && p.End is { Length: >= 2 } b)
                {
                    var pts = p.Path is { Count: > 1 } path ? path : [a, b];
                    _pipes.Add((p, pts.Select(q => place.ToSheet(q[0], q[1])).ToList()));
                }
            }
            foreach (var a in model.Alignments)
                if (a.Points.Count > 1) _alignments.Add((a, a.Points.Select(q => place.ToSheet(q[1], q[2])).ToList()));
            _labels = Records(_blocks);

            Structures();
            Pipes();
            Channels();
            Others();
            StructureLabels();
            PipeLabels();
            SectionLabels();
            Rest();
            Dates();

            // Top to bottom, left to right, as a person reads the sheet. The sure ones keep their place among the others.
            r.Differences = r.Differences.OrderBy(d => Math.Round(d.Y / 40)).ThenBy(d => d.X).ToList();
            for (int i = 0; i < r.Differences.Count; i++) r.Differences[i].Number = i + 1;
        }

        /// <summary>The view is where the sheet shows the coordinate grid or the model's own linework.</summary>
        private void View()
        {
            var gridFiles = sheet.Paths.Where(p => Layer(p, s.GridLayer)).Select(p => p.File).Distinct().ToList();
            _x0 = _y0 = double.MaxValue; _x1 = _y1 = double.MinValue;
            foreach (var p in sheet.Paths)
                if (p.File.Length > 0 && (p.File.Equals(file, StringComparison.OrdinalIgnoreCase) || gridFiles.Contains(p.File)))
                {
                    var b = p.Box;
                    _x0 = Math.Min(_x0, b.X0); _y0 = Math.Min(_y0, b.Y0); _x1 = Math.Max(_x1, b.X1); _y1 = Math.Max(_y1, b.Y1);
                }
        }

        private void Add(bool sure, string subject, string onDrawing, string inModel, string text, (double X, double Y)[] outline, string? note = null)
        {
            double x = outline.Average(p => p.X), y = outline.Average(p => p.Y);
            var (e, n) = place.ToGround(x, y);
            r.Differences.Add(new DrawingDifference
            {
                Sure = sure, Subject = subject, OnDrawing = onDrawing, InModel = inModel, Note = note, Text = text, Page = sheet.Page,
                X = Math.Round(x, 1), Y = Math.Round(y, 1), Outline = outline.SelectMany(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) }).ToArray(),
                Easting = Math.Round(e, 2), Northing = Math.Round(n, 2),
            });
        }

        private static (double X, double Y)[] Box(double x0, double y0, double x1, double y1, double grow = 6) =>
            [(x0 - grow, y0 - grow), (x1 + grow, y0 - grow), (x1 + grow, y1 + grow), (x0 - grow, y1 + grow)];
        private static (double X, double Y)[] Around(double x, double y, double half = 10) => Box(x - half, y - half, x + half, y + half, 0);
        private string Where((double X, double Y) p) { var (e, n) = place.ToGround(p.X, p.Y); return $"E {F(e, "0.00")}, N {F(n, "0.00")}"; }

        // ---------------- structures ----------------

        private readonly List<(string What, double X, double Y, double Size)> _symbols = [];
        private readonly List<SheetPath> _outlines = [];

        private void Structures()
        {
            foreach (var (layer, colour, what) in s.Symbols)
            {
                var parts = _own.Where(p => Layer(p, layer) && p.Is(colour)).ToList();
                foreach (var c in Components(parts, 1))
                {
                    double size = Math.Max(c.X1 - c.X0, c.Y1 - c.Y0), x = (c.X0 + c.X1) / 2, y = (c.Y0 + c.Y1) / 2;
                    if (size is >= 3 and <= 16 && In(x, y)) _symbols.Add((what, x, y, size));
                }
            }
            _outlines.AddRange(_own.Where(p => p.Stroked && !p.Filled && p.Count >= 4 && s.Outlines.Any(k => Layer(p, k.Layer) && p.Is(k.Colour))));

            // Drawing to model: each symbol needs a structure of the model at the same place.
            int matched = 0;
            foreach (var sym in _symbols)
            {
                double best = _structures.Count == 0 ? double.MaxValue : _structures.Min(t => Dist(t.X, t.Y, sym.X, sym.Y)) * M;
                if (best <= s.Position) { matched++; continue; }
                var near = _structures.OrderBy(t => Dist(t.X, t.Y, sym.X, sym.Y)).FirstOrDefault();
                Add(true, $"{Capital(sym.What)} drawn, not in the model", $"{sym.What} symbol at {Where((sym.X, sym.Y))}",
                    near.Part is null ? "no structure" : $"nearest structure {near.Part.Name}, {F(best, "0.00")} m away",
                    $"A {sym.What} is drawn at {Where((sym.X, sym.Y))} and model {o.Model} has no structure there" + (near.Part is null ? "." : $": the nearest one, {near.Part.Name}, is {F(best, "0.00")} m away.") + " Either the symbol is in the wrong place or the structure is missing from the model: correct the one that is wrong.",
                    Around(sym.X, sym.Y));
            }

            // Model to drawing: each structure of the model inside the view needs its symbol, or its outline when it is a box.
            var seen = new List<string>();
            foreach (var (part, x, y) in _structures)
            {
                bool box = IsBox(part);
                if (!box && !In(x, y)) continue;
                if (_symbols.Any(t => Dist(t.X, t.Y, x, y) * M <= s.Position)) { seen.Add(part.Name ?? part.Id); continue; }
                if (box)
                {
                    var res = Outline(part, x, y);
                    if (res == OutlineResult.OutOfView) continue;
                    if (res == OutlineResult.Same) { seen.Add(part.Name ?? part.Id); continue; }
                    if (res == OutlineResult.Differs) continue; // said by Outline
                }
                if (!In(x, y)) continue;
                Add(true, $"Structure {part.Name}: not drawn", "no symbol at this place", $"structure {part.Name} at {Where((x, y))}",
                    $"Model {o.Model} has structure {part.Name} at {Where((x, y))}, inside the area this sheet shows, and the sheet draws no manhole or outfall symbol there. Draw it, or remove it from the model if it is not meant to be built.",
                    Around(x, y));
            }
            if (seen.Count > 0) r.Same.Add($"Structures: {seen.Count} of the model are inside the sheet's view and each is drawn at its place ({string.Join(", ", seen)}).");
            if (_symbols.Count > 0 && matched == _symbols.Count) r.Same.Add($"Symbols: each of the {_symbols.Count} manhole and outfall symbols drawn has its structure in the model within {F(s.Position, "0.0")} m.");
        }

        private bool IsBox(RefPart p) => (p.Length ?? 0) > 0 && (p.OuterSize ?? 0) > 0 && s.BoxFamilies.Any(f => f.Equals(p.Family, StringComparison.OrdinalIgnoreCase));
        private enum OutlineResult { None, Same, Differs, OutOfView }

        /// <summary>A box structure (a tank) is drawn by its outline: its corners that are inside the view must be the model's corners.</summary>
        private OutlineResult Outline(RefPart part, double x, double y)
        {
            double len = part.Length!.Value, wid = part.OuterSize!.Value, rot = part.Rotation ?? 0;
            (double X, double Y)[]? best = null; SheetPath? drawn = null; double bestGap = double.MaxValue;
            // The rotation of a structure is stored in more than one convention; the one that fits the drawn outline is used.
            foreach (var deg in new[] { rot, -rot, 90 - rot, 90 + rot, rot - 90 })
            {
                double t = deg * Math.PI / 180, ux = Math.Cos(t), uy = Math.Sin(t);
                var corners = new[] { (1, 1), (1, -1), (-1, -1), (-1, 1) }
                    .Select(k => place.ToSheet(part.Location![0] + k.Item1 * ux * len / 2 - k.Item2 * uy * wid / 2, part.Location[1] + k.Item1 * uy * len / 2 + k.Item2 * ux * wid / 2)).ToArray();
                foreach (var q in _outlines)
                {
                    // Corners of the drawn outline that the sheet edge did not cut.
                    var own = Enumerable.Range(0, q.Count).Select(i => (X: q.X[i], Y: q.Y[i])).Where(p => Inside(p.X, p.Y, 1.5)).ToList();
                    if (own.Count == 0) continue;
                    double gap = own.Average(p => corners.Min(c => Dist(c.X, c.Y, p.X, p.Y))) * M;
                    if (gap < bestGap) { bestGap = gap; best = corners; drawn = q; }
                }
            }
            if (best is null || drawn is null)
                return best is null && !In(x, y) && !Corners(part, rot).Any(c => In(c.X, c.Y)) ? OutlineResult.OutOfView : OutlineResult.None;
            if (!best.Any(c => In(c.X, c.Y)) && !In(x, y)) return OutlineResult.OutOfView;
            if (bestGap > 20) return In(x, y) ? OutlineResult.None : OutlineResult.OutOfView; // that outline belongs to something else
            var cut = best.Count(c => !In(c.X, c.Y));
            var far = Enumerable.Range(0, drawn.Count).Select(i => (X: drawn.X[i], Y: drawn.Y[i])).Where(p => Inside(p.X, p.Y, 1.5))
                .Select(p => (P: p, Gap: best.Min(c => Dist(c.X, c.Y, p.X, p.Y)) * M)).Where(t => t.Gap > s.Position).ToList();
            if (far.Count == 0)
            {
                if (cut > 0) r.Left.Add($"{part.Name} is cut by the sheet edge: only the end on this sheet was compared, the rest is on the next sheet.");
                return OutlineResult.Same;
            }
            var b = drawn.Box;
            Add(true, $"Structure {part.Name}: outline", $"corner {F(far.Max(t => t.Gap), "0.00")} m from the model's corner", $"box {F(len, "0.##")} x {F(wid, "0.##")} m",
                $"The outline of {part.Name} on the drawing is not where the model has it: a drawn corner is {F(far.Max(t => t.Gap), "0.00")} m from the corner of the model's box ({F(len, "0.##")} x {F(wid, "0.##")} m). Correct the drawing or the model so both show the same outline.",
                Box(b.X0, b.Y0, b.X1, b.Y1));
            return OutlineResult.Differs;
        }

        private (double X, double Y)[] Corners(RefPart part, double deg)
        {
            double t = deg * Math.PI / 180, ux = Math.Cos(t), uy = Math.Sin(t), len = part.Length ?? 0, wid = part.OuterSize ?? 0;
            return new[] { (1, 1), (1, -1), (-1, -1), (-1, 1) }
                .Select(k => place.ToSheet(part.Location![0] + k.Item1 * ux * len / 2 - k.Item2 * uy * wid / 2, part.Location[1] + k.Item1 * uy * len / 2 + k.Item2 * ux * wid / 2)).ToArray();
        }

        /// <summary>Inside the view and not on its edge (where the plot cuts the linework).</summary>
        private bool Inside(double x, double y, double margin) => x > _x0 + margin && x < _x1 - margin && y > _y0 + margin && y < _y1 - margin;

        // ---------------- pipes ----------------

        private readonly Dictionary<int, PointGrid> _pipeByDiameter = [];
        private PointGrid _pipeDrawn = new(1);

        private void Pipes()
        {
            double cell = Math.Max(s.PipeDrawn, 1) / M;
            _pipeDrawn = new PointGrid(cell);
            var drawn = new List<(double X, double Y)>();
            foreach (var p in sheet.Paths)
            {
                bool own = p.File.Equals(file, StringComparison.OrdinalIgnoreCase) && s.PipeLayers.Any(l => Layer(p, l));
                bool onSheet = p.File.Length == 0 && s.PipeLayersOnSheet.Any(l => Layer(p, l));
                if (!own && !onSheet) continue;
                var colour = s.PipeColours.FirstOrDefault(c => p.Is(c.Colour));
                if (colour.Diameter == 0) continue;
                var b = p.Box;
                if (!In((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2)) continue;
                if (!_pipeByDiameter.TryGetValue(colour.Diameter, out var grid)) _pipeByDiameter[colour.Diameter] = grid = new PointGrid(cell);
                foreach (var q in Sample(p, 0.25 / M)) { grid.Add(q.X, q.Y); _pipeDrawn.Add(q.X, q.Y); drawn.Add(q); }
            }

            // Model to drawing: each pipe of the model inside the view must be drawn as a pipe line.
            var same = new List<string>();
            foreach (var (part, line) in _pipes)
            {
                var pts = Along(line, 60).Where(q => In(q.X, q.Y)).ToList();
                if (pts.Count < 4) continue;
                double covered = pts.Count(q => _pipeDrawn.Near(q.X, q.Y, s.PipeDrawn / M)) / (double)pts.Count;
                if (covered < 0.8)
                {
                    var miss = pts.Where(q => !_pipeDrawn.Near(q.X, q.Y, s.PipeDrawn / M)).ToList();
                    Add(true, $"Pipe {part.Name}: not drawn", covered < 0.05 ? "no pipe line" : $"pipe line on {covered:P0} of its length", $"pipe {part.Name}, {F(Flat(part), "0.00")} m long, diameter {F((part.InnerSize ?? 0) * 1000, "0")} mm",
                        $"Model {o.Model} has pipe {part.Name} ({F(Flat(part), "0.00")} m long, diameter {F((part.InnerSize ?? 0) * 1000, "0")} mm) inside the area this sheet shows, and the sheet draws {(covered < 0.05 ? "no pipe line along it" : $"a pipe line along only {covered:P0} of it")}. Draw the pipe, or remove it from the model if it is not meant to be built.",
                        Box(miss.Min(q => q.X), miss.Min(q => q.Y), miss.Max(q => q.X), miss.Max(q => q.Y)));
                    continue;
                }
                // The colour of the line says the diameter (the sheet's legend).
                int want = (int)Math.Round((part.InnerSize ?? 0) * 1000);
                var by = _pipeByDiameter.ToDictionary(kv => kv.Key, kv => pts.Count(q => kv.Value.Near(q.X, q.Y, s.PipeDrawn / M)) / (double)pts.Count);
                var top = by.OrderByDescending(kv => kv.Value).First();
                if (want > 0 && top.Key != want && top.Value >= 0.8 && (by.TryGetValue(want, out var own) ? own : 0) < 0.5)
                    Add(false, $"Pipe {part.Name}: diameter", $"drawn in the colour of {top.Key} mm pipes", $"diameter {want} mm",
                        $"Pipe {part.Name} is drawn in the legend colour of {top.Key} mm pipes; the model has it with a diameter of {want} mm. Team to confirm which is right, then correct the other.",
                        Box(pts.Min(q => q.X), pts.Min(q => q.Y), pts.Max(q => q.X), pts.Max(q => q.Y)));
                else same.Add(part.Name ?? part.Id);
            }
            if (same.Count > 0) r.Same.Add($"Pipes: {same.Count} of the model are inside the sheet's view and each is drawn along its whole length, in the colour of its diameter ({string.Join(", ", same)}).");

            // Drawing to model: every drawn pipe line must lie on a pipe of the model.
            var off = drawn.Where(q => _pipes.Count == 0 || _pipes.Min(t => ToLine(t.Line, q.X, q.Y)) * M > s.Position).ToList();
            foreach (var g in Clusters(off, 3 / M))
            {
                double length = Math.Max(g.Max(q => q.X) - g.Min(q => q.X), g.Max(q => q.Y) - g.Min(q => q.Y)) * M;
                if (length < 1.0) continue; // a line end drawn a little past its manhole
                double far = g.Max(q => _pipes.Count == 0 ? 0 : _pipes.Min(t => ToLine(t.Line, q.X, q.Y))) * M;
                var mid = (g.Average(q => q.X), g.Average(q => q.Y));
                Add(true, "Pipe line drawn, not in the model", $"pipe line of about {F(length, "0.0")} m at {Where(mid)}", _pipes.Count == 0 ? "no pipe" : $"nearest pipe {F(far, "0.00")} m away",
                    $"A pipe line of about {F(length, "0.0")} m is drawn at {Where(mid)} and model {o.Model} has no pipe there" + (_pipes.Count == 0 ? "." : $" (the nearest pipe of the model is {F(far, "0.00")} m away).") + " Either the line is in the wrong place or the pipe is missing from the model: correct the one that is wrong.",
                    Box(g.Min(q => q.X), g.Min(q => q.Y), g.Max(q => q.X), g.Max(q => q.Y)));
            }
            if (drawn.Count > 0 && off.Count == 0) r.Same.Add($"Pipe lines: every pipe line drawn lies on a pipe of the model within {F(s.Position, "0.0")} m.");
        }

        /// <summary>Length in plan (what a layout plan prints), not along the slope.</summary>
        private static double Flat(RefPart p)
        {
            var pts = p.Path is { Count: > 1 } path ? path : [p.Start!, p.End!];
            double sum = 0;
            for (int i = 1; i < pts.Count; i++) sum += Math.Sqrt(Math.Pow(pts[i][0] - pts[i - 1][0], 2) + Math.Pow(pts[i][1] - pts[i - 1][1], 2));
            return sum;
        }

        // ---------------- channels ----------------

        private void Channels()
        {
            if (s.ChannelLayers.Count == 0) return;
            var grid = new PointGrid(Math.Max(s.ChannelDrawn, 1) / M);
            var drawn = new List<(double X, double Y)>();
            foreach (var p in _own)
            {
                if (!s.ChannelLayers.Any(l => Layer(p, l))) continue;
                var b = p.Box;
                if (!In((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2)) continue;
                foreach (var q in Sample(p, 0.5 / M)) { grid.Add(q.X, q.Y); drawn.Add(q); }
            }

            // Model to drawing: an alignment that carries an invert level profile is a channel and must be drawn as one.
            var same = new List<string>();
            var routes = new List<string>();
            foreach (var (a, line) in _alignments)
            {
                var pts = Every(line, 1 / M).Where(q => In(q.X, q.Y)).ToList();
                if (pts.Count < 4) continue;
                // An alignment along a pipe is the route of that pipe, not a channel.
                if (_pipes.Count > 0 && pts.Count(q => _pipes.Min(t => ToLine(t.Line, q.X, q.Y)) * M <= s.ChannelDrawn) >= 0.8 * pts.Count) { routes.Add(a.Name); continue; }
                if (!a.Profiles.Any(p => s.InvertProfile.IsMatch(p.Name) && p.Points.Count > 0)) { r.Left.Add($"Alignment {a.Name} has no invert level profile, so it was not taken as a channel and not compared."); continue; }
                var miss = pts.Where(q => !grid.Near(q.X, q.Y, s.ChannelDrawn / M)).ToList();
                if (miss.Count <= 0.1 * pts.Count) { same.Add(a.Name); continue; }
                foreach (var g in Clusters(miss, 3 / M))
                {
                    double length = g.Count; // one point per metre
                    if (length < 3) continue;
                    Add(true, $"Channel {a.Name}: not drawn", "no channel drawn", $"about {F(length, "0")} m of alignment {a.Name}",
                        $"Model {o.Model} has channel alignment {a.Name} inside the area this sheet shows, and about {F(length, "0")} m of it has no channel drawn on the sheet. Draw the channel, or remove the alignment from the model if it is not meant to be built.",
                        Box(g.Min(q => q.X), g.Min(q => q.Y), g.Max(q => q.X), g.Max(q => q.Y)));
                }
            }
            if (same.Count > 0) r.Same.Add($"Channels: {same.Count} channel {(same.Count == 1 ? "alignment" : "alignments")} of the model inside the sheet's view {(same.Count == 1 ? "is" : "are")} drawn along the whole length in view ({string.Join(", ", same)}).");
            if (routes.Count > 0) r.Left.Add($"{(routes.Count == 1 ? "Alignment" : "Alignments")} {string.Join(", ", routes)} {(routes.Count == 1 ? "runs" : "run")} along a pipe: it is the route of that pipe, not a channel, so no channel is expected on the sheet.");

            // Drawing to model: every drawn channel must lie on an alignment of the model.
            var off = drawn.Where(q => _alignments.Count == 0 || _alignments.Min(t => ToLine(t.Line, q.X, q.Y)) * M > s.Position).ToList();
            foreach (var g in Clusters(off, 3 / M))
            {
                double length = Math.Max(g.Max(q => q.X) - g.Min(q => q.X), g.Max(q => q.Y) - g.Min(q => q.Y)) * M;
                if (length < 2.0) continue;
                var mid = (g.Average(q => q.X), g.Average(q => q.Y));
                Add(true, "Channel drawn, not in the model", $"channel of about {F(length, "0.0")} m at {Where(mid)}", "no alignment",
                    $"A channel of about {F(length, "0.0")} m is drawn at {Where(mid)} and model {o.Model} has no alignment there. Either the channel is in the wrong place or its alignment is missing from the model: correct the one that is wrong.",
                    Box(g.Min(q => q.X), g.Min(q => q.Y), g.Max(q => q.X), g.Max(q => q.Y)));
            }
            if (drawn.Count > 0 && off.Count == 0) r.Same.Add($"Channel lines: every channel drawn lies on an alignment of the model within {F(s.Position, "0.0")} m.");
        }

        // ---------------- other drawn objects ----------------

        private void Others()
        {
            foreach (var (layer, what) in s.Others)
            {
                var parts = _own.Where(p => Layer(p, layer)).ToList();
                foreach (var c in Components(parts, 2))
                {
                    if (Math.Max(c.X1 - c.X0, c.Y1 - c.Y0) < 6 || !In((c.X0 + c.X1) / 2, (c.Y0 + c.Y1) / 2)) continue;
                    double grow = s.Position / M;
                    double w = (c.X1 - c.X0) * M, h = (c.Y1 - c.Y0) * M;
                    // A model object stands for it when it is there and of about that size (a manhole at its wall is not the pump station).
                    if (_structures.Any(t => t.X > c.X0 - grow && t.X < c.X1 + grow && t.Y > c.Y0 - grow && t.Y < c.Y1 + grow && Math.Max(t.Part.Length ?? 0, Math.Max(t.Part.OuterSize ?? 0, t.Part.InnerSize ?? 0)) >= 0.5 * Math.Min(w, h))) continue;
                    // A note next to it that names another drawing says where it belongs.
                    string? refers = null;
                    foreach (var l in _blocks.OrderBy(l => l.DistanceTo((c.X0 + c.X1) / 2, (c.Y0 + c.Y1) / 2)))
                    {
                        if (l.DistanceTo(Math.Min(Math.Max(l.Middle.X, c.X0), c.X1), Math.Min(Math.Max(l.Middle.Y, c.Y0), c.Y1)) > 80) continue;
                        var m = Regex.Match(string.Join(" ", l.Lines.Select(t => t.Text)), @"REFER.*?\b([A-Z0-9]+(?:-[A-Z0-9]+){2,}-DG-\d+)\b", RegexOptions.IgnoreCase);
                        if (m.Success) { refers = m.Groups[1].Value; break; }
                    }
                    Add(false, $"{Capital(what)}: not in the model", $"{what} of about {F(w, "0")} x {F(h, "0")} m (layer {layer})", "no object at this place",
                        $"A {what} of about {F(w, "0")} x {F(h, "0")} m is drawn here (layer {layer}) and model {o.Model} has no object at this place."
                        + (refers is null ? "" : $" The sheet refers to drawing {refers} for it, so it may belong to another model.") + $" Team to confirm that the {what} is not meant to be in this model.",
                        Box(c.X0, c.Y0, c.X1, c.Y1, 3), refers is null ? null : "The sheet refers to " + refers);
                }
            }
        }

        // ---------------- printed text ----------------

        private static readonly Regex Cl = new(@"^CL\s*[:=]\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase), Il = new(@"^IL\s*[:=]\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase),
            Dia = new(@"^[Ø⌀∅]\s*(\d+)"), Len = new(@"^L\s*[:=]\s*(\d+(?:\.\d+)?)\s*m", RegexOptions.IgnoreCase),
            Size = new(@"\(\s*L\s*x\s*W\s*x\s*D\s*\)\s*\(\s*(\d+(?:\.\d+)?)\s*X\s*(\d+(?:\.\d+)?)\s*X\s*(\d+(?:\.\d+)?)\s*M\s*\)", RegexOptions.IgnoreCase);
        private static bool IsValue(string t) => Cl.IsMatch(t) || Il.IsMatch(t) || Len.IsMatch(t) || Size.IsMatch(t) || Regex.IsMatch(t, @"^\(?(NS\)\s*)?TYPE\b|^INFLOW|^SIZE\b|^FLOW\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// Labels that stand right under each other come out of the page as one block. A label starts at a line that is not a
        /// value (a name, or a diameter) and takes the value lines under it.
        /// </summary>
        private static List<SheetLabel> Records(List<SheetLabel> blocks)
        {
            var list = new List<SheetLabel>();
            foreach (var b in blocks)
            {
                SheetLabel? cur = null;
                foreach (var t in b.Lines)
                {
                    if (cur is null || !IsValue(t.Text.Trim())) list.Add(cur = new SheetLabel());
                    cur.Lines.Add(t);
                }
            }
            return list;
        }

        private static double? Num(SheetLabel l, Regex rx, int group = 1)
        {
            foreach (var t in l.Lines.Skip(1))
                if (rx.Match(t.Text.Trim()) is { Success: true } m) return double.Parse(m.Groups[group].Value, Inv);
            return null;
        }

        private void StructureLabels()
        {
            int same = 0;
            foreach (var l in _labels)
            {
                double? cl = Num(l, Cl), il = Num(l, Il);
                if (cl is null && il is null) continue;
                if (s.SectionLabel.IsMatch(l.First) || !In(l.Middle.X, l.Middle.Y)) continue;
                var hit = _structures.FirstOrDefault(t => string.Equals(t.Part.Name?.Trim(), l.First, StringComparison.OrdinalIgnoreCase));
                if (hit.Part is null) { Unknown(l); continue; }
                var part = hit.Part;
                var c = l.Corners();
                bool box = IsBox(part);
                double? top = part.Rim, bottom = box ? part.Rim - part.Height : part.Sump;
                bool levels = (cl is null || top is null || Math.Abs(cl.Value - top.Value) <= s.Level) && (il is null || bottom is null || Math.Abs(il.Value - bottom.Value) <= s.Level);
                var size = l.Lines.Select(t => Size.Match(t.Text)).FirstOrDefault(m => m.Success);
                if (box)
                {
                    bool depth = true;
                    if (size is not null)
                    {
                        double pl = double.Parse(size.Groups[1].Value, Inv), pw = double.Parse(size.Groups[2].Value, Inv), pd = double.Parse(size.Groups[3].Value, Inv);
                        depth = part.Height is null || Math.Abs(pd - part.Height.Value) <= 0.05;
                        var plan = new List<(string What, double Label, double Model)>();
                        if (part.Length is { } ml && Math.Abs(pl - ml) > 0.05) plan.Add(("length", pl, ml));
                        if (part.OuterSize is { } mw && Math.Abs(pw - mw) > 0.05) plan.Add(("width", pw, mw));
                        if (plan.Count > 0)
                            Add(true, $"{part.Name}: {string.Join(" and ", plan.Select(p => p.What))}", string.Join(", ", plan.Select(p => $"{p.What} {F(p.Label, "0.##")} m")), string.Join(", ", plan.Select(p => $"{p.What} {F(p.Model, "0.##")} m")),
                                $"{part.Name}: the label on the drawing gives a {string.Join(" and a ", plan.Select(p => $"{p.What} of {F(p.Label, "0.##")} m"))}; the model has {string.Join(" and ", plan.Select(p => $"{F(p.Model, "0.##")} m"))}. Correct the label or the model so both say the same.", Of(l, t => Size.IsMatch(t.Text)) ?? c);
                        else same++;
                    }
                    if (!levels || !depth)
                    {
                        var on = new List<string>(); var inModel = new List<string>();
                        if (cl is not null) on.Add("CL " + F(cl.Value)); if (il is not null) on.Add("IL " + F(il.Value));
                        if (size is not null) on.Add($"{F(double.Parse(size.Groups[3].Value, Inv), "0.##")} m deep");
                        if (top is not null) inModel.Add("top " + F(top.Value)); if (bottom is not null) inModel.Add("bottom " + F(bottom.Value));
                        if (part.Height is not null) inModel.Add($"{F(part.Height.Value, "0.##")} m high");
                        const string note = "The model box is the outer box of the structure, so it may include the slabs.";
                        Add(false, $"{part.Name}: levels and depth", string.Join(", ", on), string.Join(", ", inModel),
                            $"{part.Name}: the label on the drawing gives {Join(on.Select(t => t.EndsWith(" m deep") ? "a depth of " + t.Replace(" deep", "") : t).ToList())}; the model box has {Join(inModel.Select(t => t.EndsWith(" m high") ? "a height of " + t.Replace(" high", "") : t).ToList())}. {note} Team to confirm which values are right, then correct the label or the model.", Of(l, t => Cl.IsMatch(t.Text.Trim()) || Il.IsMatch(t.Text.Trim())) ?? c, note);
                    }
                    else same++;
                    continue;
                }
                if (levels) { same++; continue; }
                var d = new List<string>(); var mo = new List<string>();
                if (cl is not null && top is not null && Math.Abs(cl.Value - top.Value) > s.Level) { d.Add("CL " + F(cl.Value)); mo.Add("rim " + F(top.Value)); }
                if (il is not null && bottom is not null && Math.Abs(il.Value - bottom.Value) > s.Level) { d.Add("IL " + F(il.Value)); mo.Add("sump " + F(bottom.Value)); }
                Add(true, $"{part.Name}: levels", string.Join(", ", d), string.Join(", ", mo),
                    $"{part.Name}: the label on the drawing gives {Join(d)}; the model has {Join(mo)}. Correct the label or the model so both say the same.", c);
            }
            if (same > 0) r.Same.Add($"Structure labels: {same} printed sets of values (cover level, invert level, tank size) are the same as in the model.");
        }

        /// <summary>The outline of some lines of a label only (the line that holds the value in question).</summary>
        private static (double X, double Y)[]? Of(SheetLabel l, Func<SheetText, bool> which)
        {
            var lines = l.Lines.Where(which).ToList();
            return lines.Count == 0 ? null : new SheetLabel { Lines = lines }.Corners();
        }

        /// <summary>A label with levels whose name is not a structure of the model: its leader says what it points at.</summary>
        private void Unknown(SheetLabel l)
        {
            var tip = Tip(l);
            if (tip is null) return; // not a label of this model's file
            var (tx, ty) = tip.Value;
            if (!In(tx, ty)) return;
            var near = _structures.OrderBy(t => Dist(t.X, t.Y, tx, ty)).FirstOrDefault();
            if (near.Part is not null && Dist(near.X, near.Y, tx, ty) * M <= 1.0)
                Add(true, $"Label {l.First}: name", $"name {l.First}", $"name {near.Part.Name}",
                    $"The label {l.First} points at a structure that the model names {near.Part.Name}. Correct the name on the drawing or in the model so both say the same.", l.Corners());
            else
                Add(false, $"Label {l.First}: not in the model", $"label {l.First} with levels", "no structure with this name",
                    $"The drawing labels a structure {l.First} with levels, and model {o.Model} has no structure with this name. Team to confirm whether it belongs to this model.", l.Corners());
        }

        private List<SheetPath>? _leaders;
        /// <summary>The far end of the leader line that starts at the label, or null when the label has none.</summary>
        private (double X, double Y)? Tip(SheetLabel l)
        {
            _leaders ??= _own.Where(p => Layer(p, s.LeaderLayer) && p.Stroked && !p.Filled && p.Count is >= 2 and <= 5 && !(p.R > 0.97 && p.G > 0.97 && p.B > 0.97)).ToList();
            double best = 20; (double, double)? tip = null;
            foreach (var q in _leaders)
            {
                int n = q.Count - 1;
                double len = Dist(q.X[0], q.Y[0], q.X[n], q.Y[n]);
                if (len <= best) continue;
                if (l.DistanceTo(q.X[0], q.Y[0]) < 9) { best = len; tip = (q.X[n], q.Y[n]); }
                else if (l.DistanceTo(q.X[n], q.Y[n]) < 9) { best = len; tip = (q.X[0], q.Y[0]); }
            }
            return tip;
        }

        private void PipeLabels()
        {
            int same = 0, lost = 0;
            foreach (var l in _labels)
            {
                if (Dia.Match(l.First) is not { Success: true } dm || Num(l, Len) is not { } length || !In(l.Middle.X, l.Middle.Y)) continue;
                int dia = int.Parse(dm.Groups[1].Value, Inv);
                var (mx, my) = l.Middle;
                // The pipe the label is for: the one its leader points at, else the nearest one.
                var tip = Tip(l);
                var near = _pipes.Select(t => (t.Part, Gap: tip is { } at && ToLine(t.Line, at.X, at.Y) < 15 ? ToLine(t.Line, at.X, at.Y) - 1000 : ToLine(t.Line, mx, my))).Where(t => t.Gap < 120).OrderBy(t => t.Gap).ToList();
                if (near.Count == 0) { lost++; continue; }
                bool Fits((RefPart Part, double Gap) t) => Math.Abs(Flat(t.Part) - length) <= 0.006 && Math.Abs((t.Part.InnerSize ?? 0) * 1000 - dia) < 1;
                if (near.Any(Fits)) { same++; continue; }
                var p = near[0].Part;
                var on = new List<string>(); var mo = new List<string>();
                if (Math.Abs((p.InnerSize ?? 0) * 1000 - dia) >= 1) { on.Add($"diameter {dia} mm"); mo.Add($"diameter {F((p.InnerSize ?? 0) * 1000, "0")} mm"); }
                if (Math.Abs(Flat(p) - length) > 0.006) { on.Add($"length {F(length, "0.00")} m"); mo.Add($"length {F(Flat(p), "0.00")} m in plan"); }
                bool sure = near.Count == 1;
                Add(sure, $"Pipe {p.Name}: {(on.Count == 2 ? "diameter and length" : on[0].Split(' ')[0])}", string.Join(", ", on), string.Join(", ", mo),
                    $"Pipe {p.Name}: the label on the drawing gives a {Join(on)}; the model has a {Join(mo)}. " + (sure ? "Correct the label or the model so both say the same." : "More than one pipe is near this label, so team to confirm that the label is for this pipe, then correct the one that is wrong."), l.Corners());
            }
            if (lost > 0) r.Left.Add($"{lost} pipe {(lost == 1 ? "label has" : "labels have")} no pipe of the model near {(lost == 1 ? "it" : "them")}, so {(lost == 1 ? "it was" : "they were")} not compared.");
            if (same > 0) r.Same.Add($"Pipe labels: {same} printed diameters and lengths are the same as in the model (length in plan).");
        }

        private void SectionLabels()
        {
            if (s.SectionLayer.Length == 0) return;
            // A section mark is two crossing lines of one size.
            var lines = _own.Where(p => Layer(p, s.SectionLayer) && p.Count == 2 && Dist(p.X[0], p.Y[0], p.X[1], p.Y[1]) is > 12 and < 17).Select(p => (X: (p.X[0] + p.X[1]) / 2, Y: (p.Y[0] + p.Y[1]) / 2)).ToList();
            var marks = new List<(double X, double Y)>();
            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                    if (Dist(lines[i].X, lines[i].Y, lines[j].X, lines[j].Y) < 1 && !marks.Any(m => Dist(m.X, m.Y, lines[i].X, lines[i].Y) < 1))
                        marks.Add(((lines[i].X + lines[j].X) / 2, (lines[i].Y + lines[j].Y) / 2));
            int same = 0, lost = 0;
            double worst = 0;
            foreach (var l in _labels)
            {
                if (!s.SectionLabel.IsMatch(l.First) || Num(l, Il) is not { } il || !In(l.Middle.X, l.Middle.Y)) continue;
                var tip = Tip(l);
                if (tip is null || marks.Count == 0) { lost++; continue; }
                var mark = marks.OrderBy(m => Dist(m.X, m.Y, tip.Value.X, tip.Value.Y)).First();
                if (Dist(mark.X, mark.Y, tip.Value.X, tip.Value.Y) > 25) { lost++; continue; } // its mark is on the next sheet
                var levels = new List<(string Alignment, double Station, double Level)>();
                foreach (var (a, line) in _alignments)
                {
                    var (gap, station) = Station(a, line, mark.X, mark.Y);
                    if (gap * M > 3) continue;
                    foreach (var p in a.Profiles)
                        if (s.InvertProfile.IsMatch(p.Name) && p.Points.Count > 0) levels.Add((a.Name, station, LevelAt(p, station)));
                }
                if (levels.Count == 0) { lost++; continue; }
                var best = levels.OrderBy(t => Math.Abs(t.Level - il)).First();
                double diff = Math.Abs(best.Level - il);
                if (diff <= s.Level) { same++; worst = Math.Max(worst, diff); continue; }
                Add(true, $"Channel section {l.First}: invert level", "IL " + F(il), $"invert {F(best.Level)} at station {F(best.Station, "0.0")} of {best.Alignment}",
                    $"Channel section {l.First}: the label on the drawing gives IL {F(il)}; the invert profile of alignment {best.Alignment} in the model is at {F(best.Level)} there (station {F(best.Station, "0.0")}), {F(diff)} m different. Correct the label or the profile so both say the same.", l.Corners());
            }
            if (same > 0) r.Same.Add($"Channel sections: {same} printed invert levels are the same as the invert profiles of the model (largest difference {F(worst)} m).");
            if (lost > 0) r.Left.Add($"{lost} channel section {(lost == 1 ? "label" : "labels")} could not be followed to a section mark on this sheet (the mark is on the next sheet, or the label has no leader), so {(lost == 1 ? "its invert level was" : "their invert levels were")} not compared.");
        }

        private static (double Gap, double Station) Station(RefAlignment a, List<(double X, double Y)> line, double x, double y)
        {
            double best = double.MaxValue, station = 0;
            for (int i = 1; i < line.Count; i++)
            {
                double dx = line[i].X - line[i - 1].X, dy = line[i].Y - line[i - 1].Y, d2 = dx * dx + dy * dy;
                double t = d2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((x - line[i - 1].X) * dx + (y - line[i - 1].Y) * dy) / d2));
                double gap = Dist(x, y, line[i - 1].X + t * dx, line[i - 1].Y + t * dy);
                if (gap < best) { best = gap; station = a.Points[i - 1][0] + t * (a.Points[i][0] - a.Points[i - 1][0]); }
            }
            return (best, station);
        }

        private static double LevelAt(RefProfile p, double station)
        {
            var pts = p.Points;
            if (station <= pts[0][0]) return pts[0][1];
            for (int i = 1; i < pts.Count; i++)
                if (station <= pts[i][0]) { double t = (station - pts[i - 1][0]) / Math.Max(1e-9, pts[i][0] - pts[i - 1][0]); return pts[i - 1][1] + t * (pts[i][1] - pts[i - 1][1]); }
            return pts[pts.Count - 1][1];
        }

        // ---------------- what was left out, and the dates ----------------

        private void Rest()
        {
            r.Left.AddRange(s.NotCompared);
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            known.UnionWith(s.Symbols.Select(k => k.Layer)); known.UnionWith(s.PipeLayers); known.UnionWith(s.ChannelLayers); known.UnionWith(s.Outlines.Select(k => k.Layer));
            known.UnionWith(s.Others.Select(k => k.Layer)); known.Add(s.SectionLayer); known.Add(s.LeaderLayer);
            var other = _own.Select(p => p.Short).Distinct(StringComparer.OrdinalIgnoreCase).Where(l => !known.Contains(l)).OrderBy(l => l).ToList();
            if (other.Count > 0) r.Left.Add($"Layers of {file} on this sheet that the check does not compare: {string.Join(", ", other)}.");
            r.Left.Add($"Everything that is not drawn from {file} (roads, structures, other networks, the background) was not compared: it belongs to other models.");
        }

        private void Dates()
        {
            if (o.ModelDate is not { } md) return;
            // The revision table: a column headed DATE with one date per revision under it.
            DateTime? revision = null;
            foreach (var l in sheet.Labels())
            {
                if (!l.First.Equals("DATE", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var t in l.Lines.Skip(1))
                    if (DateTime.TryParseExact(t.Text.Trim(), ["dd/MM/yyyy", "d/M/yyyy", "dd.MM.yyyy", "dd-MM-yyyy"], Inv, DateTimeStyles.None, out var d) && (revision is null || d > revision)) revision = d;
            }
            if (revision is null || revision.Value.Date == md.Date) return;
            r.DateNote = revision.Value.Date > md.Date
                ? $"The last revision of the sheet is dated {revision:dd/MM/yyyy} and the model data was {o.ModelDateWord} on {md:dd/MM/yyyy}: the model data is older than the sheet, so a difference can be a change that is not in this model data yet."
                : $"The last revision of the sheet is dated {revision:dd/MM/yyyy} and the model data was {o.ModelDateWord} on {md:dd/MM/yyyy}: the model is newer than the sheet, so a difference can be a change that is not on the sheet yet.";
        }

        // ---------------- geometry ----------------

        private static double Dist(double x0, double y0, double x1, double y1) => Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        private static string Capital(string t) => t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t.Substring(1);
        private static string Join(List<string> parts) => parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];

        private static double ToLine(List<(double X, double Y)> line, double x, double y)
        {
            double best = double.MaxValue;
            for (int i = 1; i < line.Count; i++)
            {
                double dx = line[i].X - line[i - 1].X, dy = line[i].Y - line[i - 1].Y, d2 = dx * dx + dy * dy;
                double t = d2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((x - line[i - 1].X) * dx + (y - line[i - 1].Y) * dy) / d2));
                best = Math.Min(best, Dist(x, y, line[i - 1].X + t * dx, line[i - 1].Y + t * dy));
            }
            return best;
        }

        /// <summary>Points along the outline of a drawn path, one every "step" page points.</summary>
        private static IEnumerable<(double X, double Y)> Sample(SheetPath p, double step)
        {
            if (p.Count == 1) yield return (p.X[0], p.Y[0]);
            for (int i = 1; i < p.Count; i++)
            {
                double dx = p.X[i] - p.X[i - 1], dy = p.Y[i] - p.Y[i - 1];
                int n = (int)(Math.Sqrt(dx * dx + dy * dy) / step) + 1;
                for (int k = 0; k < n; k++) yield return (p.X[i - 1] + dx * (k + 0.5) / n, p.Y[i - 1] + dy * (k + 0.5) / n);
            }
        }

        /// <summary>"count" points spread from 2% to 98% of a line.</summary>
        private static List<(double X, double Y)> Along(List<(double X, double Y)> line, int count)
        {
            double total = 0;
            for (int i = 1; i < line.Count; i++) total += Dist(line[i - 1].X, line[i - 1].Y, line[i].X, line[i].Y);
            var list = new List<(double, double)>();
            for (int k = 0; k < count; k++) list.Add(At(line, total * (0.02 + 0.96 * k / (count - 1))));
            return list;
        }

        private static List<(double X, double Y)> Every(List<(double X, double Y)> line, double step)
        {
            double total = 0;
            for (int i = 1; i < line.Count; i++) total += Dist(line[i - 1].X, line[i - 1].Y, line[i].X, line[i].Y);
            var list = new List<(double, double)>();
            for (double d = step / 2; d < total; d += step) list.Add(At(line, d));
            return list;
        }

        private static (double X, double Y) At(List<(double X, double Y)> line, double d)
        {
            for (int i = 1; i < line.Count; i++)
            {
                double len = Dist(line[i - 1].X, line[i - 1].Y, line[i].X, line[i].Y);
                if (d <= len || i == line.Count - 1) { double t = len < 1e-12 ? 0 : Math.Min(1, d / len); return (line[i - 1].X + t * (line[i].X - line[i - 1].X), line[i - 1].Y + t * (line[i].Y - line[i - 1].Y)); }
                d -= len;
            }
            return line[0];
        }

        /// <summary>Drawn pieces whose boxes touch (within "gap" points) are one object.</summary>
        private static List<(double X0, double Y0, double X1, double Y1)> Components(List<SheetPath> paths, double gap)
        {
            var boxes = paths.Select(p => p.Box).ToList();
            var label = new int[boxes.Count];
            for (int i = 0; i < label.Length; i++) label[i] = -1;
            var result = new List<(double, double, double, double)>();
            for (int i = 0; i < boxes.Count; i++)
            {
                if (label[i] >= 0) continue;
                var stack = new Stack<int>(); stack.Push(i); label[i] = result.Count;
                var b = boxes[i];
                while (stack.Count > 0)
                {
                    var j = boxes[stack.Pop()];
                    b = (Math.Min(b.X0, j.X0), Math.Min(b.Y0, j.Y0), Math.Max(b.X1, j.X1), Math.Max(b.Y1, j.Y1));
                    for (int k = 0; k < boxes.Count; k++)
                        if (label[k] < 0 && boxes[k].X0 <= j.X1 + gap && boxes[k].X1 >= j.X0 - gap && boxes[k].Y0 <= j.Y1 + gap && boxes[k].Y1 >= j.Y0 - gap) { label[k] = result.Count; stack.Push(k); }
                }
                result.Add(b);
            }
            return result;
        }

        /// <summary>Points that lie within "reach" of each other, as groups.</summary>
        private static List<List<(double X, double Y)>> Clusters(List<(double X, double Y)> points, double reach)
        {
            var groups = new List<List<(double X, double Y)>>();
            if (points.Count == 0) return groups;
            var cells = new Dictionary<(long, long), List<int>>();
            for (int i = 0; i < points.Count; i++)
            {
                var key = ((long)Math.Floor(points[i].X / reach), (long)Math.Floor(points[i].Y / reach));
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
                list.Add(i);
            }
            var done = new HashSet<(long, long)>();
            foreach (var start in cells.Keys)
            {
                if (!done.Add(start)) continue;
                var group = new List<(double X, double Y)>();
                var stack = new Stack<(long, long)>(); stack.Push(start);
                while (stack.Count > 0)
                {
                    var c = stack.Pop();
                    group.AddRange(cells[c].Select(i => points[i]));
                    for (long dx = -1; dx <= 1; dx++)
                        for (long dy = -1; dy <= 1; dy++)
                        {
                            var k = (c.Item1 + dx, c.Item2 + dy);
                            if (cells.ContainsKey(k) && done.Add(k)) stack.Push(k);
                        }
                }
                groups.Add(group);
            }
            return groups;
        }
    }

    /// <summary>Points in a grid of cells, to ask quickly whether one lies near a place.</summary>
    private sealed class PointGrid(double cell)
    {
        private readonly Dictionary<(long, long), List<(double X, double Y)>> _cells = [];
        public void Add(double x, double y)
        {
            var key = ((long)Math.Floor(x / cell), (long)Math.Floor(y / cell));
            if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
            list.Add((x, y));
        }
        public bool Near(double x, double y, double reach)
        {
            long cx = (long)Math.Floor(x / cell), cy = (long)Math.Floor(y / cell);
            int span = (int)Math.Ceiling(reach / cell);
            for (long i = cx - span; i <= cx + span; i++)
                for (long j = cy - span; j <= cy + span; j++)
                    if (_cells.TryGetValue((i, j), out var list))
                        foreach (var p in list)
                            if ((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y) <= reach * reach) return true;
            return false;
        }
    }
}
