using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using BimChecker.AddinUi;
using BimChecker.Core.Engine;

namespace BimChecker.Revit
{
    /// <summary>
    /// Geometry and connection checks for MEP parts: open connectors, connectors that touch without being connected,
    /// and connected parts whose size or system differ. Also makes the snapshot pictures for the report.
    /// </summary>
    internal static class RevitGeometry
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const double MmPerFoot = 304.8;

        private static readonly HashSet<long> MepCategories = new HashSet<long>
        {
            (long)BuiltInCategory.OST_DuctCurves, (long)BuiltInCategory.OST_PipeCurves, (long)BuiltInCategory.OST_CableTray,
            (long)BuiltInCategory.OST_Conduit, (long)BuiltInCategory.OST_FlexDuctCurves, (long)BuiltInCategory.OST_FlexPipeCurves,
            (long)BuiltInCategory.OST_DuctFitting, (long)BuiltInCategory.OST_PipeFitting, (long)BuiltInCategory.OST_CableTrayFitting,
            (long)BuiltInCategory.OST_ConduitFitting, (long)BuiltInCategory.OST_DuctAccessory, (long)BuiltInCategory.OST_PipeAccessory,
        };

        public static bool IsMepPart(Element el) => el.Category is { } c && MepCategories.Contains(c.Id.Value);

        public static ConnectorSet? Connectors(Element el) => el switch
        {
            MEPCurve curve => curve.ConnectorManager?.Connectors,
            FamilyInstance fi => fi.MEPModel?.ConnectorManager?.Connectors,
            _ => null,
        };

        private static IEnumerable<Connector> PhysicalEnds(Element el)
        {
            var set = Connectors(el);
            if (set is null) yield break;
            foreach (Connector c in set)
                if (c.ConnectorType == ConnectorType.End) yield return c;
        }

        private static string Mm(XYZ p) =>
            string.Format(Inv, "({0:0},{1:0},{2:0} mm)", p.X * MmPerFoot, p.Y * MmPerFoot, p.Z * MmPerFoot);

        private static string Label(Element el) => $"{el.Category?.Name}: {el.Name} (id {el.Id.Value})";

        /// <summary>Sets OpenEnds on MEP parts and fills connectorsNearNotConnected and connectionMismatches.</summary>
        public static void Read(Document doc, ModelSnapshot m, IDictionary<string, double> tolerances)
        {
            m.Collection("kinds.MepPart");
            var near = m.Collection("connectorsNearNotConnected");
            var mismatches = m.Collection("connectionMismatches");
            var gap = (tolerances.TryGetValue("connectorGapMm", out var g) ? g : 10) / MmPerFoot;

            var byId = m.Elements.Where(e => e.Kind == "FamilyInstance").ToDictionary(e => e.Id, StringComparer.Ordinal);
            var open = new List<(Element El, Connector C)>();
            var seenPairs = new HashSet<string>();

            foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType().WhereElementIsViewIndependent())
            {
                if (!IsMepPart(el)) continue;
                int openCount = 0;
                var where = new List<string>();
                foreach (var c in PhysicalEnds(el))
                {
                    if (!c.IsConnected)
                    {
                        openCount++;
                        where.Add(Mm(c.Origin));
                        open.Add((el, c));
                        continue;
                    }
                    foreach (Connector other in c.AllRefs)
                    {
                        var owner = other.Owner;
                        if (owner is null || owner.Id == el.Id || other.ConnectorType != ConnectorType.End || !IsMepPart(owner)) continue;
                        var key = Math.Min(el.Id.Value, owner.Id.Value) + "|" + Math.Max(el.Id.Value, owner.Id.Value);
                        if (!seenPairs.Add(key)) continue;
                        var problem = Mismatch(el, c, owner, other);
                        if (problem is null) continue;
                        mismatches.Add(new SnapshotItem
                        {
                            Id = el.Id.Value.ToString(Inv), ElementName = el.Name, Category = el.Category?.Name,
                            Name = $"{problem.Value.What} at {Mm(c.Origin)}: connected to {Label(owner)}.",
                            Suggested = problem.Value.Fix,
                        });
                    }
                }
                if (byId.TryGetValue(el.Id.Value.ToString(Inv), out var e))
                {
                    e.AlsoKinds ??= new List<string>();
                    e.AlsoKinds.Add("MepPart");
                    e.Props["OpenEnds"] = openCount.ToString(Inv);
                    if (openCount > 0) e.Props["OpenEndDetail"] = "Open at " + string.Join(", ", where) + ".";
                }
            }

            // Open connectors that sit on top of each other: drawn to meet, but never connected.
            var cells = new Dictionary<(long, long, long), List<int>>();
            (long, long, long) Cell(XYZ p) => ((long)Math.Floor(p.X / gap), (long)Math.Floor(p.Y / gap), (long)Math.Floor(p.Z / gap));
            for (int i = 0; i < open.Count; i++)
            {
                var k = Cell(open[i].C.Origin);
                if (!cells.TryGetValue(k, out var list)) cells[k] = list = new List<int>();
                list.Add(i);
            }
            var reported = new HashSet<string>();
            for (int i = 0; i < open.Count; i++)
            {
                var (ci, cj, ck) = Cell(open[i].C.Origin);
                for (long a = ci - 1; a <= ci + 1; a++)
                for (long b = cj - 1; b <= cj + 1; b++)
                for (long c = ck - 1; c <= ck + 1; c++)
                {
                    if (!cells.TryGetValue((a, b, c), out var list)) continue;
                    foreach (var j in list)
                    {
                        if (j <= i || open[j].El.Id == open[i].El.Id) continue;
                        if (open[i].C.Origin.DistanceTo(open[j].C.Origin) > gap) continue;
                        var key = Math.Min(open[i].El.Id.Value, open[j].El.Id.Value) + "|" + Math.Max(open[i].El.Id.Value, open[j].El.Id.Value);
                        if (!reported.Add(key)) continue;
                        near.Add(new SnapshotItem
                        {
                            Id = open[i].El.Id.Value.ToString(Inv), ElementName = open[i].El.Name, Category = open[i].El.Category?.Name,
                            Name = $"Meets {Label(open[j].El)} at {Mm(open[i].C.Origin)} but is not connected.",
                            Suggested = $"Connect to {open[j].El.Name} (id {open[j].El.Id.Value})",
                        });
                    }
                }
            }
        }

        private static (string What, string Fix)? Mismatch(Element a, Connector ca, Element b, Connector cb)
        {
            try
            {
                if (ca.Shape == cb.Shape)
                {
                    if (ca.Shape == ConnectorProfileType.Round && Math.Abs(ca.Radius - cb.Radius) * 2 * MmPerFoot > 1)
                        return ($"Size differs: Ø{ca.Radius * 2 * MmPerFoot:0} mm against Ø{cb.Radius * 2 * MmPerFoot:0} mm",
                                $"Set both to the same size, or insert a reducer between {a.Name} and {b.Name}");
                    if (ca.Shape is ConnectorProfileType.Rectangular or ConnectorProfileType.Oval
                        && (Math.Abs(ca.Width - cb.Width) * MmPerFoot > 1 || Math.Abs(ca.Height - cb.Height) * MmPerFoot > 1))
                        return ($"Size differs: {ca.Width * MmPerFoot:0}x{ca.Height * MmPerFoot:0} mm against {cb.Width * MmPerFoot:0}x{cb.Height * MmPerFoot:0} mm",
                                $"Set both to the same size, or insert a transition between {a.Name} and {b.Name}");
                }
            }
            catch (Exception) { /* connectors without a size (cable tray ends) */ }

            var sa = SystemType(a);
            var sb = SystemType(b);
            if (!string.IsNullOrEmpty(sa) && !string.IsNullOrEmpty(sb) && !string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase))
                return ($"System differs: '{sa}' against '{sb}'", $"Set the system of {b.Name} to '{sa}' (or the reverse)");
            return null;
        }

        private static string? SystemType(Element el)
        {
            var p = el.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM) ?? el.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
            var v = p?.AsValueString();
            return string.IsNullOrWhiteSpace(v) || v == "Undefined" ? null : v;
        }

        // ---------------- snapshots ----------------

        /// <summary>
        /// One picture per element: a temporary 3D view boxed around the element, element in red.
        /// Everything is made inside a transaction group that is rolled back, so the model is left exactly as it was.
        /// </summary>
        public static IDictionary<string, byte[]> Snapshots(Document doc, IList<string> ids, Action<string> progress)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (doc.IsReadOnly || doc.IsModifiable) return result;
            var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft is null) return result;
            var solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
            var red = new Color(230, 30, 30);
            var pad = 1500 / MmPerFoot;

            var dir = Path.Combine(Path.GetTempPath(), "BimCheckerSnapshots", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            using var group = new TransactionGroup(doc, "BIM checker snapshots");
            group.Start();
            try
            {
                View3D view;
                using (var t = new Transaction(doc, "Snapshot view"))
                {
                    t.Start();
                    view = View3D.CreateIsometric(doc, vft.Id);
                    view.ViewTemplateId = ElementId.InvalidElementId;
                    view.DetailLevel = ViewDetailLevel.Fine;
                    view.DisplayStyle = DisplayStyle.ShadingWithEdges;
                    t.Commit();
                }
                ElementId? previous = null;
                int n = 0;
                foreach (var s in ids)
                {
                    if (!long.TryParse(s, out var v)) continue;
                    var el = doc.GetElement(new ElementId(v));
                    // A title block (splash screen) is pictured as its whole sheet.
                    if (el is FamilyInstance fi && fi.Category?.Id.Value == (long)BuiltInCategory.OST_TitleBlocks && doc.GetElement(fi.OwnerViewId) is ViewSheet sheet)
                    {
                        progress($"Snapshot {++n} of {ids.Count}...");
                        try
                        {
                            var prefix = "sheet" + n.ToString(Inv);
                            var options = new ImageExportOptions
                            {
                                ExportRange = ExportRange.SetOfViews,
                                FilePath = Path.Combine(dir, prefix),
                                ZoomType = ZoomFitType.FitToPage,
                                FitDirection = FitDirectionType.Horizontal,
                                PixelSize = 1800,
                                ImageResolution = ImageResolution.DPI_150,
                                HLRandWFViewsFileType = ImageFileType.PNG,
                                ShadowViewsFileType = ImageFileType.PNG,
                            };
                            options.SetViewsAndSheets(new List<ElementId> { sheet.Id });
                            doc.ExportImage(options);
                            var file = Directory.GetFiles(dir, prefix + "*.png").FirstOrDefault();
                            if (file is not null) result[s] = File.ReadAllBytes(file);
                        }
                        catch (Exception ex) { AddinSettings.Log($"Revit sheet snapshot {s}: {ex.Message}"); }
                        continue;
                    }
                    var box = el?.get_BoundingBox(null);
                    if (el is null || box is null) continue;
                    progress($"Snapshot {++n} of {ids.Count}...");
                    try
                    {
                        using (var t = new Transaction(doc, "Snapshot " + n))
                        {
                            t.Start();
                            if (previous is not null) view.SetElementOverrides(previous, new OverrideGraphicSettings());
                            view.SetSectionBox(new BoundingBoxXYZ { Min = box.Min - new XYZ(pad, pad, pad), Max = box.Max + new XYZ(pad, pad, pad) });
                            view.IsSectionBoxActive = true;
                            var ogs = new OverrideGraphicSettings();
                            ogs.SetProjectionLineColor(red);
                            ogs.SetProjectionLineWeight(8);
                            if (solid is not null)
                            {
                                ogs.SetSurfaceForegroundPatternId(solid.Id);
                                ogs.SetSurfaceForegroundPatternColor(red);
                            }
                            view.SetElementOverrides(el.Id, ogs);
                            previous = el.Id;
                            t.Commit();
                        }
                        var prefix = "snap" + n.ToString(Inv);
                        var options = new ImageExportOptions
                        {
                            ExportRange = ExportRange.SetOfViews,
                            FilePath = Path.Combine(dir, prefix),
                            ZoomType = ZoomFitType.FitToPage,
                            FitDirection = FitDirectionType.Horizontal,
                            PixelSize = 900,
                            ImageResolution = ImageResolution.DPI_150,
                            HLRandWFViewsFileType = ImageFileType.PNG,
                            ShadowViewsFileType = ImageFileType.PNG,
                        };
                        options.SetViewsAndSheets(new List<ElementId> { view.Id });
                        doc.ExportImage(options);
                        var file = Directory.GetFiles(dir, prefix + "*.png").FirstOrDefault();
                        if (file is not null) result[s] = File.ReadAllBytes(file);
                    }
                    catch (Exception ex) { AddinSettings.Log($"Revit snapshot {s}: {ex.Message}"); }
                }
            }
            finally
            {
                group.RollBack();
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
            return result;
        }
    }
}
