using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Reference;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Reads the true centreline of pipes, cables and ducts that bend between their two ends. Several ways are tried; one is
    /// used only when its length agrees with the length Civil 3D records for the pipe (see <see cref="PipePath.Accept"/>). The 3D solids of the pipes
    /// are never built or cut: that work can close Civil 3D, and a pipe that stays unknown is only noted.
    /// </summary>
    internal sealed class Civil3DPath
    {
        private readonly Transaction _tr;
        private readonly Dictionary<ObjectId, PressurePipeRun> _runOf = new Dictionary<ObjectId, PressurePipeRun>();
        private readonly List<string> _failed = new List<string>();
        private readonly Dictionary<string, int> _used = new Dictionary<string, int>();

        public Civil3DPath(Transaction tr) { _tr = tr; }

        /// <summary>Remembers which pipe run each pipe of the network belongs to (its alignment and profile).</summary>
        public void AddRuns(PressurePipeNetwork net)
        {
            try
            {
                if (!net.HasPipeRun) return;
                foreach (PressurePipeRun run in net.PipeRuns)
                    foreach (ObjectId id in run.GetPartIds()) _runOf[id] = run;
            }
            catch (Exception ex) { AddinSettings.Log("Pipe runs: " + ex.Message); }
        }

        /// <summary>Notes how the bends were read and which pipes stay unknown.</summary>
        public void Note(ICollection<string> notes)
        {
            if (_used.Count > 0) notes.Add("Bends read for " + string.Join(", ", _used.Select(kv => $"{kv.Value} pipe(s) from {kv.Key}")) + ".");
            if (_failed.Count > 0) notes.Add($"Bends not read for {_failed.Count} pipe(s), so their route is not checked: {string.Join("; ", _failed.Take(8))}");
        }

        private static bool Straight(RefPart r) => r.Start is null || r.End is null || r.Length is null || PipePath.Known(r, 0.02);

        private bool Try(RefPart r, string how, Func<(List<double[]> Points, double Length)?> read, List<string> tried)
        {
            try
            {
                if (read() is not { } path) return false;
                if (PipePath.Accept(r, path.Points, path.Length))
                {
                    _used[how] = _used.TryGetValue(how, out var n) ? n + 1 : 1;
                    return true;
                }
                tried.Add($"{how} gives {path.Length:0.000}");
            }
            catch (Exception ex) { tried.Add($"{how}: {ex.Message}"); }
            return false;
        }

        // ---------------- pressure pipes ----------------

        public void Read(PressurePipe p, ObjectId id, RefPart r)
        {
            if (Straight(r)) return;
            var tried = new List<string>();
            double[] a = r.Start!, b = r.End!;
            double bulge = 0;
            try { if (p.IsCurve) { var g = p.CurveGeometry; bulge = Bulge(a, b, g.Bulge, () => g.GetArc2d()); } }
            catch (Exception ex) { tried.Add("plan arc: " + ex.Message); }

            if (Try(r, "vertical segments", () => p.HasVerticalSegments ? PipePath.Build(a, b, bulge, Pieces(p, a)) : ((List<double[]>, double)?)null, tried)) return;
            if (bulge != 0 && Try(r, "the plan arc", () => PipePath.Build(a, b, bulge, null), tried)) return;
            if (Try(r, "the vertical curve", () => p.IsVerticalCurve ? PipePath.Build(a, b, bulge, PipePath.VerticalCurve(PipePath.PlanLength(a, b, bulge), a[2], b[2], p.VerticalRadius, p.IsVerticalSag)) : ((List<double[]>, double)?)null, tried)) return;
            if (_runOf.TryGetValue(id, out var run))
            {
                if (Try(r, "the pipe run's profile", () => AlongProfile(p, a, b, bulge, run.ProfileId), tried)) return;
                if (Try(r, "the pipe run's reference profile", () => AlongProfile(p, a, b, bulge, run.ReferenceProfileId), tried)) return;
            }
            _failed.Add($"{r.Name} (recorded length {r.Length:0.000}, straight {PipePath.Distance(a, b):0.000}{(tried.Count > 0 ? ", " + string.Join(", ", tried) : "")})");
        }

        private static List<VerticalPiece> Pieces(PressurePipe p, double[] start)
        {
            var list = p.GetVerticalSegments().Select(s => new VerticalPiece { From = s.StartParameter, To = s.EndParameter, FromLevel = s.StartElevation, ToLevel = s.EndElevation })
                .OrderBy(s => Math.Min(s.From, s.To)).ToList();
            // The levels may be given for the bottom or top of the pipe: bring them to its centre, where the ends are.
            if (list.Count > 0)
            {
                var shift = start[2] - (list[0].From <= list[0].To ? list[0].FromLevel : list[0].ToLevel);
                if (Math.Abs(shift) > 1e-4) foreach (var s in list) { s.FromLevel += shift; s.ToLevel += shift; }
            }
            return list;
        }

        private (List<double[]>, double)? AlongProfile(PressurePipe p, double[] a, double[] b, double bulge, ObjectId profileId)
        {
            if (profileId.IsNull || _tr.GetObject(profileId, OpenMode.ForRead) is not Profile profile) return null;
            double s0 = p.StartStation, s1 = p.EndStation;
            if (Math.Abs(s1 - s0) < 1e-6) return null;
            var n = Math.Max(10, Math.Min(400, (int)Math.Ceiling(Math.Abs(s1 - s0))));
            var z = Enumerable.Range(0, n + 1).Select(i => profile.ElevationAt(s0 + (s1 - s0) * i / n)).ToList();
            var shift = a[2] - z[0];
            var pieces = Enumerable.Range(0, n).Select(i => new VerticalPiece { From = (double)i / n, To = (i + 1.0) / n, FromLevel = z[i] + shift, ToLevel = z[i + 1] + shift }).ToList();
            return PipePath.Build(a, b, bulge, pieces);
        }

        // ---------------- gravity pipes ----------------

        public void Read(Pipe p, RefPart r)
        {
            if (Straight(r)) return;
            var tried = new List<string>();
            double[] a = r.Start!, b = r.End!;
            if (Try(r, "the plan arc", () => { var g = p.CurveGeometry; return PipePath.Build(a, b, Bulge(a, b, g.Bulge, () => p.Curve2d), null); }, tried)) return;
            _failed.Add($"{r.Name} (recorded length {r.Length:0.000}, straight {PipePath.Distance(a, b):0.000}{(tried.Count > 0 ? ", " + string.Join(", ", tried) : "")})");
        }

        private static double Bulge(double[] a, double[] b, double bulge, Func<CircularArc2d?> arc)
        {
            if (Math.Abs(bulge) < 1e-9) return 0;
            try { if (arc() is { } c) return PipePath.SignedBulge(a, b, bulge, new[] { c.Center.X, c.Center.Y }); }
            catch (Exception) { }
            return bulge;
        }
    }
}
