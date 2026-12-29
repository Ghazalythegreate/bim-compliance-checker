using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using BimChecker.AddinUi;
using BimChecker.Core.Engine;

namespace BimChecker.Revit
{
    /// <summary>
    /// Reads a Revit model into a <see cref="ModelSnapshot"/>. Read-only.
    /// Each part is read on its own: when one fails, the rest still runs and the failure is noted in the report.
    /// </summary>
    public sealed class RevitModelHost : IModelHost
    {
        private Document Doc { get; }
        /// <summary>The file this model was opened from by the folder check: a detached model does not know its own name.</summary>
        private readonly string? _path;

        public RevitModelHost(Document doc, string? path = null) { Doc = doc; _path = path; }

        public string ProductName => "Revit " + Doc.Application.VersionNumber;
        public string Platform => "revit";
        public string ModelName => _path is null ? Doc.Title : Path.GetFileNameWithoutExtension(_path);
        public string ModelPath => CentralOrLocalPath() ?? "";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Structural categories: their elements also count as "StructuralElement".</summary>
        private static readonly HashSet<long> StructuralCategories = new HashSet<long>
        {
            (long)BuiltInCategory.OST_StructuralColumns, (long)BuiltInCategory.OST_StructuralFraming,
            (long)BuiltInCategory.OST_StructuralFoundation, (long)BuiltInCategory.OST_StructuralTruss,
            (long)BuiltInCategory.OST_StructConnections, (long)BuiltInCategory.OST_Rebar,
        };

        /// <summary>Model categories that are not "model elements" for the checks (read separately or not real objects).</summary>
        private static readonly HashSet<long> SkippedCategories = new HashSet<long>
        {
            (long)BuiltInCategory.OST_Rooms, (long)BuiltInCategory.OST_Areas, (long)BuiltInCategory.OST_MEPSpaces,
            (long)BuiltInCategory.OST_RvtLinks, (long)BuiltInCategory.OST_IOSModelGroups, (long)BuiltInCategory.OST_Lines,
            (long)BuiltInCategory.OST_Cameras, (long)BuiltInCategory.OST_SketchLines, (long)BuiltInCategory.OST_Materials,
            (long)BuiltInCategory.OST_RoomSeparationLines, (long)BuiltInCategory.OST_MEPSpaceSeparationLines,
            (long)BuiltInCategory.OST_AreaSchemeLines, (long)BuiltInCategory.OST_ProjectBasePoint,
            (long)BuiltInCategory.OST_SharedBasePoint, (long)BuiltInCategory.OST_ProjectInformation,
        };

        private double _duplicateMm = 10;

        public IDictionary<string, byte[]> Snapshots(IList<string> elementIds, Action<string> progress) =>
            RevitGeometry.Snapshots(Doc, elementIds, progress);

        public ModelSnapshot ReadModel(ICollection<string> parameterNames, IDictionary<string, double> tolerances, Action<string> progress)
        {
            if (tolerances.TryGetValue("duplicateMm", out var dup) && dup > 0) _duplicateMm = dup;
            var m = new ModelSnapshot
            {
                Platform = "revit",
                FileName = FileNameWithoutExtension(),
                FilePath = CentralOrLocalPath(),
                ReadBy = ProductName,
                ReadAt = DateTime.Now,
            };
            var wanted = parameterNames.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            Step(m, "model information", () => ReadDocument(m), progress);
            Step(m, "warnings", () => ReadWarnings(m), progress);
            Step(m, "views and sheets", () => ReadViews(m, wanted), progress);
            Step(m, "levels, parameters and settings", () => ReadSettings(m), progress);
            Step(m, "families and types", () => ReadFamilies(m), progress);
            Step(m, "model elements", () => ReadElements(m, wanted), progress);
            Step(m, "MEP connections", () => RevitGeometry.Read(Doc, m, tolerances), progress);
            Step(m, "rooms", () => ReadRooms(m, wanted), progress);
            Step(m, "worksets and links", () => ReadWorksetsAndLinks(m), progress);
            Step(m, "lines, groups and imports", () => ReadLinesGroupsImports(m), progress);
            Step(m, "project information", () => ReadProjectInformation(m), progress);
            Step(m, "title blocks and splash screen", () => ReadTitleBlocks(m), progress);
            Step(m, "unused items", () => ReadPurgeable(m), progress);
            return m;
        }

        private static void Step(ModelSnapshot m, string what, Action read, Action<string> progress)
        {
            progress("Reading " + what + "...");
            // Revit closed by itself at this step on this file before: it is left out, and the result says so.
            if (StepTrace.LeftOut("reading " + what) is { } when) { m.ReadNotes.Add(StepTrace.LeftOutNote("reading " + what, when)); return; }
            StepTrace.Step("reading " + what);
            try { read(); }
            catch (Exception ex)
            {
                m.ReadNotes.Add($"Could not read {what}: {ex.Message}");
                AddinSettings.Log($"Revit read {what}: {ex}");
            }
        }

        // ---------------- document ----------------

        private string? CentralOrLocalPath()
        {
            if (_path is not null) return _path;
            try
            {
                if (Doc.IsWorkshared)
                {
                    var central = Doc.GetWorksharingCentralModelPath();
                    if (central is not null)
                    {
                        var visible = ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                        if (!string.IsNullOrEmpty(visible)) return visible;
                    }
                }
            }
            catch (Exception) { }
            return string.IsNullOrEmpty(Doc.PathName) ? null : Doc.PathName;
        }

        private string FileNameWithoutExtension()
        {
            var path = CentralOrLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                var name = path!.Replace('/', '\\');
                name = name.Substring(name.LastIndexOf('\\') + 1);
                return name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rte", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring(0, name.Length - 4) : name;
            }
            return Doc.Title;
        }

        private void ReadDocument(ModelSnapshot m)
        {
            var d = m.Document;
            d["FileName"] = m.FileName;
            d["SoftwareVersion"] = Doc.Application.VersionNumber;
            d["SoftwareBuild"] = Doc.Application.VersionBuild;
            d["ModelKind"] = "3D";
            d["IsWorkshared"] = Doc.IsWorkshared ? "true" : "false";
            d["IsTemplate"] = Doc.PathName.EndsWith(".rte", StringComparison.OrdinalIgnoreCase) ? "true" : "false";

            var path = CentralOrLocalPath();
            var local = Doc.PathName;
            foreach (var p in new[] { path, local })
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    d["FileSizeMb"] = (new FileInfo(p).Length / 1048576.0).ToString("0.0", Inv);
                    break;
                }
            if (!d.ContainsKey("FileSizeMb")) m.ReadNotes.Add("File size: the model file is not on this computer's disk (cloud or not saved yet).");

            try
            {
                var unit = Doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId();
                d["LengthUnit"] = LabelUtils.GetLabelForUnit(unit);
            }
            catch (Exception ex) { m.ReadNotes.Add("Length unit: " + ex.Message); }

            try
            {
                var cs = Doc.SiteLocation?.GeoCoordinateSystemId;
                d["CoordinateSystem"] = cs ?? "";
            }
            catch (Exception ex) { m.ReadNotes.Add("Coordinate system: " + ex.Message); }

            try { d["SurveyPoint"] = Point(BasePoint.GetSurveyPoint(Doc).SharedPosition); } catch (Exception ex) { m.ReadNotes.Add("Survey point: " + ex.Message); }
            try { d["ProjectBasePoint"] = Point(BasePoint.GetProjectBasePoint(Doc).SharedPosition); } catch (Exception ex) { m.ReadNotes.Add("Project base point: " + ex.Message); }
            try
            {
                var loc = Doc.ActiveProjectLocation;
                if (loc is not null) d["SharedSite"] = loc.Name;
            }
            catch (Exception) { }

            try
            {
                var id = StartingViewSettings.GetStartingViewSettings(Doc).ViewId;
                d["StartingView"] = id == ElementId.InvalidElementId ? "" : Doc.GetElement(id)?.Name ?? "";
            }
            catch (Exception ex) { m.ReadNotes.Add("Starting view: " + ex.Message); }

            d["GenericModelCount"] = new FilteredElementCollector(Doc).OfCategory(BuiltInCategory.OST_GenericModel)
                .WhereElementIsNotElementType().GetElementCount().ToString(Inv);
        }

        /// <summary>Shared coordinates in metres: "E,N,Elevation".</summary>
        private static string Point(XYZ p)
        {
            double M(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
            return string.Format(Inv, "{0:0.000},{1:0.000},{2:0.000}", M(p.X), M(p.Y), M(p.Z));
        }

        private void ReadWarnings(ModelSnapshot m)
        {
            var warnings = Doc.GetWarnings();
            m.Document["WarningCount"] = warnings.Count.ToString(Inv);
            var all = m.Collection("warnings");
            var rooms = m.Collection("roomWarnings");
            foreach (var w in warnings)
            {
                var ids = w.GetFailingElements();
                var first = ids.Count > 0 ? ids.First().Value.ToString(Inv) : null;
                var text = w.GetDescriptionText();
                all.Add(new SnapshotItem { Name = text, Id = first });
                if (text.IndexOf("room", StringComparison.OrdinalIgnoreCase) >= 0)
                    rooms.Add(new SnapshotItem { Name = text, Id = first });
            }
        }

        // ---------------- views ----------------

        private void ReadViews(ModelSnapshot m, List<string> wanted)
        {
            var placed = new HashSet<long>();
            var sheets = new FilteredElementCollector(Doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
            foreach (var s in sheets)
            {
                foreach (var id in s.GetAllPlacedViews()) placed.Add(id.Value);
                if (s.IsPlaceholder) continue;
                var e = Element(s, "Sheet", "Sheets", s.Name);
                e.Props["SheetNumber"] = s.SheetNumber;
                e.Props["Number"] = s.SheetNumber;
                AddParameters(e, s, null, wanted);
                m.Elements.Add(e);
            }
            m.Collection("kinds.Sheet");

            var views = m.Collection("views");
            var notOnSheets = m.Collection("viewsNotOnSheets");
            var schedules = m.Collection("schedules");
            m.Collection("kinds.View");
            m.Collection("kinds.ViewTemplate");
            foreach (var v in new FilteredElementCollector(Doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v is ViewSheet) continue;
                var id = v.Id.Value.ToString(Inv);
                if (v.IsTemplate)
                {
                    var t = Element(v, "ViewTemplate", "View Templates", v.Name);
                    t.Props["ViewType"] = v.ViewType.ToString();
                    m.Elements.Add(t);
                    continue;
                }
                if (v.ViewType is ViewType.ProjectBrowser or ViewType.SystemBrowser or ViewType.Internal or ViewType.Undefined) continue;
                if (v is ViewSchedule vs)
                {
                    if (vs.IsTitleblockRevisionSchedule || vs.IsInternalKeynoteSchedule) continue;
                    schedules.Add(new SnapshotItem { Name = v.Name, Id = id });
                    continue;
                }
                views.Add(new SnapshotItem { Name = v.Name, Id = id });
                var onSheet = placed.Contains(v.Id.Value);
                if (!onSheet && v.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.Elevation or ViewType.Section
                        or ViewType.Detail or ViewType.DraftingView or ViewType.AreaPlan or ViewType.EngineeringPlan or ViewType.ThreeD)
                    notOnSheets.Add(new SnapshotItem { Name = v.Name, Id = id });

                var e = Element(v, "View", "Views", v.Name);
                e.Props["IsTemplate"] = "false";
                e.Props["IsOnSheet"] = onSheet ? "true" : "false";
                e.Props["ViewType"] = v.ViewType.ToString();
                var template = v.ViewTemplateId == ElementId.InvalidElementId ? "" : Doc.GetElement(v.ViewTemplateId)?.Name ?? "";
                e.Props["ViewTemplate"] = template;
                AddParameters(e, v, null, wanted);
                m.Elements.Add(e);
            }
        }

        // ---------------- settings ----------------

        private void ReadSettings(ModelSnapshot m)
        {
            var levels = m.Collection("levels");
            m.Collection("kinds.Level");
            foreach (var l in new FilteredElementCollector(Doc).OfClass(typeof(Level)).Cast<Level>())
            {
                levels.Add(new SnapshotItem { Name = l.Name, Id = l.Id.Value.ToString(Inv) });
                var e = Element(l, "Level", "Levels", l.Name);
                e.Props["Elevation"] = UnitUtils.ConvertFromInternalUnits(l.Elevation, UnitTypeId.Meters).ToString("0.000", Inv);
                m.Elements.Add(e);
            }

            var shared = m.Collection("sharedParameters");
            foreach (var p in new FilteredElementCollector(Doc).OfClass(typeof(SharedParameterElement)).Cast<SharedParameterElement>())
                shared.Add(new SnapshotItem { Name = p.Name, Id = p.Id.Value.ToString(Inv) });

            var dwg = m.Collection("exportSetups.dwg");
            foreach (var s in new FilteredElementCollector(Doc).OfClass(typeof(ExportDWGSettings)))
                dwg.Add(new SnapshotItem { Name = s.Name, Id = s.Id.Value.ToString(Inv) });
            m.ReadNotes.Add("IFC export setups are kept by the IFC exporter and are not read yet: the IFC setup check shows as not checked.");

            var options = m.Collection("designOptions.secondary");
            foreach (var o in new FilteredElementCollector(Doc).OfClass(typeof(DesignOption)).Cast<DesignOption>())
                if (!o.IsPrimary) options.Add(new SnapshotItem { Name = o.Name, Id = o.Id.Value.ToString(Inv) });

            m.Collection("kinds.LineStyle");
            var lines = Doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
            if (lines is not null)
                foreach (Category sub in lines.SubCategories)
                {
                    if (sub.Id.Value < 0) continue; // Revit's own line styles cannot be renamed
                    m.Elements.Add(new SnapshotElement { Id = sub.Id.Value.ToString(Inv), Kind = "LineStyle", Category = "Lines", Name = sub.Name });
                }
        }

        // ---------------- families ----------------

        private void ReadFamilies(ModelSnapshot m)
        {
            var usedTypes = new HashSet<long>();
            foreach (var e in new FilteredElementCollector(Doc).WhereElementIsNotElementType())
            {
                var t = e.GetTypeId();
                if (t != ElementId.InvalidElementId) usedTypes.Add(t.Value);
            }

            m.Collection("kinds.Family");
            var unused = m.Collection("unusedFamilies");
            foreach (var f in new FilteredElementCollector(Doc).OfClass(typeof(Family)).Cast<Family>())
            {
                var cat = f.FamilyCategory;
                var e = Element(f, "Family", cat?.Name, f.Name);
                e.Props["IsInPlace"] = f.IsInPlace ? "true" : "false";
                e.Props["FamilyName"] = f.Name;
                e.Props["IsEditable"] = f.IsEditable ? "true" : "false";
                m.Elements.Add(e);

                if (!f.IsEditable || cat is null || cat.CategoryType != CategoryType.Model && cat.CategoryType != CategoryType.Annotation) continue;
                if (cat.Id.Value == (long)BuiltInCategory.OST_ProfileFamilies) continue;
                if (!f.GetFamilySymbolIds().Any(id => usedTypes.Contains(id.Value)))
                    unused.Add(new SnapshotItem { Name = f.Name, Id = f.Id.Value.ToString(Inv) });
            }

            // System family types (walls, floors, pipes...) are named per type: they are checked as families too.
            foreach (var t in new FilteredElementCollector(Doc).WhereElementIsElementType().Cast<ElementType>())
            {
                if (t is FamilySymbol) continue;
                var cat = t.Category;
                if (cat is null || cat.CategoryType != CategoryType.Model) continue;
                var e = Element(t, "Family", cat.Name, t.Name);
                e.Props["IsInPlace"] = "false";
                e.Props["FamilyName"] = t.FamilyName;
                e.Props["TypeName"] = t.Name;
                e.Props["IsSystemFamily"] = "true";
                m.Elements.Add(e);
            }
        }

        // ---------------- model elements ----------------

        private void ReadElements(ModelSnapshot m, List<string> wanted)
        {
            m.Collection("kinds.FamilyInstance");
            m.Collection("kinds.StructuralElement");
            var worksets = Doc.IsWorkshared ? Doc.GetWorksetTable() : null;
            var typeCache = new Dictionary<long, Element?>();

            int skipped = 0;
            foreach (var el in new FilteredElementCollector(Doc).WhereElementIsNotElementType().WhereElementIsViewIndependent())
            {
                try { ReadElement(m, el, wanted, worksets, typeCache); }
                catch (Exception) { skipped++; }
            }
            if (skipped > 0) m.ReadNotes.Add($"{skipped} element(s) could not be read and were left out.");
        }

        private void ReadElement(ModelSnapshot m, Element el, List<string> wanted, WorksetTable? worksets, Dictionary<long, Element?> typeCache)
        {
            {
                var cat = el.Category;
                if (cat is null || cat.CategoryType != CategoryType.Model) return;
                if (SkippedCategories.Contains(cat.Id.Value) || cat.Name.StartsWith("<")) return;
                if (el is ElementType || el is View || el.GetTypeId() == ElementId.InvalidElementId) return;
                if (el is FamilyInstance fiSub && fiSub.SuperComponent is not null) return; // nested parts are checked through their parent

                var typeId = el.GetTypeId();
                if (!typeCache.TryGetValue(typeId.Value, out var type)) typeCache[typeId.Value] = type = Doc.GetElement(typeId);

                var e = Element(el, "FamilyInstance", cat.Name, el.Name);
                e.Props["TypeName"] = type?.Name ?? el.Name;
                if (type is ElementType et) e.Props["FamilyName"] = et.FamilyName;
                if (el is FamilyInstance fi) e.Props["IsInPlace"] = fi.Symbol?.Family?.IsInPlace == true ? "true" : "false";
                else e.Props["IsInPlace"] = "false";
                if (worksets is not null) e.Props["Workset"] = worksets.GetWorkset(el.WorksetId)?.Name ?? "";
                if (IsStructural(el, cat)) e.AlsoKinds = new List<string> { "StructuralElement" };
                var key = DuplicateKey(el, typeId, _duplicateMm);
                if (key is not null) e.Props["DuplicateKey"] = key;
                AddParameters(e, el, type, wanted);
                m.Elements.Add(e);
            }
        }

        private static bool IsStructural(Element el, Category cat)
        {
            if (StructuralCategories.Contains(cat.Id.Value)) return true;
            var p = el.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT) ?? el.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL);
            return p is not null && p.StorageType == StorageType.Integer && p.AsInteger() == 1;
        }

        /// <summary>Same type in the same place (to the duplicate tolerance): the key two duplicated elements share.</summary>
        private static string? DuplicateKey(Element el, ElementId typeId, double toleranceMm)
        {
            string R(double feet) => Math.Round(feet * 304.8 / toleranceMm).ToString(Inv);
            string P(XYZ p) => R(p.X) + "," + R(p.Y) + "," + R(p.Z);
            try
            {
                switch (el.Location)
                {
                    case LocationPoint lp:
                        return typeId.Value + "|" + P(lp.Point);
                    case LocationCurve lc:
                        var a = P(lc.Curve.GetEndPoint(0));
                        var b = P(lc.Curve.GetEndPoint(1));
                        return typeId.Value + "|" + (string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a);
                }
                var box = el.get_BoundingBox(null);
                return box is null ? null : typeId.Value + "|" + P(box.Min) + "|" + P(box.Max);
            }
            catch (Exception) { return null; }
        }

        private void ReadRooms(ModelSnapshot m, List<string> wanted)
        {
            m.Collection("kinds.Room");
            var roomWarnings = m.Collection("roomWarnings");
            foreach (var r in new FilteredElementCollector(Doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
            {
                var name = r.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? r.Name;
                var e = Element(r, "Room", "Rooms", name);
                e.Props["Number"] = r.Number;
                e.Props["Level"] = r.Level?.Name ?? "";
                e.Props["Area"] = UnitUtils.ConvertFromInternalUnits(r.Area, UnitTypeId.SquareMeters).ToString("0.00", Inv);
                AddParameters(e, r, null, wanted);
                m.Elements.Add(e);
                if (r.Location is null) roomWarnings.Add(new SnapshotItem { Name = $"Room {r.Number} {name} is not placed", Id = r.Id.Value.ToString(Inv) });
                else if (r.Area <= 0) roomWarnings.Add(new SnapshotItem { Name = $"Room {r.Number} {name} is not enclosed", Id = r.Id.Value.ToString(Inv) });
            }
        }

        // ---------------- worksets and links ----------------

        private void ReadWorksetsAndLinks(ModelSnapshot m)
        {
            m.Collection("kinds.Workset");
            if (Doc.IsWorkshared)
                foreach (var w in new FilteredWorksetCollector(Doc).OfKind(WorksetKind.UserWorkset))
                    m.Elements.Add(new SnapshotElement { Id = "workset:" + w.Id.IntegerValue.ToString(Inv), Kind = "Workset", Category = "Worksets", Name = w.Name });

            m.Collection("kinds.LinkInstance");
            var linked = m.Collection("linkedFiles");
            var worksets = Doc.IsWorkshared ? Doc.GetWorksetTable() : null;
            foreach (var link in new FilteredElementCollector(Doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                var type = Doc.GetElement(link.GetTypeId());
                var name = type?.Name ?? link.Name;
                linked.Add(new SnapshotItem { Name = name, Id = link.Id.Value.ToString(Inv) });
                var e = Element(link, "LinkInstance", "RVT Links", name);
                if (worksets is not null) e.Props["Workset"] = worksets.GetWorkset(link.WorksetId)?.Name ?? "";
                var positioning = Positioning(link);
                if (positioning is not null) e.Props["Positioning"] = positioning;
                m.Elements.Add(e);
            }
            foreach (var cad in new FilteredElementCollector(Doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
                if (cad.IsLinked)
                    linked.Add(new SnapshotItem { Name = Doc.GetElement(cad.GetTypeId())?.Name ?? cad.Name, Id = cad.Id.Value.ToString(Inv) });
        }

        /// <summary>
        /// "Shared Coordinates" when the link sits where both models' shared coordinates agree, otherwise "Not shared".
        /// Null when the link is not loaded (cannot tell).
        /// </summary>
        private string? Positioning(RevitLinkInstance link)
        {
            try
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc is null) return null;
                var host = Doc.ActiveProjectLocation.GetTotalTransform();
                var other = linkDoc.ActiveProjectLocation.GetTotalTransform();
                var actual = link.GetTotalTransform();
                return Same(host.Inverse.Multiply(other), actual) || Same(host.Multiply(other.Inverse), actual)
                    ? "Shared Coordinates" : "Not shared";
            }
            catch (Exception) { return null; }
        }

        private static bool Same(Transform a, Transform b) =>
            a.Origin.IsAlmostEqualTo(b.Origin, 0.01) && a.BasisX.IsAlmostEqualTo(b.BasisX, 1e-4) && a.BasisY.IsAlmostEqualTo(b.BasisY, 1e-4);

        // ---------------- lines, groups, imports ----------------

        private void ReadLinesGroupsImports(ModelSnapshot m)
        {
            var modelLines = m.Collection("modelLines");
            var detailInModel = m.Collection("detailLinesInModelViews");
            foreach (var c in new FilteredElementCollector(Doc).OfClass(typeof(CurveElement)).Cast<CurveElement>())
            {
                if (c.Category?.Id.Value != (long)BuiltInCategory.OST_Lines) continue;
                var id = c.Id.Value.ToString(Inv);
                var style = (c.LineStyle as GraphicsStyle)?.Name ?? "";
                if (c.CurveElementType == CurveElementType.ModelCurve)
                    modelLines.Add(new SnapshotItem { Name = $"Model line ({style})", Id = id });
                else if (c.CurveElementType == CurveElementType.DetailCurve && Doc.GetElement(c.OwnerViewId) is View v
                         && v.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.Elevation or ViewType.Section
                             or ViewType.ThreeD or ViewType.AreaPlan or ViewType.EngineeringPlan or ViewType.Detail)
                    detailInModel.Add(new SnapshotItem { Name = $"Detail line in {v.Name} ({style})", Id = id });
            }

            var groups = m.Collection("modelGroups");
            foreach (var g in new FilteredElementCollector(Doc).OfCategory(BuiltInCategory.OST_IOSModelGroups).WhereElementIsNotElementType())
                groups.Add(new SnapshotItem { Name = g.Name, Id = g.Id.Value.ToString(Inv) });

            var imported = m.Collection("importedCad");
            foreach (var cad in new FilteredElementCollector(Doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
                if (!cad.IsLinked)
                    imported.Add(new SnapshotItem { Name = Doc.GetElement(cad.GetTypeId())?.Name ?? cad.Name, Id = cad.Id.Value.ToString(Inv) });
        }

        private void ReadProjectInformation(ModelSnapshot m)
        {
            m.Collection("kinds.ProjectInformation");
            var info = Doc.ProjectInformation;
            if (info is null) return;
            var e = Element(info, "ProjectInformation", "Project Information", "Project Information");
            foreach (Parameter p in info.Parameters)
            {
                var name = p.Definition?.Name;
                if (string.IsNullOrEmpty(name) || e.Props.ContainsKey(name!)) continue;
                e.Props[name!] = Value(p);
            }
            m.Elements.Add(e);
            var revision = e.Props.FirstOrDefault(kv => kv.Key.IndexOf("Revision", StringComparison.OrdinalIgnoreCase) >= 0 && !string.IsNullOrEmpty(kv.Value));
            if (revision.Key is not null) m.Document["Revision"] = revision.Value;
        }

        /// <summary>
        /// Title blocks on sheets (splash screen and drawing sheets): one "TitleBlock" element each. Its fields are what the
        /// title block's labels can show: the title block's own parameters (instance and type), the sheet's and Project Information's.
        /// The sheet's revisions are added as a numbered revision table ("Revision Table REV 1", "... DATE 1"...).
        /// "Container" is "family | type | sheet number - sheet name", so rules can pick the splash screen.
        /// </summary>
        private void ReadTitleBlocks(ModelSnapshot m)
        {
            m.Collection("kinds.TitleBlock");
            var info = Doc.ProjectInformation;
            var blocks = new FilteredElementCollector(Doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType().OfType<FamilyInstance>();
            foreach (var tb in blocks)
            {
                var sheet = Doc.GetElement(tb.OwnerViewId) as ViewSheet;
                var type = Doc.GetElement(tb.GetTypeId()) as FamilySymbol;
                var family = type?.FamilyName ?? "";
                var e = Element(tb, "TitleBlock", "Title Blocks", family);
                e.Props["FamilyName"] = family;
                e.Props["TypeName"] = type?.Name ?? "";
                e.Props["SheetNumber"] = sheet?.SheetNumber ?? "";
                e.Props["SheetName"] = sheet?.Name ?? "";
                e.Props["Container"] = $"{family} | {type?.Name} | {sheet?.SheetNumber} - {sheet?.Name}";
                foreach (var source in new Element?[] { tb, type, sheet, info })
                {
                    if (source is null) continue;
                    foreach (Parameter p in source.Parameters)
                    {
                        var name = p.Definition?.Name;
                        if (string.IsNullOrEmpty(name) || e.Props.ContainsKey(name!)) continue;
                        try { e.Props[name!] = Value(p); } catch (Exception) { }
                    }
                }
                if (sheet is not null)
                {
                    int row = 0;
                    var revisions = sheet.GetAllRevisionIds().Select(id => Doc.GetElement(id)).OfType<Revision>().OrderBy(r => r.SequenceNumber);
                    foreach (var rev in revisions)
                    {
                        row++;
                        var n = row.ToString(Inv);
                        e.Props["Revision Table REV " + n] = sheet.GetRevisionNumberOnSheet(rev.Id) ?? rev.RevisionNumber ?? "";
                        e.Props["Revision Table DATE " + n] = rev.RevisionDate ?? "";
                        e.Props["Revision Table DESCRIPTION " + n] = rev.Description ?? "";
                        e.Props["Revision Table ISSUED BY " + n] = rev.IssuedBy ?? "";
                        e.Props["Revision Table ISSUED TO " + n] = rev.IssuedTo ?? "";
                    }
                }
                m.Elements.Add(e);
            }
        }

        private void ReadPurgeable(ModelSnapshot m)
        {
            var purgeable = m.Collection("purgeable");
            foreach (var id in Doc.GetUnusedElements(new HashSet<ElementId>()))
            {
                var e = Doc.GetElement(id);
                purgeable.Add(new SnapshotItem { Name = e is null ? id.Value.ToString(Inv) : $"{e.Category?.Name ?? e.GetType().Name}: {e.Name}", Id = id.Value.ToString(Inv) });
            }
        }

        // ---------------- helpers ----------------

        private static SnapshotElement Element(Element el, string kind, string? category, string? name) => new SnapshotElement
        {
            Id = el.Id.Value.ToString(Inv),
            Kind = kind,
            Category = category,
            Name = name,
        };

        /// <summary>Adds the parameters the rules ask for: instance first, then type. A parameter that does not exist is left out.</summary>
        private static void AddParameters(SnapshotElement e, Element el, Element? type, List<string> wanted)
        {
            foreach (var name in wanted)
            {
                if (e.Props.ContainsKey(name)) continue;
                var p = el.LookupParameter(name) ?? type?.LookupParameter(name);
                if (p is not null) e.Props[name] = Value(p);
            }
        }

        private static string Value(Parameter p)
        {
            if (!p.HasValue) return "";
            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString() ?? "";
                case StorageType.Integer:
                    if (p.Definition?.GetDataType() == SpecTypeId.Boolean.YesNo) return p.AsInteger() == 1 ? "true" : "false";
                    return p.AsValueString() ?? p.AsInteger().ToString(Inv);
                case StorageType.Double: return p.AsValueString() ?? p.AsDouble().ToString(Inv);
                case StorageType.ElementId: return p.AsValueString() ?? "";
                default: return "";
            }
        }
    }
}
