using System.Globalization;
using BimChecker.Core.Engine;

namespace BimChecker.Core.Reference;

/// <summary>How much a finding matters (agreed with Ghazaly, 2026-12-23).</summary>
public static class FindingLevels
{
    public const string Issue = "issue";
    /// <summary>Listed so the team can give a justification, e.g. a connection to an existing utility.</summary>
    public const string Minor = "minor";
    /// <summary>Listed, but the team can ignore it.</summary>
    public const string Ignore = "ignore";

    public static string NameOf(string? level) => level switch { Issue => "Issue", Minor => "Minor", Ignore => "Can be ignored", _ => "" };
}

/// <summary>
/// Looks for false geometry: modelling that is wrong to the eye whatever the design is. It never checks design values
/// (cover, spacing, clearances, slopes). Works on the collected geometry only, so it can be tested without Civil 3D.
/// A pipe whose route between its ends is not known is never judged on its route; the notes say how many were left out.
/// </summary>
public sealed class FalseGeometry
{
    public const string Prefix = "falseGeometry.";
    public const string MissesChamber = "missesChamber", MissingPole = "missingPole", EndsInNothing = "endsInNothing", NoFitting = "noFitting",
        Clash = "clash", OtherSystem = "otherSystem", LeavesDuctBank = "leavesDuctBank", LoosePart = "loosePart", TinyPiece = "tinyPiece",
        FarAway = "farAway", Doubled = "doubled";

    public static readonly IReadOnlyList<string> All =
        [MissesChamber, MissingPole, EndsInNothing, NoFitting, Clash, OtherSystem, LeavesDuctBank, LoosePart, TinyPiece, FarAway, Doubled];

    private const int MostPictures = 100;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly ReferenceModel _m;
    private readonly ModelSnapshot _out;
    private readonly IDictionary<string, double> _tolerances;
    private readonly double _mm;
    private readonly List<Line> _lines = [];
    private readonly Dictionary<string, RefPart> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _typeOf = new();
    private readonly Grid _grid;

    /// <summary>A pipe with its centreline and system.</summary>
    private sealed class Line
    {
        public RefPart Part = null!;
        public int Index;
        public IList<double[]> Points = [];
        public double Size;
        public bool Known;
        public string? Type;
        public bool Dry;
        public double[] Min = [0, 0, 0], Max = [0, 0, 0];
    }

    private FalseGeometry(ReferenceModel m, ModelSnapshot output, IDictionary<string, double> tolerances, double unitsPerMm)
    {
        _m = m;
        _out = output;
        _tolerances = tolerances;
        _mm = unitsPerMm;
        foreach (var n in m.Networks)
            _typeOf[n.Kind + "|" + n.Name] = NetworkClassifier.Suggest(n, m.PartsOf(n).ToList(), m.FileName).Type
                // The code and the layer or Uniclass disagree: the name says what the network is, the rest is what to check.
                ?? NetworkClassifier.CodeType(n.Name);
        foreach (var p in m.Parts)
        {
            _byId[p.Id] = p;
            if (p.Start is null || p.End is null) continue;
            var points = PipePath.Centreline(p);
            var line = new Line { Part = p, Index = _lines.Count, Points = points, Size = Size(p), Known = PipePath.Known(p), Type = TypeOf(p) };
            line.Dry = NetworkTypes.Find(line.Type)?.Dry ?? false;
            // A route that is not known can leave the straight line by this much: found by neighbours, never judged itself.
            var pad = line.Size / 2;
            line.Min = [points.Min(q => q[0]) - pad, points.Min(q => q[1]) - pad, points.Min(q => q[2]) - pad];
            line.Max = [points.Max(q => q[0]) + pad, points.Max(q => q[1]) + pad, points.Max(q => q[2]) + pad];
            _lines.Add(line);
        }
        _grid = new Grid(_lines, 10000 * _mm);
    }

    /// <summary>Runs the 11 checks and puts the results in the snapshot's "falseGeometry.*" collections.</summary>
    public static void Run(ReferenceModel m, ModelSnapshot output, IDictionary<string, double> tolerances, double unitsPerMm)
    {
        var g = new FalseGeometry(m, output, tolerances, unitsPerMm);
        foreach (var (name, check) in new (string, Action)[]
        {
            (MissesChamber, g.CheckChambers), (MissingPole, g.CheckPoles), (EndsInNothing, g.CheckEnds), (NoFitting, g.CheckJoints),
            (Clash, g.CheckClashes), (OtherSystem, g.CheckSystems), (LeavesDuctBank, g.CheckDuctBanks), (LoosePart, g.CheckLoose),
            (TinyPiece, g.CheckTiny), (FarAway, g.CheckFar), (Doubled, g.CheckDoubled),
        })
        {
            try { check(); }
            catch (Exception ex)
            {
                output.Collections.Remove(Prefix + name);
                output.CollectionNotes[Prefix + name] = "The check stopped with an error: " + ex.Message;
            }
        }
    }

    // ---------------- 1. pipe misses its chamber ----------------

    /// <summary>A pressure pipe passes under the floor or over the top of a chamber of its own system instead of through it.</summary>
    private void CheckChambers()
    {
        var list = Start(MissesChamber);
        int unknown = 0;
        foreach (var s in _m.Parts.Where(p => p.Kind == "Structure" && p.Location is not null && p.Rim is not null && p.Sump is not null && p.Rim > p.Sump))
        {
            var type = TypeOf(s);
            if (type is null || NetworkTypes.Find(type)?.Dry == true) continue;
            var half = Math.Min(s.OuterSize ?? 0, s.Length ?? s.OuterSize ?? 0) / 2;
            if (half <= 0) continue;
            Line? missed = null;
            double[]? where = null;
            bool through = false, unsure = false;
            foreach (var l in _grid.Near(s.Location!, half).Where(l => l.Part.Kind == "PressurePipe" && l.Type == type))
            {
                // Only a pipe that crosses the middle of the chamber is meant to go through it.
                var (d, at) = Nearest(l.Points, s.Location!, plan: true);
                if (d > half * 0.6) continue;
                if (at[2] >= s.Sump && at[2] <= s.Rim) { through = true; break; }
                if (!l.Known) { unsure = true; continue; }
                (missed, where) = (l, at);
            }
            if (through) continue;
            if (missed is null) { if (unsure) unknown++; continue; }
            bool under = where![2] < s.Sump;
            var gap = under ? s.Sump!.Value - where[2] : where[2] - s.Rim!.Value;
            Add(list, s, s.Location!, $"{missed.Part.Name} passes {(under ? "under the floor" : "over the top")} of {s.Name}, not through it: its centre is {M(gap)} {(under ? "below the floor" : "above the top")}.",
                $"Check the level of {s.Name} and {missed.Part.Name}, so the pipe goes through the chamber", FindingLevels.Issue, [missed.Part], Direction(missed.Points), 4000);
        }
        Note(MissesChamber, unknown, "chamber", "the pipe's bends could not be read");
    }

    // ---------------- 2. ducts turn out to a missing pole ----------------

    /// <summary>Two lighting ducts go out to a point and come back, and nothing stands there.</summary>
    private void CheckPoles()
    {
        var ducts = _lines.Where(l => l.Type == "street-lighting").ToList();
        if (ducts.Count > 0 && !_m.Blocks.Any(IsPole) && !_m.Parts.Any(p => p.Kind == "Structure" && TypeOf(p) == "street-lighting"))
        {
            Skip(MissingPole, "The model has no lighting poles, so ducts that turn out to a pole could not be told apart.");
            return;
        }
        var list = Start(MissingPole);
        var near = T("poleMm", 1000);
        var join = 50 * _mm;
        var done = new HashSet<Line>();
        foreach (var a in ducts)
            foreach (var end in Ends(a))
                foreach (var b in _grid.Near(end.At, join))
                {
                    if (b == a || b.Type != "street-lighting" || done.Contains(b) && done.Contains(a)) continue;
                    var other = Ends(b).Where(e => PipePath.Space(e.At, end.At) <= join).ToList();
                    if (other.Count == 0) continue;
                    // The two legs leave the point in nearly the same direction: out and back again.
                    if (PlanAngle(end.Out, other[0].Out) > 60) continue;
                    if (Length(a.Points) < 1000 * _mm || Length(b.Points) < 1000 * _mm) continue;
                    if (SomethingStands(end.At, near)) continue;
                    done.Add(a); done.Add(b);
                    Add(list, a.Part, end.At, $"{a.Part.Name} and {b.Part.Name} go out to a point and come back, but there is no pole there. They may connect to something that is not in this model.",
                        "Add the missing pole, or write what the ducts connect to", FindingLevels.Minor, [b.Part], Direction(a.Points), 6000);
                }
    }

    // ---------------- 3. duct ends in nothing ----------------

    /// <summary>A duct or cable end with no pole, chamber or other duct near it. Ordinary open ends of dry utilities are not listed.</summary>
    private void CheckEnds()
    {
        var list = Start(EndsInNothing);
        var near = T("nearEndMm", 1500);
        foreach (var l in _lines.Where(l => l.Dry && !IsBank(l)))
        {
            if (Length(l.Points) < 150 * _mm) continue;
            var ends = Ends(l).ToList();
            var open = new List<double[]>();
            for (int i = 0; i < 2; i++)
            {
                var (at, far) = (ends[i].At, ends[1 - i].At);
                if (SomethingStands(at, near)) continue;
                // Parts joined to the other end belong to this same run, so they do not count as something at this end.
                if (_grid.Near(at, near).Any(o => o != l && Nearest(o.Points, at, plan: false).D <= near + o.Size / 2 && !Ends(o).Any(e => PipePath.Space(e.At, far) <= 50 * _mm))) continue;
                open.Add(at);
            }
            if (open.Count == 0) continue;
            Add(list, l.Part, open[0], (open.Count == 2 ? $"Both ends of {l.Part.Name} have" : $"One end of {l.Part.Name} has") + $" nothing near: no pole, chamber or other duct within {M(near)}. It may connect to something that is not in this model.",
                "Connect or remove the end, or write what it connects to (an existing utility, another package)", FindingLevels.Minor, [], Direction(l.Points), 6000);
        }
    }

    // ---------------- 4. pipes meet without a fitting ----------------

    /// <summary>Two ends of the same system face each other with a small gap or step and nothing joins them.</summary>
    private void CheckJoints()
    {
        var list = Start(NoFitting);
        double least = 5 * _mm, most = T("jointGapMm", 100);
        var done = new HashSet<string>();
        foreach (var a in _lines)
            foreach (var end in Ends(a))
            {
                (double G, Line L)? best = null;
                foreach (var b in _grid.Near(end.At, most))
                {
                    if (b == a || b.Type != a.Type || b.Part.NetworkKind != a.Part.NetworkKind || Joined(a.Part, b.Part) || IsBank(a) != IsBank(b)) continue;
                    foreach (var e in Ends(b))
                    {
                        var g = PipePath.Space(e.At, end.At);
                        if (g > most || best is { } x && g >= x.G || PlanAngle(end.Out, e.Out) < 120) continue;
                        best = (g, b);
                    }
                }
                if (best is not { } hit) continue;
                // Pressure pipes that touch but are not connected count too; other pipes only when there is a real gap.
                bool wetPressure = a.Part.Kind == "PressurePipe" && !a.Dry;
                if (hit.G < least && !(wetPressure && Open(a.Part) && Open(hit.L.Part))) continue;
                if (FittingAt(end.At, Math.Max(most, a.Size * 1.5)) || StructureAt(end.At)) continue;
                var key = string.CompareOrdinal(a.Part.Id, hit.L.Part.Id) < 0 ? a.Part.Id + hit.L.Part.Id : hit.L.Part.Id + a.Part.Id;
                if (!done.Add(key)) continue;
                var sizes = !a.Dry && Math.Abs(a.Size - hit.L.Size) > 5 * _mm ? $" Their sizes differ ({Mm(a.Size)} and {Mm(hit.L.Size)} mm), so a reducer may be missing." : "";
                Add(list, a.Part, end.At, (hit.G < least ? $"{a.Part.Name} and {hit.L.Part.Name} touch but are not connected." : $"{a.Part.Name} and {hit.L.Part.Name} meet with a {Mm(hit.G)} mm gap or step and no fitting.") + sizes,
                    "Join the two ends, with a fitting if one is needed. This can be ignored", FindingLevels.Ignore, [hit.L.Part], Direction(a.Points), Math.Max(1000, a.Size / _mm * 4));
            }
    }

    // ---------------- 5. clash inside the model ----------------

    /// <summary>Two parts of this model use the same space. A service inside its casing or duct bank is normal.</summary>
    private void CheckClashes()
    {
        var list = Start(Clash);
        var deep = T("clashMm", 20);
        int unknown = 0;
        for (int i = 0; i < _lines.Count; i++)
        {
            var a = _lines[i];
            foreach (var b in _grid.Near(a))
            {
                if (b.Index <= i || Joined(a.Part, b.Part) || a.Size <= 0 || b.Size <= 0) continue;
                var touch = (Thin(a) + Thin(b)) / 2 - deep;
                if (touch <= 0) continue;
                var (d, pa, pb, angle) = Closest(a.Points, b.Points);
                if (d >= touch) continue;
                // End to end or side by side in one run, a casing around its service, or a branch from its main: not a clash.
                var big = Math.Max(a.Size, b.Size);
                if (angle < 15 || Ends(a).Any(e => PipePath.Space(e.At, pa) < big) || Ends(b).Any(e => PipePath.Space(e.At, pb) < big)) continue;
                if (!a.Known || !b.Known) { unknown++; continue; }
                double[] at = [(pa[0] + pb[0]) / 2, (pa[1] + pb[1]) / 2, (pa[2] + pb[2]) / 2];
                Add(list, a.Part, at, $"{a.Part.Name} and {b.Part.Name} go through each other (overlap {M(touch + deep - d)}).",
                    $"Move {a.Part.Name} or {b.Part.Name} so they do not share the same space", FindingLevels.Issue, [b.Part], Direction(a.Points), Math.Max(3000, big / _mm * 5));
            }
        }
        var structures = _m.Parts.Where(p => p.Kind == "Structure" && p.Location is not null && p.Rim is not null && p.Sump is not null && p.OuterSize > 0).ToList();
        for (int i = 0; i < structures.Count; i++)
            for (int j = i + 1; j < structures.Count; j++)
            {
                var (a, b) = (structures[i], structures[j]);
                if (Same(a.Location!, b.Location!)) continue; // listed as doubled
                if (Math.Min(a.Rim!.Value, b.Rim!.Value) - Math.Max(a.Sump!.Value, b.Sump!.Value) <= deep) continue;
                if (!Overlap(a, b, deep)) continue;
                // A manhole in or at the edge of a much larger tank can be its inlet or outlet, so the team says what it is.
                double sa = Math.Max(a.OuterSize!.Value, a.Length ?? 0), sb = Math.Max(b.OuterSize!.Value, b.Length ?? 0);
                bool tank = Math.Max(sa, sb) > 5 * Math.Min(sa, sb);
                Add(list, a, a.Location!, $"{a.Name} and {b.Name} stand in each other." + (tank ? " One is much larger, so this may be the inlet or outlet of a tank." : ""),
                    tank ? $"Move {a.Name}, or write why it stands there" : $"Move {a.Name} or {b.Name}", tank ? FindingLevels.Minor : FindingLevels.Issue, [b],
                    [b.Location![0] - a.Location![0], b.Location![1] - a.Location![1]], Math.Max(3000, 1.2 * Math.Max(Narrow(a), Narrow(b)) / _mm));
            }
        Note(Clash, unknown, "possible clash", "the bends of a cable or duct could not be read");
    }

    // ---------------- 6. parts of another system ----------------

    /// <summary>
    /// Parts that do not belong to the model's system, by network code, Uniclass system and layer. Gravity or pressure is
    /// not used: a pressurised storm line is still storm.
    /// </summary>
    private void CheckSystems()
    {
        var typed = _m.Parts.Select(p => (Part: p, Type: TypeOf(p))).Where(x => x.Type is not null).ToList();
        if (typed.Count == 0) { Skip(OtherSystem, _m.Parts.Count == 0 ? "The model has no pipe or pressure networks." : "The network names, Uniclass codes and layers do not say what system the parts belong to."); return; }
        var main = typed.GroupBy(x => x.Type!).OrderByDescending(g => g.Count()).First();
        var list = Start(OtherSystem);
        bool one = main.Count() >= typed.Count * 0.7;
        if (!one) _out.CollectionNotes[Prefix + OtherSystem] = "The model holds several systems in similar numbers, so no main system was taken; only parts whose layer or Uniclass disagrees with their network are listed.";
        foreach (var g in _m.Parts.GroupBy(p => p.NetworkKind + "|" + p.Network))
        {
            var type = _typeOf.TryGetValue(g.Key, out var t) ? t : null;
            var parts = g.ToList();
            if (type is null) continue;
            var name = parts[0].Network;
            if (one && type != main.Key)
            {
                Group(list, parts, $"Network {name} is {Word(type)}, but this is a {Word(main.Key)} model.", $"Move the network to its own model, or check its name, layer and Uniclass");
                continue;
            }
            foreach (var u in parts.GroupBy(p => NetworkClassifier.SystemType(p)).Where(u => u.Key is not null && u.Key != type))
                Group(list, u.ToList(), $"in network {name} have a Uniclass system for {Word(u.Key!)}, but the network is {Word(type)}.", "Check whether the parts belong here, then correct the Uniclass code or move them");
            foreach (var u in parts.Where(p => NetworkClassifier.LayerType(p.Layer) is { } lt && lt != type).GroupBy(p => p.Layer))
                Group(list, u.ToList(), $"in network {name} are on layer {u.Key}, a {Word(NetworkClassifier.LayerType(u.Key)!)} layer, but the network is {Word(type)}.", $"Move them to the {Word(type)} layer, or to the right model if they do not belong here");
        }
    }

    private void Group(List<SnapshotItem> list, List<RefPart> parts, string problem, string fix)
    {
        var item = new SnapshotItem
        {
            Id = parts[0].Id, ElementName = parts.Count == 1 ? parts[0].Name : $"{parts.Count} parts", Category = KindName(parts[0]),
            Name = problem.StartsWith("in ", StringComparison.Ordinal) ? (parts.Count == 1 ? "1 part " : $"{parts.Count} parts ") + (parts.Count == 1 ? problem.Replace(" have a ", " has a ").Replace(" are on ", " is on ") : problem) : problem,
            Suggested = fix, Level = FindingLevels.Issue, OtherIds = parts.Skip(1).Select(p => p.Id).ToList(),
        };
        list.Add(item);
    }

    // ---------------- 7. cable leaves its duct bank ----------------

    /// <summary>A cable that runs inside a duct bank for part of the way and outside it, above or below, for another part.</summary>
    private void CheckDuctBanks()
    {
        var banks = _lines.Where(l => IsBank(l) && l.Known).ToList();
        var cables = _lines.Where(l => l.Dry && !IsBank(l)).ToList();
        if (banks.Count == 0) { Pass(LeavesDuctBank, "The model has no duct banks with a size."); return; }
        var list = Start(LeavesDuctBank);
        int unknown = 0;
        double step = 500 * _mm, slack = T("ductBankMm", 50);
        foreach (var c in cables)
        {
            var close = _grid.Near(c).Where(b => banks.Contains(b) && Direction(b.Points) is var d && LineAngle(d, Direction(c.Points)) < 45).ToList();
            if (close.Count == 0) continue;
            double inside = 0, outside = 0, worst = 0;
            double[]? where = null;
            Line? from = null;
            foreach (var q in Samples(c.Points, step))
            {
                double? off = null;
                Line? bank = null;
                foreach (var b in close)
                {
                    var (d, at) = Nearest(b.Points, q.At, plan: true);
                    if (d > Width(b) / 2 - c.Size / 4 || !Beside(b.Points, q.At) || LineAngle(Direction(b.Points), q.Dir) > 20) continue;
                    var o = Math.Max(0, Math.Abs(q.At[2] - at[2]) - Height(b) / 2);
                    if (off is null || o < off) (off, bank) = (o, b);
                }
                if (off is null) continue;
                if (off <= slack) inside += step;
                else { outside += step; if (off > worst) (worst, where, from) = (off.Value, q.At, bank); }
            }
            if (inside < 2 * step || outside < 2 * step) continue;
            if (!c.Known) { unknown++; continue; }
            Add(list, c.Part, where!, $"{c.Part.Name} leaves {from!.Part.Name}: it runs outside the duct bank for about {Math.Round(outside / (1000 * _mm)).ToString(Inv)} m, up to {M(worst)} away.",
                $"Check the levels of {c.Part.Name} and {from.Part.Name}", FindingLevels.Issue, [from.Part], Direction(from.Points), 15000);
        }
        Note(LeavesDuctBank, unknown, "cable", "the bends could not be read");
    }

    // ---------------- 8. loose part ----------------

    /// <summary>A pressure pipe, fitting or valve of a wet network connected to nothing and touching nothing.</summary>
    private void CheckLoose()
    {
        var list = Start(LoosePart);
        foreach (var p in _m.Parts.Where(p => p.NetworkKind == "pressure" && p.Connected is { Count: 0 }))
        {
            var type = TypeOf(p);
            if (NetworkTypes.Find(type)?.Dry == true) continue;
            if (_m.Parts.Count(q => q.Network == p.Network && q.NetworkKind == "pressure") < 2) continue;
            var at = p.Location ?? p.Start;
            if (at is null) continue;
            Add(list, p, at, $"{p.Name} is not connected to anything.", $"Connect {p.Name}, or delete it if it was left behind", FindingLevels.Minor, [],
                p.Start is not null && p.End is not null ? [p.End[0] - p.Start[0], p.End[1] - p.Start[1]] : [1, 0], 4000);
        }
    }

    // ---------------- 9. tiny piece ----------------

    private void CheckTiny()
    {
        var list = Start(TinyPiece);
        var most = T("tinyPieceMm", 150);
        foreach (var l in _lines)
        {
            var length = Length(l.Points);
            if (length >= most) continue;
            Add(list, l.Part, l.Points[0], $"{l.Part.Name} is only {Mm(length)} mm long.", "Join it to the next piece, or delete it. This can be ignored", FindingLevels.Ignore, [], Direction(l.Points), 1500);
        }
    }

    // ---------------- 10. far from the model ----------------

    /// <summary>
    /// A few objects standing alone, very far from everything else, or far and at level 0 while the model is not.
    /// A rail or road model can have real parts at several places kilometres apart, so distance alone is not enough.
    /// </summary>
    private void CheckFar()
    {
        var things = _m.Parts.Select(p => (Id: p.Id, Name: p.Name ?? p.Id, Kind: KindName(p), At: Middle(p), Net: (p.Connected?.Count ?? 0) > 0))
            .Concat(_m.Blocks.Select(b => (Id: b.Id, Name: b.Name, Kind: "Block", At: (double[]?)(b.Min is not null && b.Max is not null
                ? [(b.Min[0] + b.Max[0]) / 2, (b.Min[1] + b.Max[1]) / 2, b.Position[2]] : b.Position), Net: false)))
            .Where(x => x.At is not null).ToList();
        if (things.Count < 10) { Skip(FarAway, "Too few parts and blocks in the model to say where the model is."); return; }
        var list = Start(FarAway);
        var far = T("farAwayMm", 1000000);
        // Places: things in the same or neighbouring squares belong together.
        var cells = things.GroupBy(t => ((long)Math.Floor(t.At![0] / far), (long)Math.Floor(t.At![1] / far))).ToDictionary(g => g.Key, g => g.ToList());
        var places = new List<List<(string Id, string Name, string Kind, double[]? At, bool Net)>>();
        while (cells.Count > 0)
        {
            var queue = new Queue<(long X, long Y)>();
            queue.Enqueue(cells.Keys.First());
            var place = new List<(string, string, string, double[]?, bool)>();
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                if (!cells.TryGetValue(c, out var here)) continue;
                cells.Remove(c);
                place.AddRange(here);
                for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) queue.Enqueue((c.X + dx, c.Y + dy));
            }
            places.Add(place);
        }
        var level = Median(things.Select(t => t.At![2]));
        bool Alone(List<(string Id, string Name, string Kind, double[]? At, bool Net)> p) => p.Count <= 3 && p.Count < things.Count / 4.0 && !p.Any(t => t.Net);
        var body = places.Where(p => !Alone(p)).SelectMany(p => p).Select(t => t.At!).ToList();
        if (body.Count == 0) return;
        foreach (var t in places.Where(Alone).SelectMany(p => p))
        {
            var d = body.Min(b => PipePath.Plan(b, t.At!));
            bool zero = Math.Abs(t.At![2]) < 10 * _mm && Math.Abs(level) > 2000 * _mm;
            if (d < far || !zero && d < 10 * far) continue;
            list.Add(new SnapshotItem
            {
                Id = t.Id, ElementName = t.Name, Category = t.Kind, Level = FindingLevels.Issue, At = t.At,
                Name = $"{t.Name} is about {Distance(d)} away from the rest of the model, at level {t.At[2].ToString("0.##", Inv)}.", Suggested = "Delete it, or move it to its place",
            });
        }
    }

    // ---------------- 11. doubled part ----------------

    private void CheckDoubled()
    {
        var list = Start(Doubled);
        for (int i = 0; i < _lines.Count; i++)
        {
            var a = _lines[i];
            foreach (var b in _grid.Near(a))
            {
                if (b.Index <= i || Math.Abs(a.Size - b.Size) > 5 * _mm || Length(a.Points) < 50 * _mm) continue;
                RefPart p = a.Part, q = b.Part;
                if (!(Same(p.Start!, q.Start!) && Same(p.End!, q.End!) || Same(p.Start!, q.End!) && Same(p.End!, q.Start!))) continue;
                if (a.Known && b.Known && Math.Abs(Length(a.Points) - Length(b.Points)) > 50 * _mm) continue;
                Add(list, q, q.Start!, $"{q.Name} lies exactly on {p.Name}.", $"Delete {q.Name} or {p.Name} after checking which one holds the data", FindingLevels.Issue, [p], Direction(b.Points), 4000);
            }
        }
        foreach (var kind in _m.Parts.Where(p => p.Location is not null).GroupBy(p => p.Kind))
        {
            var seen = new List<RefPart>();
            foreach (var p in kind)
            {
                if (seen.FirstOrDefault(s => Same(s.Location!, p.Location!)) is { } first)
                    Add(list, p, p.Location!, $"{p.Name} stands exactly on {first.Name}.", $"Delete {p.Name} or {first.Name} after checking which one holds the data", FindingLevels.Issue, [first], [1, 0], 4000);
                else seen.Add(p);
            }
        }
        foreach (var g in _m.Blocks.GroupBy(b => (b.Name, b.Layer)))
        {
            var seen = new List<RefBlock>();
            foreach (var b in g)
            {
                if (seen.FirstOrDefault(s => Same(s.Position, b.Position) && Math.Abs(s.Rotation - b.Rotation) < 0.1 && Math.Abs(s.Scale - b.Scale) < 1e-3) is { } first)
                    list.Add(new SnapshotItem
                    {
                        Id = b.Id, ElementName = b.Name, Category = "Block", Level = FindingLevels.Issue, At = b.Position, OtherIds = [first.Id],
                        Name = $"Block {b.Name} is inserted twice at the same point.", Suggested = "Delete one of the two",
                    });
                else seen.Add(b);
            }
        }
    }

    // ---------------- results ----------------

    private List<SnapshotItem> Start(string check) => _out.Collection(Prefix + check);
    private void Skip(string check, string why) => _out.CollectionNotes[Prefix + check] = why;
    private void Pass(string check, string why) { Start(check); _out.CollectionNotes[Prefix + check] = why; }

    private void Note(string check, int unknown, string what, string why)
    {
        if (unknown == 0) return;
        _out.CollectionNotes[Prefix + check] = $"{unknown} {what}{(unknown == 1 ? "" : what == "possible clash" ? "es" : "s")} not judged: {why}.";
        _out.CollectionsIncomplete.Add(Prefix + check);
    }

    private void Add(List<SnapshotItem> list, RefPart part, double[] at, string problem, string fix, string level, IList<RefPart> others, double[] along, double radiusMm)
    {
        GeometryPicture? picture = null;
        if (list.Count < MostPictures)
        {
            var red = new HashSet<string>(others.Select(o => o.Id), StringComparer.OrdinalIgnoreCase) { part.Id };
            picture = GeometryPicture.Draw(Around(at, radiusMm * _mm, red), at, along, radiusMm * _mm);
        }
        list.Add(new SnapshotItem
        {
            Id = part.Id, ElementName = part.Name, Category = KindName(part), Name = problem, Suggested = fix, Level = level, At = at,
            OtherIds = others.Count == 0 ? null : others.Select(o => o.Id).ToList(), Picture = picture,
        });
    }

    private List<GeometryPicture.Item> Around(double[] at, double radius, HashSet<string> red)
    {
        var items = new List<GeometryPicture.Item>();
        foreach (var l in _grid.Near(at, radius).Take(200))
            items.Add(new() { Points = l.Points, Size = l.Size, Colour = red.Contains(l.Part.Id) ? GeometryPicture.Red : GeometryPicture.Grey });
        foreach (var s in _m.Parts.Where(p => p.Kind == "Structure" && p.Location is not null && p.Rim is not null && p.Sump is not null && PipePath.Plan(p.Location, at) < radius + Math.Max(p.OuterSize ?? 0, p.Length ?? 0)))
        {
            // A chamber as the edges of its box.
            var c = Corners(s);
            var colour = red.Contains(s.Id) ? GeometryPicture.Red : GeometryPicture.Blue;
            for (int i = 0; i < 4; i++)
            {
                double[] p = c[i], q = c[(i + 1) % 4];
                items.Add(new() { Points = [[p[0], p[1], s.Sump!.Value], [q[0], q[1], s.Sump.Value]], Colour = colour });
                items.Add(new() { Points = [[p[0], p[1], s.Rim!.Value], [q[0], q[1], s.Rim.Value]], Colour = colour });
                items.Add(new() { Points = [[p[0], p[1], s.Sump.Value], [p[0], p[1], s.Rim.Value]], Colour = colour });
            }
        }
        foreach (var b in _m.Blocks.Where(b => IsPole(b) && PipePath.Plan(b.Position, at) < radius))
            items.Add(new() { Points = [b.Position, [b.Position[0], b.Position[1], b.Position[2] + 3000 * _mm]], Size = 100 * _mm, Colour = GeometryPicture.Amber });
        // A fitting or valve that is the finding itself has no size in the data: a short red mark shows where it is.
        foreach (var f in _m.Parts.Where(p => p.Kind is "PressureFitting" or "PressureAppurtenance" && p.Location is not null && red.Contains(p.Id)))
            items.Add(new() { Points = [[f.Location![0] - 150 * _mm, f.Location[1], f.Location[2]], [f.Location[0] + 150 * _mm, f.Location[1], f.Location[2]]], Size = 300 * _mm, Colour = GeometryPicture.Red });
        foreach (var f in _m.Parts.Where(p => p.Kind == "PressureFitting" && p.Location is not null && PipePath.Plan(p.Location, at) < radius))
            foreach (var id in f.Connected ?? [])
                if (_byId.TryGetValue(id, out var q) && q.Start is not null && q.End is not null)
                {
                    var e = PipePath.Space(q.Start, f.Location!) < PipePath.Space(q.End, f.Location!) ? q.Start : q.End;
                    if (PipePath.Space(e, f.Location!) < 3000 * _mm) items.Add(new() { Points = [f.Location!, e], Size = Size(q), Colour = red.Contains(f.Id) ? GeometryPicture.Red : GeometryPicture.Grey });
                }
        return items;
    }

    // ---------------- helpers ----------------

    private static double Narrow(RefPart s) => Math.Min(s.OuterSize!.Value, s.Length > 0 ? s.Length.Value : s.OuterSize.Value);

    private double T(string key, double fallback) => (_tolerances.TryGetValue(key, out var v) && v > 0 ? v : fallback) * _mm;
    private string M(double v) => (v / (1000 * _mm)).ToString("0.00", Inv) + " m";
    private string Mm(double v) => (v / _mm).ToString("0", Inv);
    private string Distance(double v) => v / (1e6 * _mm) >= 1 ? (v / (1e6 * _mm)).ToString("0.#", Inv) + " km" : M(v);
    private bool Same(double[] a, double[] b) => PipePath.Space(a, b) <= 10 * _mm;

    private string? TypeOf(RefPart p) => _typeOf.TryGetValue(p.NetworkKind + "|" + p.Network, out var t) ? t : null;
    private static string Word(string type) => type switch { "street-lighting" => "street lighting", "ict" => "telecom", "storm" => "storm water", "foul" => "foul water", "potable" => "potable water", "fire" => "fire water", _ => type };

    private static string KindName(RefPart p) => p.Kind switch { "PressurePipe" => "Pressure pipe", "PressureFitting" => "Fitting", "PressureAppurtenance" => "Valve or appurtenance", _ => p.Kind };

    private static double Size(RefPart p) => p.OuterSize > 0 ? p.OuterSize.Value : p.InnerSize > 0 ? p.InnerSize.Value : 0;
    private static double Width(Line l) => l.Size;
    private static double Height(Line l) => l.Part.OuterHeight > 0 ? l.Part.OuterHeight.Value : l.Size;
    private static double Thin(Line l) => Math.Min(Width(l), Height(l));
    private bool IsBank(Line l) => l.Dry && string.Equals(l.Part.Shape, "Rectangular", StringComparison.OrdinalIgnoreCase) && l.Size >= 200 * _mm;

    internal static bool IsPole(RefBlock b) => Has(b.Name, "POLE") || Has(b.Layer, "POLE") || Has(b.Name, "LUMINAIRE") || Has(b.Name, "LAMP");
    private static bool Has(string? s, string word) => s is not null && s.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool Joined(RefPart a, RefPart b) =>
        a.Connected?.Contains(b.Id) == true || b.Connected?.Contains(a.Id) == true || a.Connected is not null && b.Connected is not null && a.Connected.Intersect(b.Connected).Any();
    private static bool Open(RefPart p) => (p.Connected?.Count ?? 0) < 2;

    /// <summary>A pole, block, chamber, fitting or valve stands within the distance in plan.</summary>
    private bool SomethingStands(double[] at, double near) =>
        _m.Blocks.Any(b => PipePath.Plan(b.Position, at) <= near) ||
        _m.Parts.Any(p => p.Location is not null && PipePath.Plan(p.Location, at) <= near + (p.Kind == "Structure" ? Math.Max(p.OuterSize ?? 0, p.Length ?? 0) / 2 : 0));

    private bool FittingAt(double[] at, double near) =>
        _m.Parts.Any(p => p.Kind is "PressureFitting" or "PressureAppurtenance" && p.Location is not null && PipePath.Space(p.Location, at) <= near);

    private bool StructureAt(double[] at) =>
        _m.Parts.Any(p => p.Kind == "Structure" && p.Location is not null && PipePath.Plan(p.Location, at) <= Math.Max(p.OuterSize ?? 0, p.Length ?? 0) / 2);

    /// <summary>The two ends of a pipe, each with the direction that leads from the end back into the pipe.</summary>
    private static IEnumerable<(double[] At, double[] Out)> Ends(Line l)
    {
        var p = l.Points;
        yield return (p[0], [p[1][0] - p[0][0], p[1][1] - p[0][1]]);
        yield return (p[p.Count - 1], [p[p.Count - 2][0] - p[p.Count - 1][0], p[p.Count - 2][1] - p[p.Count - 1][1]]);
    }

    private static double[] Direction(IList<double[]> p) => [p[p.Count - 1][0] - p[0][0], p[p.Count - 1][1] - p[0][1]];

    /// <summary>Angle between two plan directions, 0 to 180 degrees.</summary>
    private static double PlanAngle(double[] a, double[] b)
    {
        double la = Math.Sqrt(a[0] * a[0] + a[1] * a[1]), lb = Math.Sqrt(b[0] * b[0] + b[1] * b[1]);
        if (la < 1e-9 || lb < 1e-9) return 90;
        return Math.Acos(Math.Max(-1, Math.Min(1, (a[0] * b[0] + a[1] * b[1]) / la / lb))) * 180 / Math.PI;
    }

    private static double LineAngle(double[] a, double[] b) { var x = PlanAngle(a, b); return Math.Min(x, 180 - x); }

    private static double Length(IList<double[]> p) { double s = 0; for (int i = 0; i + 1 < p.Count; i++) s += PipePath.Space(p[i], p[i + 1]); return s; }

    private static (double D, double[] At) Nearest(IList<double[]> line, double[] q, bool plan)
    {
        (double D, double[] At) best = (double.MaxValue, q);
        for (int i = 0; i + 1 < line.Count; i++)
        {
            double[] a = line[i], b = line[i + 1];
            double dx = b[0] - a[0], dy = b[1] - a[1], dz = plan ? 0 : b[2] - a[2];
            double l = dx * dx + dy * dy + dz * dz;
            double t = l < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((q[0] - a[0]) * dx + (q[1] - a[1]) * dy + (plan ? 0 : (q[2] - a[2]) * dz)) / l));
            double[] at = [a[0] + dx * t, a[1] + dy * t, a[2] + (b[2] - a[2]) * t];
            var d = plan ? PipePath.Plan(at, q) : PipePath.Space(at, q);
            if (d < best.D) best = (d, at);
        }
        return best;
    }

    /// <summary>The point is alongside the line, not beyond one of its ends.</summary>
    private static bool Beside(IList<double[]> line, double[] q)
    {
        double[] a = line[0], b = line[line.Count - 1];
        double dx = b[0] - a[0], dy = b[1] - a[1], l = dx * dx + dy * dy;
        if (l < 1e-12) return false;
        var t = ((q[0] - a[0]) * dx + (q[1] - a[1]) * dy) / l;
        return t >= 0 && t <= 1;
    }

    private static IEnumerable<(double[] At, double[] Dir)> Samples(IList<double[]> p, double step)
    {
        for (int i = 0; i + 1 < p.Count; i++)
        {
            var n = Math.Max(1, (int)Math.Ceiling(PipePath.Space(p[i], p[i + 1]) / step));
            for (int k = 0; k < n; k++)
            {
                var t = (k + 0.5) / n;
                yield return ([p[i][0] + (p[i + 1][0] - p[i][0]) * t, p[i][1] + (p[i + 1][1] - p[i][1]) * t, p[i][2] + (p[i + 1][2] - p[i][2]) * t], [p[i + 1][0] - p[i][0], p[i + 1][1] - p[i][1]]);
            }
        }
    }

    /// <summary>Shortest distance between two centrelines, where, and the angle between them there.</summary>
    private static (double D, double[] A, double[] B, double Angle) Closest(IList<double[]> p, IList<double[]> q)
    {
        (double D, double[] A, double[] B, double Angle) best = (double.MaxValue, p[0], q[0], 0);
        for (int i = 0; i + 1 < p.Count; i++)
            for (int j = 0; j + 1 < q.Count; j++)
            {
                var (d, a, b) = Segments(p[i], p[i + 1], q[j], q[j + 1]);
                if (d >= best.D) continue;
                best = (d, a, b, Angle3(p[i], p[i + 1], q[j], q[j + 1]));
            }
        return best;
    }

    private static double Angle3(double[] a, double[] b, double[] c, double[] d)
    {
        double[] u = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], v = [d[0] - c[0], d[1] - c[1], d[2] - c[2]];
        double lu = Math.Sqrt(u.Sum(x => x * x)), lv = Math.Sqrt(v.Sum(x => x * x));
        if (lu < 1e-9 || lv < 1e-9) return 0;
        return Math.Acos(Math.Min(1, Math.Abs(u[0] * v[0] + u[1] * v[1] + u[2] * v[2]) / lu / lv)) * 180 / Math.PI;
    }

    private static (double D, double[] A, double[] B) Segments(double[] p1, double[] q1, double[] p2, double[] q2)
    {
        double[] d1 = [q1[0] - p1[0], q1[1] - p1[1], q1[2] - p1[2]], d2 = [q2[0] - p2[0], q2[1] - p2[1], q2[2] - p2[2]], r = [p1[0] - p2[0], p1[1] - p2[1], p1[2] - p2[2]];
        static double Dot(double[] x, double[] y) => x[0] * y[0] + x[1] * y[1] + x[2] * y[2];
        static double Clamp(double v) => Math.Max(0, Math.Min(1, v));
        double a = Dot(d1, d1), e = Dot(d2, d2), f = Dot(d2, r), s, t;
        if (a < 1e-12 && e < 1e-12) { s = 0; t = 0; }
        else if (a < 1e-12) { s = 0; t = Clamp(f / e); }
        else
        {
            double c = Dot(d1, r);
            if (e < 1e-12) { t = 0; s = Clamp(-c / a); }
            else
            {
                double b = Dot(d1, d2), den = a * e - b * b;
                s = den > 1e-12 * a * e ? Clamp((b * f - c * e) / den) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Clamp(-c / a); }
                else if (t > 1) { t = 1; s = Clamp((b - c) / a); }
            }
        }
        double[] x = [p1[0] + d1[0] * s, p1[1] + d1[1] * s, p1[2] + d1[2] * s], y = [p2[0] + d2[0] * t, p2[1] + d2[1] * t, p2[2] + d2[2] * t];
        return (PipePath.Space(x, y), x, y);
    }

    private static double[][] Corners(RefPart s)
    {
        double w = (s.OuterSize ?? 1) / 2, l = (s.Length > 0 ? s.Length.Value : s.OuterSize ?? 1) / 2, a = (s.Rotation ?? 0) * Math.PI / 180;
        double[] At(double x, double y) => [s.Location![0] + x * Math.Cos(a) - y * Math.Sin(a), s.Location[1] + x * Math.Sin(a) + y * Math.Cos(a)];
        return [At(-w, -l), At(w, -l), At(w, l), At(-w, l)];
    }

    private static bool Round(RefPart s) => Has(s.Shape, "Cylind") || Has(s.Shape, "Sphere");

    /// <summary>Two structures overlap in plan by more than the depth. Boxes are compared along their own sides.</summary>
    private static bool Overlap(RefPart a, RefPart b, double deep)
    {
        double ra = a.OuterSize!.Value / 2, rb = b.OuterSize!.Value / 2;
        if (Round(a) && Round(b)) return PipePath.Plan(a.Location!, b.Location!) < ra + rb - deep;
        if (Round(a) || Round(b))
        {
            var (circle, box, r) = Round(a) ? (a, b, ra) : (b, a, rb);
            double ang = -(box.Rotation ?? 0) * Math.PI / 180, dx = circle.Location![0] - box.Location![0], dy = circle.Location[1] - box.Location[1];
            double x = Math.Abs(dx * Math.Cos(ang) - dy * Math.Sin(ang)) - box.OuterSize!.Value / 2, y = Math.Abs(dx * Math.Sin(ang) + dy * Math.Cos(ang)) - (box.Length > 0 ? box.Length.Value : box.OuterSize.Value) / 2;
            return Math.Sqrt(Math.Pow(Math.Max(0, x), 2) + Math.Pow(Math.Max(0, y), 2)) < r - deep;
        }
        double[][] p = Corners(a), q = Corners(b);
        foreach (var (u, v) in new[] { (p[0], p[1]), (p[1], p[2]), (q[0], q[1]), (q[1], q[2]) })
        {
            double nx = u[1] - v[1], ny = v[0] - u[0], n = Math.Sqrt(nx * nx + ny * ny);
            if (n < 1e-9) continue;
            double On(double[] c) => (c[0] * nx + c[1] * ny) / n;
            if (Math.Min(p.Max(On), q.Max(On)) - Math.Max(p.Min(On), q.Min(On)) <= deep) return false;
        }
        return true;
    }

    private static double[]? Middle(RefPart p) => p.Location ?? (p.Start is not null && p.End is not null
        ? [(p.Start[0] + p.End[0]) / 2, (p.Start[1] + p.End[1]) / 2, (p.Start[2] + p.End[2]) / 2] : null);

    private static double Median(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); return l[l.Count / 2]; }

    /// <summary>Finds the pipes near a point or another pipe without comparing every pair.</summary>
    private sealed class Grid
    {
        private readonly Dictionary<(long, long), List<Line>> _cells = new();
        private readonly double _cell;

        public Grid(IEnumerable<Line> lines, double cell)
        {
            _cell = cell;
            foreach (var l in lines)
                for (int i = 0; i + 1 < l.Points.Count; i++)
                {
                    double[] a = l.Points[i], b = l.Points[i + 1];
                    var n = Math.Max(1, (int)Math.Ceiling(PipePath.Plan(a, b) / cell));
                    for (int k = 0; k < n; k++)
                    {
                        double x0 = a[0] + (b[0] - a[0]) * k / n, x1 = a[0] + (b[0] - a[0]) * (k + 1) / n, y0 = a[1] + (b[1] - a[1]) * k / n, y1 = a[1] + (b[1] - a[1]) * (k + 1) / n;
                        foreach (var c in Cells(Math.Min(x0, x1) - l.Size / 2, Math.Min(y0, y1) - l.Size / 2, Math.Max(x0, x1) + l.Size / 2, Math.Max(y0, y1) + l.Size / 2))
                        {
                            if (!_cells.TryGetValue(c, out var list)) _cells[c] = list = [];
                            if (list.Count == 0 || list[list.Count - 1] != l) list.Add(l);
                        }
                    }
                }
        }

        private IEnumerable<(long, long)> Cells(double x0, double y0, double x1, double y1)
        {
            for (var x = (long)Math.Floor(x0 / _cell); x <= (long)Math.Floor(x1 / _cell); x++)
                for (var y = (long)Math.Floor(y0 / _cell); y <= (long)Math.Floor(y1 / _cell); y++)
                    yield return (x, y);
        }

        public IEnumerable<Line> Near(double[] at, double radius) =>
            Cells(at[0] - radius, at[1] - radius, at[0] + radius, at[1] + radius).SelectMany(c => _cells.TryGetValue(c, out var l) ? l : Enumerable.Empty<Line>()).Distinct();

        /// <summary>The pipes whose box touches this pipe's box, this one left out.</summary>
        public IEnumerable<Line> Near(Line line)
        {
            var found = new HashSet<Line>();
            foreach (var kv in Of(line))
                foreach (var l in kv)
                    if (l != line && l.Min[0] <= line.Max[0] && l.Max[0] >= line.Min[0] && l.Min[1] <= line.Max[1] && l.Max[1] >= line.Min[1]) found.Add(l);
            return found;
        }

        private IEnumerable<List<Line>> Of(Line l)
        {
            for (int i = 0; i + 1 < l.Points.Count; i++)
            {
                double[] a = l.Points[i], b = l.Points[i + 1];
                var n = Math.Max(1, (int)Math.Ceiling(PipePath.Plan(a, b) / _cell));
                for (int k = 0; k < n; k++)
                {
                    double x0 = a[0] + (b[0] - a[0]) * k / n, x1 = a[0] + (b[0] - a[0]) * (k + 1) / n, y0 = a[1] + (b[1] - a[1]) * k / n, y1 = a[1] + (b[1] - a[1]) * (k + 1) / n;
                    foreach (var c in Cells(Math.Min(x0, x1) - l.Size / 2, Math.Min(y0, y1) - l.Size / 2, Math.Max(x0, x1) + l.Size / 2, Math.Max(y0, y1) + l.Size / 2))
                        if (_cells.TryGetValue(c, out var list)) yield return list;
                }
            }
        }
    }
}
