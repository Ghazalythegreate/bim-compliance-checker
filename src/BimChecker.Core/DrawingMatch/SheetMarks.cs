using System.Globalization;

namespace BimChecker.Core.DrawingMatch;

/// <summary>One line of the list page: one difference.</summary>
public sealed class MarkRow
{
    public bool Sure;
    public string Item = "", OnDrawing = "", InModel = "", Text = "";
}

/// <summary>
/// One mark on a copy of the sheet: a thin cloud round the item and a number disc with a short leader. No text on the
/// plan: the words are on the list page, under the same number. Differences that are close together share one number.
/// </summary>
public sealed class SheetMark
{
    public const string CloudStyle = "cloud", DotStyle = "dot", NoStyle = "none";

    public int Number;
    /// <summary>Sure: solid pink. Team to confirm: dashed orange, white disc.</summary>
    public bool Sure;
    public List<MarkRow> Rows = [];
    /// <summary>The item on the sheet: corner points, page points from the top left corner.</summary>
    public (double X, double Y)[] Outline = [];
    /// <summary>"cloud": a cloud round the item. "dot": no room for a cloud, a dot on the item and the leader. "none": no free place, the row is in the list only.</summary>
    public string Style = NoStyle;
    /// <summary>The line the cloud follows (the outline, a little larger), and the size of its bumps (0 = a plain line).</summary>
    public (double X, double Y)[] Cloud = [];
    public double Bump;
    /// <summary>The number disc: its middle, and the two ends of the leader (on the cloud, and on the disc).</summary>
    public (double X, double Y) Disc, Tip, End;
    public bool Placed => Style != NoStyle;
}

/// <summary>Everything that goes on the marked copy of one sheet.</summary>
public sealed class MarkPlan
{
    public int Page = 1;
    /// <summary>Heading of the list pages: "Drawing against model: P2426-...".</summary>
    public string Title = "";
    /// <summary>The line under it: what the sheet was compared with.</summary>
    public string Sub = "";
    public List<SheetMark> Marks = [];
    /// <summary>The small key box on the plan (top left corner, width, height), or null when no free place was found.</summary>
    public (double X, double Y, double Width, double Height)? Key;
    public List<string> KeyLines = [];
    /// <summary>What the check of the marks found: empty when no mark touches a letter of the sheet or another mark.</summary>
    public List<string> Problems = [];
    /// <summary>Marks that were placed and then taken off the sheet again by the check, with the reason.</summary>
    public List<string> TakenOff = [];
}

/// <summary>
/// Places the marks. The hard rule: a cloud, a disc or a leader never touches a letter of the sheet or another mark.
/// When a cloud does not fit it is made smaller, then replaced by a dot; when no place is free for the disc the
/// difference stays in the list with the words "no mark on the sheet". Nothing is ever drawn "anyway".
/// </summary>
public static class SheetMarks
{
    public const double DiscRadius = 12, Gap = 2;
    /// <summary>Letters smaller than this are too faint to read on the sheet and are not protected.</summary>
    private const double SmallestText = 5.2;
    private const double Near = 9;

    // ---------------- shapes ----------------

    /// <summary>A point, a line or a filled outline, made thicker by a radius.</summary>
    private readonly struct Shape((double X, double Y)[] points, double radius)
    {
        public readonly (double X, double Y)[] P = points;
        public readonly double R = radius;
        public bool Filled => P.Length >= 3;
    }

    private static double PointSeg((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
        double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private static bool Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
    {
        static double O((double X, double Y) p, (double X, double Y) q, (double X, double Y) r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        double o1 = O(a, b, c), o2 = O(a, b, d), o3 = O(c, d, a), o4 = O(c, d, b);
        return o1 * o2 < 0 && o3 * o4 < 0;
    }

    private static double SegSeg((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d) =>
        Cross(a, b, c, d) ? 0 : Math.Min(Math.Min(PointSeg(a, c, d), PointSeg(b, c, d)), Math.Min(PointSeg(c, a, b), PointSeg(d, a, b)));

    private static bool Inside((double X, double Y) p, (double X, double Y)[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Distance between two outlines, lines or points; 0 when they touch or one lies in the other.</summary>
    private static double Dist((double X, double Y)[] a, (double X, double Y)[] b)
    {
        if (b.Length >= 3 && Inside(a[0], b)) return 0;
        if (a.Length >= 3 && Inside(b[0], a)) return 0;
        double best = double.MaxValue;
        int na = a.Length >= 3 ? a.Length : Math.Max(1, a.Length - 1), nb = b.Length >= 3 ? b.Length : Math.Max(1, b.Length - 1);
        for (int i = 0; i < na; i++)
            for (int j = 0; j < nb; j++)
            {
                double d = SegSeg(a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length]);
                if (d < best) best = d;
                if (best <= 0) return 0;
            }
        return best;
    }

    private static bool Hit(Shape a, Shape b) => Dist(a.P, b.P) < a.R + b.R;

    private static (double X0, double Y0, double X1, double Y1) Bounds((double X, double Y)[] p, double grow = 0) =>
        (p.Min(q => q.X) - grow, p.Min(q => q.Y) - grow, p.Max(q => q.X) + grow, p.Max(q => q.Y) + grow);

    private static (double X, double Y)[] Rect(double x0, double y0, double x1, double y1) => [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];

    private static double SignedArea((double X, double Y)[] p)
    {
        double a = 0;
        for (int i = 0; i < p.Length; i++) { var u = p[i]; var v = p[(i + 1) % p.Length]; a += u.X * v.Y - v.X * u.Y; }
        return a;
    }

    /// <summary>The outline moved outwards by a distance, with square corners.</summary>
    public static (double X, double Y)[] Grow((double X, double Y)[] p, double by)
    {
        if (p.Length < 3 || by == 0) return p;
        double sign = SignedArea(p) >= 0 ? 1 : -1;
        var result = new (double X, double Y)[p.Length];
        for (int i = 0; i < p.Length; i++)
        {
            var a = p[(i + p.Length - 1) % p.Length]; var b = p[i]; var c = p[(i + 1) % p.Length];
            var n1 = Normal(a, b, sign); var n2 = Normal(b, c, sign);
            double k = 1 + n1.X * n2.X + n1.Y * n2.Y;
            // A very sharp corner: do not shoot far out.
            if (k < 0.2) k = 0.2;
            result[i] = (b.X + (n1.X + n2.X) / k * by, b.Y + (n1.Y + n2.Y) / k * by);
        }
        return result;
    }

    private static (double X, double Y) Normal((double X, double Y) a, (double X, double Y) b, double sign)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
        return l < 1e-9 ? (0, 0) : (sign * dy / l, -sign * dx / l);
    }

    // ---------------- the letters of the sheet ----------------

    private sealed class Letters
    {
        private const double Cell = 60;
        private readonly Dictionary<(int, int), List<int>> _grid = [];
        public readonly List<(double X, double Y)[]> Boxes = [];

        public Letters(SheetGeometry sheet)
        {
            foreach (var t in sheet.Texts)
            {
                if (t.Size < SmallestText || t.Text.Trim().Length == 0) continue;
                var (ux, uy) = t.Direction;
                double vx = -uy, vy = ux; // down from the base line
                // A little larger than the letters themselves, so a mark never comes close enough to read as touching.
                double up = 0.9 * t.Size, down = 0.3 * t.Size, end = 0.12 * t.Size;
                (double, double) P(double x, double y, double d, double along) => (x + vx * d + ux * along, y + vy * d + uy * along);
                var box = new[] { P(t.X0, t.Y0, -up, -end), P(t.X1, t.Y1, -up, end), P(t.X1, t.Y1, down, end), P(t.X0, t.Y0, down, -end) };
                var b = Bounds(box);
                for (int i = (int)Math.Floor(b.X0 / Cell); i <= (int)Math.Floor(b.X1 / Cell); i++)
                    for (int j = (int)Math.Floor(b.Y0 / Cell); j <= (int)Math.Floor(b.Y1 / Cell); j++)
                    {
                        if (!_grid.TryGetValue((i, j), out var list)) _grid[(i, j)] = list = [];
                        list.Add(Boxes.Count);
                    }
                Boxes.Add(box);
            }
        }

        public IEnumerable<(double X, double Y)[]> Around((double X0, double Y0, double X1, double Y1) b)
        {
            var seen = new HashSet<int>();
            for (int i = (int)Math.Floor(b.X0 / Cell); i <= (int)Math.Floor(b.X1 / Cell); i++)
                for (int j = (int)Math.Floor(b.Y0 / Cell); j <= (int)Math.Floor(b.Y1 / Cell); j++)
                    if (_grid.TryGetValue((i, j), out var list))
                        foreach (var k in list) if (seen.Add(k)) yield return Boxes[k];
        }

        /// <summary>A letter within this distance of the shape.</summary>
        public bool Hit((double X, double Y)[] shape, double radius) => Around(Bounds(shape, radius + 1)).Any(t => Dist(shape, t) < radius);

        /// <summary>A letter in the band a cloud is drawn in: between "inner" and "outer" away from the outline.</summary>
        public bool InRing((double X, double Y)[] outline, double inner, double outer)
        {
            foreach (var t in Around(Bounds(outline, outer + 1)))
            {
                if (Dist(outline, t) >= outer) continue;
                // Wholly inside the cloud: that is the label the cloud is drawn round.
                if (t.All(v => Inside(v, outline) ? inner >= 0 || Edge(v, outline) >= -inner : Edge(v, outline) <= inner)) continue;
                return true;
            }
            return false;
        }

        public int Count((double X0, double Y0, double X1, double Y1) b) => Around(b).Count();
    }

    private static double Edge((double X, double Y) p, (double X, double Y)[] poly)
    {
        double best = double.MaxValue;
        for (int i = 0; i < poly.Length; i++) best = Math.Min(best, PointSeg(p, poly[i], poly[(i + 1) % poly.Length]));
        return best;
    }

    // ---------------- grouping and placing ----------------

    /// <summary>
    /// Makes the marks of one sheet from its differences: groups the ones that are close together, numbers them from left
    /// to right, gives each difference the number of its mark, and finds a free place for every cloud and disc.
    /// </summary>
    /// <param name="view">The part of the page that shows the plan: left, top, right, bottom. Empty: the whole page.</param>
    public static MarkPlan Build(SheetGeometry sheet, IReadOnlyList<DrawingDifference> differences, double[] view, string title, string sub)
    {
        var plan = new MarkPlan { Page = sheet.Page, Title = title, Sub = sub };
        var all = new Letters(sheet);
        var groups = new List<(List<DrawingDifference> Rows, (double X, double Y)[] Outline)>();
        foreach (var d in differences)
        {
            var pts = new List<(double X, double Y)>();
            for (int i = 0; i + 1 < d.Outline.Length; i += 2) pts.Add((d.Outline[i], d.Outline[i + 1]));
            if (pts.Count < 3) pts = [.. Rect(d.X - 6, d.Y - 6, d.X + 6, d.Y + 6)];
            groups.Add(([d], Widen(pts.ToArray(), all)));
        }
        // Marks that would touch each other become one number with several lines in the list.
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < groups.Count && !again; i++)
                for (int j = i + 1; j < groups.Count && !again; j++)
                {
                    if (Dist(groups[i].Outline, groups[j].Outline) >= Near) continue;
                    var a = Bounds(groups[i].Outline); var b = Bounds(groups[j].Outline);
                    bool same = groups[i].Outline.SequenceEqual(groups[j].Outline);
                    var union = same ? groups[i].Outline : Rect(Math.Min(a.X0, b.X0), Math.Min(a.Y0, b.Y0), Math.Max(a.X1, b.X1), Math.Max(a.Y1, b.Y1));
                    groups[i] = ([.. groups[i].Rows, .. groups[j].Rows], union);
                    groups.RemoveAt(j);
                    again = true;
                }
        }
        int number = 0;
        foreach (var g in groups.OrderBy(g => Math.Round(g.Outline.Average(p => p.X), 1)).ThenBy(g => g.Outline.Average(p => p.Y)))
        {
            number++;
            foreach (var d in g.Rows) d.Number = number;
            plan.Marks.Add(new SheetMark
            {
                Number = number, Sure = g.Rows.Any(d => d.Sure), Outline = g.Outline,
                Rows = g.Rows.Select(d => new MarkRow { Sure = d.Sure, Item = d.Subject, OnDrawing = d.OnDrawing, InModel = d.InModel, Text = d.Text }).ToList(),
            });
        }
        Place(plan, sheet, view);
        // The finished marks are looked at once more. A mark that still touches something is taken off the sheet
        // (it stays in the list), and the rest is looked at again.
        for (int round = 0; round < 6; round++)
        {
            var problems = Check(plan, sheet, out var bad);
            if (problems.Count == 0) break;
            plan.TakenOff.AddRange(problems);
            foreach (var m in plan.Marks.Where(m => bad.Contains(m.Number))) { m.Style = SheetMark.NoStyle; m.Cloud = []; m.Bump = 0; }
            if (bad.Contains(0)) { plan.Key = null; plan.KeyLines = []; }
        }
        plan.Problems = Check(plan, sheet);
        return plan;
    }

    /// <summary>
    /// A difference on one line of a label: the mark goes round the whole label, because a cloud round one line would
    /// touch the lines above and below. The outline takes in the lines of text that touch it, a few times over, and
    /// keeps the direction of the label. Left as it is when that would run into a large block of text.
    /// </summary>
    private static (double X, double Y)[] Widen((double X, double Y)[] outline, Letters letters)
    {
        if (outline.Length < 3 || Math.Abs(SignedArea(outline)) / 2 > 12000) return outline;
        double dx = outline[1].X - outline[0].X, dy = outline[1].Y - outline[0].Y, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return outline;
        double ux = dx / len, uy = dy / len;
        var cur = outline;
        for (int round = 0; round < 5; round++)
        {
            // Only lines of text that run the same way: a label, not the grid value that crosses it.
            bool Along((double X, double Y)[] t)
            {
                double tx = t[1].X - t[0].X, ty = t[1].Y - t[0].Y, tl = Math.Sqrt(tx * tx + ty * ty);
                return tl > 1e-6 && Math.Abs((tx * ux + ty * uy) / tl) > 0.94;
            }
            var near = letters.Around(Bounds(cur, 6)).Where(t => Along(t) && Dist(cur, t) < 3.5 && !t.All(v => Inside(v, cur))).ToList();
            if (near.Count == 0) break;
            if (near.Count > 6) return outline;
            double a0 = double.MaxValue, a1 = double.MinValue, b0 = double.MaxValue, b1 = double.MinValue;
            foreach (var (x, y) in cur.Concat(near.SelectMany(t => t)))
            {
                double a = x * ux + y * uy, b = -x * uy + y * ux;
                a0 = Math.Min(a0, a); a1 = Math.Max(a1, a); b0 = Math.Min(b0, b); b1 = Math.Max(b1, b);
            }
            (double, double) P(double a, double b) => (a * ux - b * uy, a * uy + b * ux);
            cur = [P(a0, b0), P(a1, b0), P(a1, b1), P(a0, b1)];
            if (Math.Abs(SignedArea(cur)) / 2 > 20000) return outline;
        }
        return cur;
    }

    private static void Place(MarkPlan plan, SheetGeometry sheet, double[] view)
    {
        var letters = new Letters(sheet);
        double vx0 = 0, vy0 = 0, vx1 = sheet.Width, vy1 = sheet.Height;
        if (view.Length == 4 && view[2] > view[0] && view[3] > view[1]) { vx0 = view[0]; vy0 = view[1]; vx1 = view[2]; vy1 = view[3]; }
        bool InView((double X0, double Y0, double X1, double Y1) b) => b.X0 >= vx0 && b.Y0 >= vy0 && b.X1 <= vx1 && b.Y1 <= vy1;

        // How much is drawn where: a disc goes where the sheet is emptiest near its mark.
        const double cell = 20;
        var busy = new Dictionary<(int, int), int>();
        foreach (var p in sheet.Paths)
        {
            if (p.Count == 0) continue;
            var b = p.Box;
            var at0 = ((int)((b.X0 + b.X1) / 2 / cell), (int)((b.Y0 + b.Y1) / 2 / cell));
            busy[at0] = (busy.TryGetValue(at0, out var had) ? had : 0) + 1;
        }
        int Busy(double x0, double y0, double x1, double y1)
        {
            int n = 0;
            for (int i = (int)(x0 / cell); i <= (int)(x1 / cell); i++)
                for (int j = (int)(y0 / cell); j <= (int)(y1 / cell); j++) n += busy.TryGetValue((i, j), out var c) ? c : 0;
            return n;
        }

        var taken = new List<(SheetMark? Owner, Shape Shape)>();
        var area = new Dictionary<SheetMark, Shape>();
        foreach (var m in plan.Marks)
        {
            m.Style = SheetMark.DotStyle;
            foreach (var (margin, bump) in new[] { (4.0, 3.0), (3, 2.5), (2.5, 2), (2, 1.5), (2, 0), (1.2, 0) })
            {
                double reach = margin + bump + 0.8;
                var mine = new Shape(m.Outline, reach);
                // The line of the cloud keeps 2 pt away from the letters it goes round.
                if (letters.InRing(m.Outline, margin - 2, reach) || !InView(Bounds(m.Outline, reach))) continue;
                if (taken.Any(k => Hit(k.Shape, mine))) continue;
                if (plan.Marks.Any(q => q != m && Dist(q.Outline, m.Outline) < reach + 2.2)) continue;
                m.Style = SheetMark.CloudStyle; m.Cloud = Grow(m.Outline, margin); m.Bump = bump;
                area[m] = mine;
                break;
            }
            if (m.Style != SheetMark.CloudStyle) area[m] = new Shape(m.Outline, 2.2);
            taken.Add((m, area[m]));
        }

        // The discs: the marks in the busiest places first, they have the fewest free places.
        foreach (var m in plan.Marks.OrderByDescending(m => letters.Count(Bounds(m.Outline, 45))).ThenBy(m => m.Number))
        {
            var own = area[m];
            double sign = SignedArea(m.Outline) >= 0 ? 1 : -1;
            (double Score, (double X, double Y) At, (double X, double Y) Tip, (double X, double Y) End)? best = null;
            foreach (double d in new[] { 5.0, 9, 14, 20, 28, 38, 50, 65, 85, 110, 140, 175, 215, 260, 320 })
            {
                if (best is { } b0 && d > b0.Score) break;
                double far = own.R + d + DiscRadius;
                foreach (var (p, t) in Options(m.Outline, sign, own.R, far))
                {
                    if (!InView((p.X - DiscRadius - Gap, p.Y - DiscRadius - Gap, p.X + DiscRadius + Gap, p.Y + DiscRadius + Gap))) continue;
                    var disc = new Shape([p], DiscRadius + Gap);
                    if (letters.Hit(disc.P, disc.R)) continue;
                    double vxx = p.X - t.X, vyy = p.Y - t.Y, l = Math.Sqrt(vxx * vxx + vyy * vyy);
                    if (l < 1e-6) continue;
                    var e = (X: p.X - vxx / l * DiscRadius, Y: p.Y - vyy / l * DiscRadius);
                    var lead = new Shape([t, e], 1.4);
                    if (letters.Hit(lead.P, lead.R)) continue;
                    if (m.Style != SheetMark.CloudStyle && letters.Hit([t], 3.5)) continue;
                    if (taken.Any(k => k.Owner != m && (Hit(k.Shape, disc) || Hit(k.Shape, lead)))) continue;
                    double score = d + Math.Min(Busy(p.X - DiscRadius, p.Y - DiscRadius, p.X + DiscRadius, p.Y + DiscRadius), 60) * 0.5;
                    if (best is null || score < best.Value.Score) best = (score, p, t, e);
                }
            }
            if (best is { } found)
            {
                m.Disc = found.At; m.Tip = found.Tip; m.End = found.End;
                taken.Add((m, new Shape([found.At], DiscRadius + Gap)));
                taken.Add((m, new Shape([found.Tip, found.End], 1.4)));
            }
            else
            {
                // No free place: no cloud either, the difference stays in the list.
                m.Style = SheetMark.NoStyle; m.Cloud = []; m.Bump = 0;
                taken.RemoveAll(k => k.Owner == m);
            }
        }

        // The key: two short lines in the emptiest free place of the view.
        int pages = Math.Max(1, MarkedPdf.ListPageCount(plan));
        plan.KeyLines = ["Pink = sure, orange dashed = team to confirm", "The list of the numbers is on the " + (pages == 1 ? "next page" : $"next {pages} pages") + " (click a number)"];
        double kw = Math.Ceiling(plan.KeyLines.Max(t => MarkedPdf.TextWidth(t, 11)) + 18), kh = 40;
        (double Score, double X, double Y)? key = null;
        for (double x = vx0 + 15; x + kw <= vx1 - 14; x += 20)
            for (double y = vy0 + 15; y + kh <= vy1 - 14; y += 15)
            {
                var box = Rect(x, y, x + kw, y + kh);
                double score = Busy(x, y, x + kw, y + kh) + (x + y * 2) * 0.05;
                if (key is { } k0 && score >= k0.Score) continue;
                if (letters.Hit(box, 1.5)) continue;
                var shape = new Shape(box, 1.5);
                if (taken.Any(k => Hit(k.Shape, shape))) continue;
                key = (score, x, y);
            }
        if (key is { } at) plan.Key = (at.X, at.Y, kw, kh);
    }

    /// <summary>Places for the middle of a disc, all at the same distance round the outline, each with the point on the mark its leader starts from.</summary>
    private static IEnumerable<((double X, double Y) At, (double X, double Y) Tip)> Options((double X, double Y)[] outline, double sign, double near, double far)
    {
        const double step = 14;
        for (int i = 0; i < outline.Length; i++)
        {
            var a = outline[i]; var b = outline[(i + 1) % outline.Length]; var c = outline[(i + 2) % outline.Length];
            var n = Normal(a, b, sign);
            if (n == (0, 0)) continue;
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            int count = Math.Max(1, (int)Math.Ceiling(len / step));
            for (int k = 0; k <= count; k++)
            {
                double x = a.X + (b.X - a.X) * k / count, y = a.Y + (b.Y - a.Y) * k / count;
                yield return ((x + n.X * far, y + n.Y * far), (x + n.X * near, y + n.Y * near));
            }
            // Round the corner at b, from this side's direction to the next side's.
            var n2 = Normal(b, c, sign);
            if (n2 == (0, 0)) continue;
            double a1 = Math.Atan2(n.Y, n.X), a2 = Math.Atan2(n2.Y, n2.X), turn = a2 - a1;
            while (turn > Math.PI) turn -= 2 * Math.PI;
            while (turn < -Math.PI) turn += 2 * Math.PI;
            int steps = (int)Math.Ceiling(Math.Abs(turn) * far / step);
            for (int k = 1; k < steps; k++)
            {
                double ang = a1 + turn * k / steps;
                yield return ((b.X + Math.Cos(ang) * far, b.Y + Math.Sin(ang) * far), (b.X + Math.Cos(ang) * near, b.Y + Math.Sin(ang) * near));
            }
        }
    }

    // ---------------- the check of the result ----------------

    /// <summary>The points of the line a cloud is drawn along: the tops of its bumps and the points between them.</summary>
    public static List<(double X, double Y)> CloudPoints(SheetMark m)
    {
        var pts = new List<(double X, double Y)>();
        if (m.Cloud.Length < 3) return pts;
        double sign = SignedArea(m.Cloud) >= 0 ? 1 : -1;
        for (int i = 0; i < m.Cloud.Length; i++)
        {
            var a = m.Cloud[i]; var b = m.Cloud[(i + 1) % m.Cloud.Length];
            var n = Normal(a, b, sign);
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            int count = Math.Max(2, (int)Math.Ceiling(len / 1.5));
            for (int k = 0; k < count; k++)
            {
                double x = a.X + (b.X - a.X) * k / count, y = a.Y + (b.Y - a.Y) * k / count;
                pts.Add((x, y));
                if (m.Bump > 0) pts.Add((x + n.X * m.Bump, y + n.Y * m.Bump));
            }
        }
        return pts;
    }

    /// <summary>
    /// Looks at the finished marks once more, point by point, without the rules they were placed with: no point of a
    /// cloud, disc, leader or key may lie on a letter of the sheet, and no two marks may touch. Returns what is wrong.
    /// </summary>
    public static List<string> Check(MarkPlan plan, SheetGeometry sheet) => Check(plan, sheet, out _);

    private static List<string> Check(MarkPlan plan, SheetGeometry sheet, out HashSet<int> bad)
    {
        bad = [];
        var problems = new List<string>();
        var letters = new Letters(sheet);
        var drawn = new List<(int Number, string What, List<(double X, double Y)> Points)>();
        foreach (var m in plan.Marks.Where(m => m.Placed))
        {
            if (m.Style == SheetMark.CloudStyle) drawn.Add((m.Number, "cloud", CloudPoints(m)));
            var disc = new List<(double X, double Y)>();
            for (int r = 0; r <= 12; r += 3)
                for (int k = 0; k < 24; k++) disc.Add((m.Disc.X + Math.Cos(k * Math.PI / 12) * r, m.Disc.Y + Math.Sin(k * Math.PI / 12) * r));
            drawn.Add((m.Number, "disc", disc));
            var lead = new List<(double X, double Y)>();
            double len = Math.Sqrt(Math.Pow(m.End.X - m.Tip.X, 2) + Math.Pow(m.End.Y - m.Tip.Y, 2));
            int n = Math.Max(1, (int)Math.Ceiling(len));
            for (int k = 0; k <= n; k++) lead.Add((m.Tip.X + (m.End.X - m.Tip.X) * k / n, m.Tip.Y + (m.End.Y - m.Tip.Y) * k / n));
            drawn.Add((m.Number, "leader", lead));
        }
        if (plan.Key is { } key)
        {
            var pts = new List<(double X, double Y)>();
            for (double x = key.X; x <= key.X + key.Width; x += 3) for (double y = key.Y; y <= key.Y + key.Height; y += 3) pts.Add((x, y));
            drawn.Add((0, "key", pts));
        }
        foreach (var (number, what, points) in drawn)
        {
            if (points.Count == 0) continue;
            var b = (points.Min(p => p.X) - 2, points.Min(p => p.Y) - 2, points.Max(p => p.X) + 2, points.Max(p => p.Y) + 2);
            var near = letters.Around(b).ToList();
            if (points.Any(p => near.Any(t => Inside(p, t) || Edge(p, t) < 0.6)) && bad.Add(number))
                problems.Add($"The {what} of {(number == 0 ? "the list" : "No. " + number.ToString(CultureInfo.InvariantCulture))} touches a letter of the sheet.");
        }
        for (int i = 0; i < drawn.Count; i++)
            for (int j = i + 1; j < drawn.Count; j++)
            {
                if (drawn[i].Number == drawn[j].Number) continue;
                var a = drawn[i].Points; var c = drawn[j].Points;
                if (a.Count == 0 || c.Count == 0) continue;
                if (a.Max(p => p.X) + 1 < c.Min(p => p.X) || c.Max(p => p.X) + 1 < a.Min(p => p.X) || a.Max(p => p.Y) + 1 < c.Min(p => p.Y) || c.Max(p => p.Y) + 1 < a.Min(p => p.Y)) continue;
                if (bad.Contains(drawn[i].Number) || bad.Contains(drawn[j].Number)) continue;
                if (a.Any(p => c.Any(q => (p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y) < 1.0)) && bad.Add(drawn[j].Number))
                    problems.Add($"The {drawn[i].What} of No. {drawn[i].Number} touches the {drawn[j].What} of {(drawn[j].Number == 0 ? "the key" : "No. " + drawn[j].Number)}.");
            }
        return problems;
    }
}
