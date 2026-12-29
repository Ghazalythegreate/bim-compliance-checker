using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Engine;
using BimChecker.Core.Reference;
using AcDocument = Autodesk.AutoCAD.ApplicationServices.Document;
using CivilEntity = Autodesk.Civil.DatabaseServices.Entity;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// "Collect reference model": reads the geometry of the open drawing into a <see cref="ReferenceModel"/>. Read-only.
    /// Each step that fails is noted in the file and the rest goes on.
    /// </summary>
    internal static class Civil3DReference
    {
        private const int MaxSurfaces = 8;
        private const int MaxLinePoints = 200000;
        private const double StationStep = 5;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static ReferenceModel Collect(AcDocument doc, ModelSnapshot? snapshot, string readBy, Action<string> progress)
        {
            var db = doc.Database;
            var m = new ReferenceModel
            {
                FileName = Path.GetFileNameWithoutExtension(doc.Name),
                FilePath = File.Exists(doc.Name) ? doc.Name : null,
                ReadBy = readBy,
                ReadAt = DateTime.Now,
                Example = new ReferenceExample { CollectedBy = Environment.UserName },
            };
            var civil = CivilDocument.GetCivilDocument(db);
            try
            {
                var zone = civil.Settings.DrawingSettings.UnitZoneSettings;
                m.Units = zone.DrawingUnits.ToString();
                m.CoordinateSystem = zone.CoordinateSystemCode;
            }
            catch (Exception ex) { m.Notes.Add("Units: " + ex.Message); }

            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var surfaces = new List<CivilSurface>();
            Step(m, "surfaces", () => ReadSurfaces(m, civil, tr, surfaces), progress);
            Step(m, "alignments and profiles", () => ReadAlignments(m, civil, tr), progress);
            Step(m, "pipe networks", () => ReadGravity(m, civil, tr), progress);
            Step(m, "pressure networks", () => ReadPressure(m, civil, tr), progress);
            Step(m, "blocks and linework", () => ReadModelSpace(m, db, tr), progress);
            Step(m, "ground levels under the parts", () => ReadGround(m, surfaces), progress);
            Step(m, "corridors", () => ReadCorridors(m, civil, tr), progress);
            tr.Commit();
            NoteReferences(m);

            if (snapshot is not null) AddProperties(m, snapshot);
            progress("Suggesting network types...");
            NetworkClassifier.Classify(m);
            return m;
        }

        /// <summary>
        /// The parts and blocks for the false geometry checks of a normal run: no surfaces, alignments, linework or ground.
        /// </summary>
        public static ReferenceModel CollectParts(Database db, Transaction tr, ModelSnapshot snapshot)
        {
            var m = new ReferenceModel { FileName = snapshot.FileName };
            var civil = CivilDocument.GetCivilDocument(db);
            Step(m, "pipe networks", () => ReadGravity(m, civil, tr), _ => { });
            Step(m, "pressure networks", () => ReadPressure(m, civil, tr), _ => { });
            Step(m, "blocks", () => ReadModelSpace(m, db, tr, blocksOnly: true), _ => { });
            AddProperties(m, snapshot);
            return m;
        }

        /// <summary>Adds the alignments with their profiles to parts that were collected by <see cref="CollectParts"/>.</summary>
        public static void AddAlignments(ReferenceModel m, Database db, Transaction tr) =>
            Step(m, "alignments and profiles", () => ReadAlignments(m, CivilDocument.GetCivilDocument(db), tr), _ => { });

        private static void Step(ReferenceModel m, string what, Action read, Action<string> progress)
        {
            progress("Collecting " + what + "...");
            StepTrace.Step("reading the geometry of " + what);
            try { read(); }
            catch (Exception ex)
            {
                m.Notes.Add($"Could not read {what}: {ex.Message}");
                AddinSettings.Log($"Collect reference {what}: {ex}");
            }
        }

        private static string Id(ObjectId id) => Civil3DModelHost.Id(id);
        private static double R(double v) => Math.Round(v, 4);
        private static double[] P(Point3d p) => new[] { R(p.X), R(p.Y), R(p.Z) };

        private static void Box(Autodesk.AutoCAD.DatabaseServices.Entity e, Action<double[], double[]> set)
        {
            try { var x = e.GeometricExtents; set(P(x.MinPoint), P(x.MaxPoint)); }
            catch (Exception) { }
        }

        private static string Safe(Func<string?> read)
        {
            try { return read() ?? ""; } catch (Exception) { return ""; }
        }

        private static double? SafeD(Func<double> read)
        {
            try { var v = read(); return double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : R(v); } catch (Exception) { return null; }
        }

        // ---------------- data references ----------------

        /// <summary>Notes an object that comes from another drawing by data reference, and whether its source was found.</summary>
        private static void Reference(ReferenceModel m, CivilEntity e, string kind, string name)
        {
            try
            {
                if (!e.IsReferenceObject || e.IsReferenceSubObject) return;
                m.References.Add(new RefReference
                {
                    Kind = kind, Name = name, Broken = !e.IsReferenceValid || !e.IsReferencedSourceExisting, OutOfDate = e.IsReferenceStale,
                });
            }
            catch (Exception ex) { AddinSettings.Log($"Collect reference, data reference {name}: {ex.Message}"); }
        }

        private static void NoteReferences(ReferenceModel m)
        {
            string List(IEnumerable<RefReference> r) { var l = r.Select(x => x.Kind + " " + x.Name).ToList(); return string.Join(", ", l.Take(5)) + (l.Count > 5 ? $" and {l.Count - 5} more" : ""); }
            var broken = m.References.Where(r => r.Broken).ToList();
            var old = m.References.Where(r => !r.Broken && r.OutOfDate).ToList();
            if (broken.Count > 0) m.Notes.Add($"Source drawing not found for {broken.Count} data reference(s): {List(broken)}. Their geometry may be missing or old.");
            if (old.Count > 0) m.Notes.Add($"{old.Count} data reference(s) are not synchronised with their source: {List(old)}.");
        }

        // ---------------- surfaces ----------------

        private static void ReadSurfaces(ReferenceModel m, CivilDocument civil, Transaction tr, List<CivilSurface> keep)
        {
            foreach (ObjectId id in civil.GetSurfaceIds())
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not CivilSurface s) continue;
                var r = new RefSurface { Id = Id(id), Name = s.Name, Kind = s.GetType().Name };
                Box(s, (a, b) => { r.Min = a; r.Max = b; });
                m.Surfaces.Add(r);
                Reference(m, s, "Surface", r.Name);
                if (keep.Count < MaxSurfaces) keep.Add(s);
            }
            if (m.Surfaces.Count > MaxSurfaces)
                m.Notes.Add($"Ground levels are read from the first {MaxSurfaces} of {m.Surfaces.Count} surfaces only.");
        }

        // ---------------- alignments ----------------

        private static void ReadAlignments(ReferenceModel m, CivilDocument civil, Transaction tr)
        {
            var ids = new List<ObjectId>();
            foreach (ObjectId id in civil.GetAlignmentIds()) ids.Add(id);
            foreach (ObjectId siteId in civil.GetSiteIds())
                if (tr.GetObject(siteId, OpenMode.ForRead) is Site site)
                    foreach (ObjectId id in site.GetAlignmentIds()) if (!ids.Contains(id)) ids.Add(id);

            foreach (var id in ids)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not Alignment a) continue;
                Reference(m, a, "Alignment", a.Name);
                var r = new RefAlignment { Id = Id(id), Name = a.Name, Layer = a.Layer, StartStation = R(a.StartingStation), EndStation = R(a.EndingStation) };
                var stations = Stations(a.StartingStation, a.EndingStation);
                foreach (var st in stations)
                {
                    try
                    {
                        double e = 0, n = 0;
                        a.PointLocation(st, 0, ref e, ref n);
                        r.Points.Add(new[] { R(st), R(e), R(n) });
                    }
                    catch (Exception) { }
                }
                foreach (ObjectId pid in a.GetProfileIds())
                {
                    if (tr.GetObject(pid, OpenMode.ForRead) is not Profile p) continue;
                    Reference(m, p, "Profile", p.Name);
                    var rp = new RefProfile { Name = p.Name, Kind = Safe(() => p.ProfileType.ToString()) };
                    foreach (var st in Stations(Math.Max(p.StartingStation, a.StartingStation), Math.Min(p.EndingStation, a.EndingStation)))
                    {
                        try { rp.Points.Add(new[] { R(st), R(p.ElevationAt(st)) }); }
                        catch (Exception) { }
                    }
                    r.Profiles.Add(rp);
                }
                m.Alignments.Add(r);
            }
        }

        private static IEnumerable<double> Stations(double from, double to)
        {
            if (to <= from) yield break;
            var step = Math.Max(StationStep, (to - from) / 5000);
            for (var s = from; s < to; s += step) yield return s;
            yield return to;
        }

        // ---------------- gravity networks ----------------

        private static void ReadGravity(ReferenceModel m, CivilDocument civil, Transaction tr)
        {
            var path = new Civil3DPath(tr);
            foreach (ObjectId nid in civil.GetPipeNetworkIds())
            {
                if (tr.GetObject(nid, OpenMode.ForRead) is not Network net) continue;
                Reference(m, net, "Pipe network", net.Name);
                var rn = new RefNetwork
                {
                    Id = Id(nid), Name = net.Name, Kind = "gravity",
                    ReferenceSurface = Safe(() => net.ReferenceSurfaceName), PartsList = Safe(() => net.PartsListName),
                };
                var byStructure = new Dictionary<string, List<string>>();
                var structures = new List<RefPart>();
                foreach (ObjectId pid in net.GetPipeIds())
                {
                    if (tr.GetObject(pid, OpenMode.ForRead) is not Pipe p) continue;
                    var r = Part(p, pid, "Pipe", net.Name, "gravity");
                    r.Start = P(p.StartPoint);
                    r.End = P(p.EndPoint);
                    r.InnerSize = SafeD(() => p.InnerDiameterOrWidth);
                    r.OuterSize = SafeD(() => p.OuterDiameterOrWidth);
                    r.OuterHeight = SafeD(() => p.OuterHeight);
                    r.Length = SafeD(() => p.Length3DCenterToCenter);
                    r.Slope = SafeD(() => p.Slope);
                    r.Shape = Safe(() => p.CrossSectionalShape.ToString());
                    r.CoverStart = SafeD(() => p.CoverOfStartPoint);
                    r.CoverEnd = SafeD(() => p.CoverOfEndpoint);
                    path.Read(p, r);
                    r.Connected = new List<string>();
                    foreach (var sid in new[] { p.StartStructureId, p.EndStructureId })
                    {
                        if (sid.IsNull) continue;
                        var s = Id(sid);
                        r.Connected.Add(s);
                        if (!byStructure.TryGetValue(s, out var list)) byStructure[s] = list = new List<string>();
                        list.Add(r.Id);
                    }
                    m.Parts.Add(r);
                    rn.PartCount++;
                }
                foreach (ObjectId sid in net.GetStructureIds())
                {
                    if (tr.GetObject(sid, OpenMode.ForRead) is not Structure s) continue;
                    var r = Part(s, sid, "Structure", net.Name, "gravity");
                    r.Location = P(s.Location);
                    r.Rim = SafeD(() => s.RimElevation);
                    r.Sump = SafeD(() => s.SumpElevation);
                    r.OuterSize = SafeD(() => s.DiameterOrWidth);
                    r.InnerSize = SafeD(() => s.InnerDiameterOrWidth);
                    r.Length = SafeD(() => s.Length);
                    r.Height = SafeD(() => s.Height);
                    r.Rotation = SafeD(() => s.Rotation * 180 / Math.PI);
                    r.Shape = Safe(() => s.BoundingShape.ToString());
                    r.Connected = byStructure.TryGetValue(r.Id, out var pipes) ? pipes : new List<string>();
                    m.Parts.Add(r);
                    rn.PartCount++;
                }
                m.Networks.Add(rn);
            }
            path.Note(m.Notes);
        }

        private static RefPart Part(Part p, ObjectId id, string kind, string network, string networkKind)
        {
            var r = new RefPart
            {
                Id = Id(id), Kind = kind, Name = p.Name, Layer = p.Layer, Network = network, NetworkKind = networkKind,
                Family = Safe(() => p.PartFamilyName), Size = Safe(() => p.PartSizeName),
                Description = Safe(() => p.PartDescription), Material = Safe(() => p.Material),
            };
            Box(p, (a, b) => { r.Min = a; r.Max = b; });
            return r;
        }

        // ---------------- pressure networks ----------------

        private static void ReadPressure(ReferenceModel m, CivilDocument civil, Transaction tr)
        {
            var path = new Civil3DPath(tr);
            foreach (ObjectId nid in civil.GetPressurePipeNetworkIds())
            {
                if (tr.GetObject(nid, OpenMode.ForRead) is not PressurePipeNetwork net) continue;
                Reference(m, net, "Pressure network", net.Name);
                var rn = new RefNetwork { Id = Id(nid), Name = net.Name, Kind = "pressure" };
                path.AddRuns(net);
                void Add(ObjectId id, string kind)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is not PressurePart p) return;
                    var r = new RefPart
                    {
                        Id = Id(id), Kind = kind, Name = p.Name, Layer = p.Layer, Network = net.Name, NetworkKind = "pressure",
                        Family = Safe(() => p.PartFamilyName), Description = Safe(() => p.PartDescription), Connected = new List<string>(),
                    };
                    Box(p, (a, b) => { r.Min = a; r.Max = b; });
                    switch (p)
                    {
                        case PressurePipe pp:
                            r.Start = P(pp.StartPoint);
                            r.End = P(pp.EndPoint);
                            r.InnerSize = SafeD(() => pp.InnerDiameter);
                            r.OuterSize = SafeD(() => pp.OuterDiameter);
                            r.Length = SafeD(() => pp.Length3DCenterToCenter);
                            path.Read(pp, id, r);
                            break;
                        case PressureFitting f: r.Location = P(f.Location); break;
                        case PressureAppurtenance ap: r.Location = P(ap.Location); break;
                    }
                    for (int i = 0; i < p.ConnectionCount; i++)
                    {
                        try
                        {
                            using var c = p.GetConnectionAt(i);
                            if (c is not null && !c.Open && !c.ConnectedId.IsNull) r.Connected.Add(Id(c.ConnectedId));
                        }
                        catch (Exception) { }
                    }
                    m.Parts.Add(r);
                    rn.PartCount++;
                }
                foreach (ObjectId id in net.GetPipeIds()) Add(id, "PressurePipe");
                foreach (ObjectId id in net.GetFittingIds()) Add(id, "PressureFitting");
                foreach (ObjectId id in net.GetAppurtenanceIds()) Add(id, "PressureAppurtenance");
                m.Networks.Add(rn);
            }
            path.Note(m.Notes);
        }

        // ---------------- model space ----------------

        private static void ReadModelSpace(ReferenceModel m, Database db, Transaction tr, bool blocksOnly = false)
        {
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            int points = 0;
            bool cut = false;
            foreach (ObjectId id in ms)
            {
                Autodesk.AutoCAD.DatabaseServices.DBObject obj;
                try { obj = tr.GetObject(id, OpenMode.ForRead); }
                catch (Exception) { continue; }
                if (blocksOnly && obj is not BlockReference) continue;
                switch (obj)
                {
                    // An attached xref sits at 0,0 and is not a part of this model.
                    case BlockReference x when IsXref(x, tr): break;
                    case BlockReference br:
                        var b = new RefBlock
                        {
                            Id = Id(id), Name = Civil3DModelHost.BlockName(br, tr), Layer = br.Layer, Position = P(br.Position),
                            Rotation = R(br.Rotation * 180 / Math.PI), Scale = R(br.ScaleFactors.X),
                        };
                        Box(br, (a, c) => { b.Min = a; b.Max = c; });
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            try
                            {
                                if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar && !string.IsNullOrEmpty(ar.TextString))
                                    (b.Attributes ??= new Dictionary<string, string>())[ar.Tag] = ar.TextString;
                            }
                            catch (Exception) { }
                        }
                        m.Blocks.Add(b);
                        break;
                    case FeatureLine fl:
                        AddLine(m, id, "FeatureLine", fl.Name, fl.Layer, () => fl.GetPoints(Autodesk.Civil.FeatureLinePointType.AllPoints).Cast<Point3d>(), ref points, ref cut);
                        break;
                    case CivilEntity:
                        break; // pipes, alignments... read above
                    case Line l:
                        AddLine(m, id, "Line", null, l.Layer, () => new[] { l.StartPoint, l.EndPoint }, ref points, ref cut);
                        break;
                    case Polyline pl:
                        AddLine(m, id, "Polyline", null, pl.Layer, () => Enumerable.Range(0, pl.NumberOfVertices).Select(i => pl.GetPoint3dAt(i))
                            .Concat(pl.Closed && pl.NumberOfVertices > 0 ? new[] { pl.GetPoint3dAt(0) } : new Point3d[0]), ref points, ref cut);
                        break;
                    case Polyline3d p3:
                        AddLine(m, id, "Polyline3d", null, p3.Layer, () => Vertices(p3, tr), ref points, ref cut);
                        break;
                    case Polyline2d p2:
                        AddLine(m, id, "Polyline2d", null, p2.Layer, () => Vertices(p2, tr), ref points, ref cut);
                        break;
                    case Solid3d solid:
                        var box = new RefBox { Id = Id(id), Kind = "Solid3d", Layer = solid.Layer };
                        Box(solid, (a, c) => { box.Min = a; box.Max = c; });
                        m.Boxes.Add(box);
                        break;
                }
            }
            if (cut) m.Notes.Add($"Linework was cut at {MaxLinePoints} points; the rest of the lines and polylines are left out.");
        }

        private static bool IsXref(BlockReference br, Transaction tr)
        {
            try { return tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) is BlockTableRecord t && (t.IsFromExternalReference || t.IsFromOverlayReference); }
            catch (Exception) { return false; }
        }

        private static IEnumerable<Point3d> Vertices(Polyline3d p, Transaction tr)
        {
            foreach (ObjectId v in p)
                if (tr.GetObject(v, OpenMode.ForRead) is PolylineVertex3d pv) yield return pv.Position;
        }

        private static IEnumerable<Point3d> Vertices(Polyline2d p, Transaction tr)
        {
            foreach (ObjectId v in p)
                if (tr.GetObject(v, OpenMode.ForRead) is Vertex2d pv) yield return pv.Position;
        }

        private static void AddLine(ReferenceModel m, ObjectId id, string kind, string? name, string layer, Func<IEnumerable<Point3d>> read, ref int points, ref bool cut)
        {
            if (points >= MaxLinePoints) { cut = true; return; }
            try
            {
                var pts = read().Select(P).ToList();
                if (pts.Count < 2) return;
                points += pts.Count;
                m.Lines.Add(new RefLine { Id = Id(id), Kind = kind, Name = name, Layer = layer, Points = pts });
            }
            catch (Exception) { }
        }

        // ---------------- ground ----------------

        private static void ReadGround(ReferenceModel m, List<CivilSurface> surfaces)
        {
            if (surfaces.Count == 0) { m.Notes.Add("The drawing has no surface, so no ground levels were read."); return; }
            double? At(CivilSurface s, double x, double y)
            {
                try { return R(s.FindElevationAtXY(x, y)); } catch (Exception) { return null; }
            }
            foreach (var p in m.Parts)
            {
                var ground = new Dictionary<string, double?[]>();
                foreach (var s in surfaces)
                {
                    double?[] levels;
                    if (p.Start is not null && p.End is not null)
                        levels = new[] { At(s, p.Start[0], p.Start[1]), At(s, (p.Start[0] + p.End[0]) / 2, (p.Start[1] + p.End[1]) / 2), At(s, p.End[0], p.End[1]) };
                    else if (p.Location is not null)
                        levels = new[] { At(s, p.Location[0], p.Location[1]) };
                    else continue;
                    if (levels.Any(v => v is not null)) ground[s.Name] = levels;
                }
                if (ground.Count > 0) p.Ground = ground;
            }
            foreach (var b in m.Blocks)
            {
                var ground = new Dictionary<string, double?>();
                foreach (var s in surfaces)
                    if (At(s, b.Position[0], b.Position[1]) is { } z) ground[s.Name] = z;
                if (ground.Count > 0) b.Ground = ground;
            }
        }

        // ---------------- corridors ----------------

        private static void ReadCorridors(ReferenceModel m, CivilDocument civil, Transaction tr)
        {
            foreach (ObjectId id in civil.CorridorCollection)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not Corridor c) continue;
                Reference(m, c, "Corridor", c.Name);
                var box = new RefBox { Id = Id(id), Kind = "Corridor", Name = c.Name, Layer = c.Layer };
                Box(c, (a, b) => { box.Min = a; box.Max = b; });
                m.Boxes.Add(box);
            }
        }

        // ---------------- property sets ----------------

        /// <summary>Uniclass codes and other property set values of the parts, from the model snapshot.</summary>
        private static void AddProperties(ReferenceModel m, ModelSnapshot snapshot)
        {
            var byId = snapshot.Elements.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var p in m.Parts)
            {
                if (!byId.TryGetValue(p.Id, out var e)) continue;
                var props = e.Props.Where(kv => kv.Key.IndexOf('.') > 0 && kv.Key[0] != '_' && !string.IsNullOrEmpty(kv.Value))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                if (props.Count > 0) p.Props = props;
            }
        }
    }
}
