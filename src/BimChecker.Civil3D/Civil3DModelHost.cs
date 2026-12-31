using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Aec.PropertyData.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
using AcDocument = Autodesk.AutoCAD.ApplicationServices.Document;
using AcEntity = Autodesk.AutoCAD.DatabaseServices.Entity;
using CivilEntity = Autodesk.Civil.DatabaseServices.Entity;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Reads a Civil 3D drawing into a <see cref="ModelSnapshot"/>, including the pipe network geometry checks. Read-only.
    /// Ids are AutoCAD handles (hex).
    /// </summary>
    public sealed class Civil3DModelHost : IModelHost, IReferenceCollector, IDrawingReader, ISharedReader
    {
        private readonly AcDocument _doc;
        /// <summary>A drawing read from its file without opening it (drawing check); null: the open drawing.</summary>
        private readonly Database? _side;
        private Database Db => _side ?? _doc.Database;
        /// <summary>The empty layers AutoCAD says it could purge; null when that was not asked (see CountLayerUse).</summary>
        private HashSet<ObjectId>? _purgeableLayers;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

#if C3D2024
        private const string Version = "2024";
#elif C3D2025
        private const string Version = "2025";
#else
        private const string Version = "2026";
#endif

        public Civil3DModelHost(AcDocument doc) { _doc = doc; }

        /// <summary>For the drawing check: only the layer and title block readers below may be used on it.</summary>
        internal Civil3DModelHost(Database side, bool inMemory) { _side = side; _inMemory = inMemory; _doc = null!; }
        /// <summary>The drawing was read from its file into memory and is not open on screen: updating its fields changes nothing for anybody.</summary>
        private readonly bool _inMemory;

        /// <summary>Reads a DWG for the drawing check without opening it on screen.</summary>
        public BimChecker.Core.Drawings.DrawingFile ReadDwg(string path) => Civil3DDrawings.Read(path);

        public string ProductName => "Civil 3D " + Version;
        public string Platform => "civil3D";
        public string ModelName => Path.GetFileName(_doc.Name);
        public string ModelPath => File.Exists(_doc.Name) ? _doc.Name : "";

        /// <summary>Civil 3D object kinds checked by the object naming rules ("Civil3DObject").</summary>
        private static readonly HashSet<string> NamedCivilKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Surface", "Alignment", "Profile", "ProfileView", "Assembly", "Corridor", "PipeNetwork", "PressureNetwork", "FeatureLine",
            "SampleLineGroup", "Site", "Parcel",
        };

#if ENGINE
        /// <summary>The Core Console draws nothing: no pictures there.</summary>
        public IDictionary<string, byte[]> Snapshots(IList<string> elementIds, Action<string> progress) => new Dictionary<string, byte[]>();
#else
        public IDictionary<string, byte[]> Snapshots(IList<string> elementIds, Action<string> progress) =>
            Civil3DSnapshots.Make(_doc, elementIds, progress);
#endif

        private bool _collecting;

        /// <summary>The pipe geometry checks are only read for the graphical check: they are the longest part.</summary>
        public bool GeometryNeeded { get; set; } = true;

        /// <summary>True: the read also lists the objects of model space, for comparing the NWC and IFC exports (the folder check).</summary>
        public bool ListObjects { get; set; }

        private bool _keepRead;
        private ModelSnapshot? _kept;
        /// <summary>True while several checks run one after the other: the drawing is read once and shared.</summary>
        public bool KeepRead
        {
            get => _keepRead;
            set { _keepRead = value; _kept = null; }
        }

        /// <summary>"Collect reference model": the drawing's geometry, with the property set values of the parts. Read-only.</summary>
        public BimChecker.Core.Reference.ReferenceModel CollectReference(Action<string> progress)
        {
            using var work = StepTrace.Work($"{ProductName} | collect reference model | {ModelName}");
            ModelSnapshot? snapshot = null;
            _collecting = true;
            try { snapshot = ReadModel(new List<string>(), new Dictionary<string, double>(), progress); }
            catch (System.OperationCanceledException) { throw; } // Stop pressed in a folder run
            catch (System.Exception ex) { AddinSettings.Log("Collect reference, model read: " + ex); }
            finally { _collecting = false; }
            var m = Civil3DReference.Collect(_doc, snapshot, ProductName, progress);
            if (snapshot is not null) foreach (var note in snapshot.ReadNotes) m.Notes.Add(note);
            return m;
        }

        private void CheckFalseGeometry(ReadContext ctx)
        {
            var parts = Civil3DReference.CollectParts(Db, ctx.Tr, ctx.Model);
            foreach (var note in parts.Notes) ctx.Model.ReadNotes.Add(note);
            BimChecker.Core.Reference.FalseGeometry.Run(parts, ctx.Model, ctx.Tolerances, ctx.UnitsPerMm);
            // The drawing against model check of the folder window needs the parts and the channel alignments with their profiles.
            Civil3DReference.AddAlignments(parts, Db, ctx.Tr);
            ctx.Model.Reference = parts;
        }

        public ModelSnapshot ReadModel(ICollection<string> parameterNames, IDictionary<string, double> tolerances, Action<string> progress)
        {
            if (_kept is not null) return _kept;
            using var work = StepTrace.Work($"{ProductName} | read | {ModelName}");
            var read = ReadDrawing(tolerances, progress);
            if (_keepRead) _kept = read;
            return read;
        }

        private ModelSnapshot ReadDrawing(IDictionary<string, double> tolerances, Action<string> progress)
        {
            var m = new ModelSnapshot
            {
                Platform = "civil3D",
                FileName = Path.GetFileNameWithoutExtension(_doc.Name),
                FilePath = ModelPath.Length > 0 ? ModelPath : null,
                ReadBy = ProductName,
                ReadAt = DateTime.Now,
            };
            var civil = CivilDocument.GetCivilDocument(Db);
            using var tr = Db.TransactionManager.StartOpenCloseTransaction();
            var ctx = new ReadContext(m, tr, tolerances);

            Step(m, "drawing settings", () => ReadDocument(m, civil), progress);
            Step(m, "layers and layouts", () => ReadLayersAndLayouts(m, tr), progress);
            Step(m, "drawing properties", () => ReadDrawingProperties(m), progress);
            Step(m, "title blocks on layouts", () => ReadTitleBlocks(m, tr), progress);
            Step(m, "surfaces, alignments and corridors", () => ReadCivilObjects(ctx, civil), progress);
            Step(m, "pipe networks", () => ReadGravityNetworks(ctx, civil), progress);
            Step(m, "pressure networks", () => ReadPressureNetworks(ctx, civil), progress);
            Step(m, "model space linework and blocks", () => ReadModelSpace(ctx), progress);
            if (GeometryNeeded && !_collecting) Step(m, "pipe network geometry", () => Civil3DGeometry.Check(ctx), progress);
            if (ListObjects) Step(m, "objects for the export check", () => Civil3DExportObjects.Read(Db, tr, m, 0.001 / ctx.UnitsPerMm), progress);
            Step(m, "property sets", () => ReadPropertySets(ctx), progress);
            // After the property sets: a part's system is also judged by its Uniclass code.
            if (GeometryNeeded && !_collecting) Step(m, "false geometry", () => CheckFalseGeometry(ctx), progress);

            var has3D = m.Elements.Any(e => e.Kind is "Surface" or "Corridor" or "Pipe" or "Structure" or "PressurePipe" or "FeatureLine")
                        || ctx.Solids > 0;
            m.Document["ModelKind"] = has3D ? "3D" : "2D";
            tr.Commit();
            return m;
        }

        private static void Step(ModelSnapshot m, string what, Action read, Action<string> progress)
        {
            progress("Reading " + what + "...");
            // Civil 3D closed by itself at this step on this file before: it is left out, and the result says so.
            if (StepTrace.LeftOut("reading " + what) is { } when) { m.ReadNotes.Add(StepTrace.LeftOutNote("reading " + what, when)); return; }
            StepTrace.Step("reading " + what);
            try { read(); }
            catch (System.Exception ex)
            {
                m.ReadNotes.Add($"Could not read {what}: {ex.Message}");
                AddinSettings.Log($"Civil 3D read {what}: {ex}");
            }
        }

        internal static string Id(ObjectId id) => id.Handle.Value.ToString("X");

        // ---------------- drawing ----------------

        private void ReadDocument(ModelSnapshot m, CivilDocument civil)
        {
            var d = m.Document;
            d["FileName"] = m.FileName;
            d["SoftwareVersion"] = Version;
#if ENGINE
            d["AutoCADVersion"] = Autodesk.AutoCAD.ApplicationServices.Core.Application.Version.ToString();
#else
            d["AutoCADVersion"] = Autodesk.AutoCAD.ApplicationServices.Application.Version.ToString();
#endif
            if (File.Exists(_doc.Name)) d["FileSizeMb"] = (new FileInfo(_doc.Name).Length / 1048576.0).ToString("0.0", Inv);
            else m.ReadNotes.Add("File size: the drawing has not been saved to this computer's disk.");

            var zone = civil.Settings.DrawingSettings.UnitZoneSettings;
            d["LengthUnit"] = zone.DrawingUnits.ToString();
            d["CoordinateSystem"] = zone.CoordinateSystemCode ?? "";
            if (!string.IsNullOrEmpty(zone.CoordinateSystemCode))
            {
                // The definition behind the code (Drawing Settings > Units and Zone), so the check can compare
                // datum, projection, zone and units with the BEP instead of matching the code text.
                try
                {
                    var cs = Autodesk.Civil.Settings.SettingsUnitZone.GetCoordinateSystemByCode(zone.CoordinateSystemCode);
                    d["CoordinateSystemDescription"] = cs.Description ?? "";
                    d["CoordinateSystemDatum"] = cs.Datum ?? "";
                    d["CoordinateSystemProjection"] = cs.Projection ?? "";
                    d["CoordinateSystemUnit"] = cs.Unit.ToString();
                }
                catch (Exception ex) { m.ReadNotes.Add("Coordinate system definition: " + ex.Message); }
            }
            d["Insunits"] = Db.Insunits.ToString();
        }

        internal void ReadLayersAndLayouts(ModelSnapshot m, Transaction tr)
        {
            var db = Db;
            m.Collection("kinds.Layer");
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in layers)
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (l.IsDependent) continue; // xref layers belong to the other drawing
                var e = new SnapshotElement { Id = Id(id), Kind = "Layer", Category = "Layers", Name = l.Name };
                e.Props["IsFrozen"] = l.IsFrozen ? "true" : "false";
                e.Props["IsOff"] = l.IsOff ? "true" : "false";
                e.Props["Color"] = l.Color.ColorNameForDisplay;
                m.Elements.Add(e);
            }
            if (_side is null) CountLayerUse(m, tr); // the drawing check counts what is on the drawing itself (Civil3DDrawings)
            var layouts = m.Collection("layouts");
            var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in dict)
            {
                var lay = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                if (lay.ModelType) continue;
                layouts.Add(new SnapshotItem { Name = lay.LayoutName, Id = Id(entry.Value) });
            }
        }

        /// <summary>
        /// For each layer: how many objects sit on it (model space, layouts and block definitions) and whether
        /// AutoCAD could purge it (nothing uses it, styles included). Lets a "layer not allowed" finding say
        /// "purge it" or "move its N objects". Read-only: Purge only filters the list, it deletes nothing.
        /// </summary>
        private void CountLayerUse(ModelSnapshot m, Transaction tr)
        {
            _purgeableLayers = null;
            const string count = "counting the objects on each layer";
            if (StepTrace.LeftOut(count) is { } left)
            {
                m.ReadNotes.Add(StepTrace.LeftOutNote(count, left) + " For this file the checker cannot say how many objects are on a layer or which layers can be purged.");
                return;
            }
            try
            {
                StepTrace.Step(count);
                var counts = new Dictionary<ObjectId, int>();
                var types = new Dictionary<ObjectId, Dictionary<string, int>>();
                var holders = new Dictionary<ObjectId, string>();
                var bt = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    if (btr.IsFromExternalReference || btr.IsDependent) continue;
                    foreach (ObjectId id in btr)
                    {
                        if (tr.GetObject(id, OpenMode.ForRead, false, true) is not AcEntity ent) continue;
                        counts[ent.LayerId] = counts.TryGetValue(ent.LayerId, out var n) ? n + 1 : 1;
                        if (!types.TryGetValue(ent.LayerId, out var t)) types[ent.LayerId] = t = new Dictionary<string, int>();
                        var tn = ent.GetType().Name;
                        t[tn] = t.TryGetValue(tn, out var tc) ? tc + 1 : 1;
                        // Attributes of an inserted block belong to the insert, not to the space: they hold their layer too.
                        if (ent is BlockReference br && br.AttributeCollection.Count > 0)
                            foreach (ObjectId aid in br.AttributeCollection)
                                if (tr.GetObject(aid, OpenMode.ForRead, false, true) is AttributeReference a && !holders.ContainsKey(a.LayerId))
                                    holders[a.LayerId] = $"the attribute {a.Tag} of block '{BlockName(br, tr)}'";
                    }
                }
                // Only the empty layers of this drawing are asked. Layer 0, Defpoints, xref layers and layers with objects
                // on them can never be purged, so they are not handed to AutoCAD at all.
                var layers = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForRead);
                var empty = new Dictionary<ObjectId, string>();
                foreach (ObjectId id in layers)
                {
                    if (id.IsErased || counts.ContainsKey(id)) continue;
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (l.IsDependent || l.Name == "0" || l.Name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)) continue;
                    empty[id] = l.Name;
                }
                const string ask = "asking which layers can be purged";
                HashSet<ObjectId>? purgeable = null;
                if (empty.Count == 0) purgeable = new HashSet<ObjectId>();
                else if (StepTrace.LeftOut(ask) is { } when) m.ReadNotes.Add(StepTrace.LeftOutNote(ask, when) + " For this file the checker cannot say which empty layers can be purged.");
                else
                {
                    StepTrace.Step(ask);
                    AddinSettings.Log($"  {empty.Count} empty layers are asked; layer 0, Defpoints, xref layers and the {counts.Count} layers with objects are not");
                    var list = new ObjectIdCollection();
                    foreach (var id in empty.Keys) list.Add(id);
                    Db.Purge(list);
                    purgeable = new HashSet<ObjectId>(list.Cast<ObjectId>());
                }
                _purgeableLayers = purgeable;
                var kept = new Dictionary<ObjectId, string>();
                if (purgeable is not null)
                    foreach (var kv in empty) if (!purgeable.Contains(kv.Key)) kept[kv.Key] = kv.Value;
                const string hold = "finding what holds the empty layers";
                if (kept.Count > 0)
                {
                    if (StepTrace.LeftOut(hold) is { } before) m.ReadNotes.Add(StepTrace.LeftOutNote(hold, before));
                    else
                    {
                        StepTrace.Step(hold);
                        holders = Civil3DLayerHolders.Find(Db, tr, kept, holders);
                    }
                }
                foreach (ObjectId id in layers)
                {
                    var e = m.Elements.FirstOrDefault(x => x.Kind == "Layer" && x.Id == Id(id));
                    if (e is null) continue;
                    e.Props["ObjectCount"] = (counts.TryGetValue(id, out var n) ? n : 0).ToString(Inv);
                    if (purgeable is not null) e.Props["CanPurge"] = purgeable.Contains(id) ? "true" : "false";
                    if (kept.ContainsKey(id) && holders.TryGetValue(id, out var by)) e.Props["HeldBy"] = by;
                    if (types.TryGetValue(id, out var t)) e.Props["ObjectTypes"] = string.Join(";", t.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key + ":" + kv.Value.ToString(Inv)));
                }
            }
            catch (System.Exception ex) { m.ReadNotes.Add("Layer use: " + ex.Message); }
            ReadPurgeable(m, tr);
        }

        /// <summary>
        /// What AutoCAD's PURGE would remove: unused blocks, layers, linetypes, text styles and dimension styles
        /// ("purgeable" collection). Read-only: Database.Purge only filters the list it is given.
        /// </summary>
        private void ReadPurgeable(ModelSnapshot m, Transaction tr)
        {
            var list = m.Collection("purgeable");
            void Table(ObjectId tableId, string what)
            {
                string step = "asking which " + what.ToLowerInvariant() + "s can be purged";
                try
                {
                    // The layers were asked once already, when their objects were counted: the answer is used again.
                    if (what == "Layer")
                    {
                        foreach (var id in _purgeableLayers ?? new HashSet<ObjectId>())
                        {
                            var rec = (SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead);
                            list.Add(new SnapshotItem { Id = Id(id), Category = what, ElementName = rec.Name, Name = $"{what} '{rec.Name}' is not used.", Suggested = "Purge" });
                        }
                        return;
                    }
                    if (StepTrace.LeftOut(step) is { } when) { m.ReadNotes.Add(StepTrace.LeftOutNote(step, when)); return; }
                    StepTrace.Step(step);
                    var table = (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead);
                    var ids = new ObjectIdCollection();
                    foreach (ObjectId id in table)
                    {
                        var rec = (SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        if (rec.IsDependent) continue;
                        if (rec is BlockTableRecord b && (b.IsLayout || b.IsFromExternalReference || b.IsAnonymous)) continue;
                        ids.Add(id);
                    }
                    Db.Purge(ids);
                    foreach (ObjectId id in ids)
                    {
                        var rec = (SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        list.Add(new SnapshotItem { Id = Id(id), Category = what, ElementName = rec.Name, Name = $"{what} '{rec.Name}' is not used.", Suggested = "Purge" });
                    }
                }
                catch (System.Exception ex) { m.ReadNotes.Add($"Purgeable {what.ToLowerInvariant()}s: " + ex.Message); }
            }
            Table(Db.BlockTableId, "Block");
            Table(Db.LayerTableId, "Layer");
            Table(Db.LinetypeTableId, "Linetype");
            Table(Db.TextStyleTableId, "Text style");
            Table(Db.DimStyleTableId, "Dimension style");
        }

        /// <summary>
        /// Blocks with attributes on paper space layouts (splash screen, title blocks): one "TitleBlock" element each,
        /// with every attribute as a field (tag → text). "Container" is the layout name, so rules can pick the splash screen layout.
        /// Also records the layout open now (CurrentLayout).
        /// </summary>
        internal void ReadTitleBlocks(ModelSnapshot m, Transaction tr)
        {
            m.Collection("kinds.TitleBlock");
            try { if (_side is null) m.Document["CurrentLayout"] = LayoutManager.Current.CurrentLayout; }
            catch (System.Exception ex) { m.ReadNotes.Add("Current layout: " + ex.Message); }

            var path = string.IsNullOrEmpty(m.FilePath) ? Db.Filename : m.FilePath!;
            var dict = (DBDictionary)tr.GetObject(Db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in dict)
            {
                var lay = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                if (lay.ModelType) continue;
                var space = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead);
                var texts = new List<TextItem>();
                var onLayout = new List<(SnapshotElement E, double Area)>();
                var inner = new List<BlockReference>();
                foreach (ObjectId id in space)
                {
                    if (!id.ObjectClass.IsDerivedFrom(Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference))))
                    {
                        if (TextOf(tr.GetObject(id, OpenMode.ForRead), Matrix3d.Identity) is { } loose) texts.Add(loose);
                        continue;
                    }
                    var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    if (!br.Visible || LayerHidden(br.LayerId, tr, frozenOnly: true)) continue;
                    inner.Add(br);
                    if (br.AttributeCollection.Count == 0) continue;
                    // Plain texts drawn inside the block (labels and fixed values such as "C3D VERSION" "2024").
                    try
                    {
                        var def = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        foreach (ObjectId tid in def)
                            if (TextOf(tr.GetObject(tid, OpenMode.ForRead), br.BlockTransform) is { } drawn) texts.Add(drawn);
                    }
                    catch (System.Exception) { }
                    var e = TitleBlockElement(br, lay.LayoutName, path, tr, out var area);
                    m.Elements.Add(e);
                    onLayout.Add((e, area));
                }
                // A bound drawing can hold its title block inside another block. Looked for only when none is placed on the layout itself.
                // Drawings only: a title block is never part of a model check.
                if (_side is not null && !onLayout.Any(x => TitleBlockPick.IsTitleBlock(x.E)) && lay.LayoutName.IndexOf("SPLASH", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    try
                    {
                        foreach (var br in TitleBlocksInside(inner, tr))
                        {
                            var e = TitleBlockElement(br, lay.LayoutName, path, tr, out _);
                            m.Elements.Add(e);
                            AddinSettings.Log($"  title block of {lay.LayoutName} found inside another block: {e.Name}");
                        }
                    }
                    catch (System.Exception ex) { AddinSettings.Log($"  title blocks inside other blocks, {lay.LayoutName}: {ex.Message}"); }
                }
                // Values written as plain text, not attributes, go on the layout's largest block (the splash screen
                // or title block itself), unless an attribute of the same name is already there.
                // The drawing check takes real attribute values only.
                if (_side is not null || onLayout.Count == 0 || texts.Count == 0) continue;
                var main = onLayout.OrderByDescending(x => x.Area).First().E;
                foreach (var kv in LooseText.Fields(texts, main.Props.Keys.ToList()))
                    if (!main.Props.ContainsKey(kv.Key)) main.Props[kv.Key] = kv.Value;
            }
        }

        /// <summary>One inserted block with attributes as a "TitleBlock" element.</summary>
        private SnapshotElement TitleBlockElement(BlockReference br, string layout, string path, Transaction tr, out double area)
        {
            var name = BlockName(br, tr);
            var e = new SnapshotElement { Id = Id(br.ObjectId), Kind = "TitleBlock", Category = "Title Blocks", Name = name };
            e.Props["Container"] = layout;
            e.Props["Layout"] = layout;
            e.Props["BlockName"] = name;
            Extents3d? outer = null;
            try { outer = br.GeometricExtents; } catch (System.Exception) { }
            foreach (ObjectId aid in br.AttributeCollection)
            {
                if (tr.GetObject(aid, OpenMode.ForRead) is not AttributeReference a || string.IsNullOrEmpty(a.Tag)) continue;
                // Not seen on the sheet, so not part of it: the template keeps a hidden revision row with "XX" in it.
                if (a.Invisible || !a.Visible || LayerHidden(a.LayerId, tr, frozenOnly: false)) continue;
                var text = a.IsMTextAttribute ? a.MTextAttribute.Text : a.TextString;
                bool field = false;
                try { field = a.HasFields; } catch (System.Exception) { }
                if (field)
                {
                    var now = Civil3DFields.Text(a, text ?? "", layout, path, Db, _inMemory, tr);
                    if (!now.Sure)
                    {
                        e.Unsure ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        e.Unsure[a.Tag] = "it is a field, and the text saved in the file may be older than what the open drawing shows";
                    }
                    else if (!string.Equals(now.Text.Trim(), (text ?? "").Trim(), StringComparison.Ordinal))
                        AddinSettings.Log($"  {layout}, {a.Tag}: the file holds the old field text '{text}'; read as '{now.Text}'");
                    text = now.Text;
                }
                // Multi-line attributes keep their line breaks (title lines are checked for length).
                e.Props[a.Tag] = (text ?? "").Replace("\r", "").Trim();
                if (outer is { } o && Box(a, o) is { } box)
                {
                    e.FieldBoxes ??= new Dictionary<string, FieldBox>(StringComparer.OrdinalIgnoreCase);
                    e.FieldBoxes[a.Tag] = box;
                }
            }
            area = outer is { } ob ? (ob.MaxPoint.X - ob.MinPoint.X) * (ob.MaxPoint.Y - ob.MinPoint.Y) : 0;
            return e;
        }

        /// <summary>
        /// The visible blocks with a drawing number attribute inside the given blocks, at any depth. Each block definition is
        /// looked at once; attached drawings (xrefs) are left out.
        /// </summary>
        private static List<BlockReference> TitleBlocksInside(IEnumerable<BlockReference> placed, Transaction tr)
        {
            var found = new List<BlockReference>();
            var done = new HashSet<ObjectId>();
            var todo = new Queue<ObjectId>(placed.Select(b => b.BlockTableRecord));
            var references = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
            while (todo.Count > 0)
            {
                var at = todo.Dequeue();
                if (!done.Add(at)) continue;
                var def = (BlockTableRecord)tr.GetObject(at, OpenMode.ForRead);
                if (def.IsFromExternalReference) continue;
                foreach (ObjectId id in def)
                {
                    if (!id.ObjectClass.IsDerivedFrom(references)) continue;
                    var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    if (!br.Visible || LayerHidden(br.LayerId, tr, frozenOnly: true)) continue;
                    var tags = new List<string>();
                    foreach (ObjectId aid in br.AttributeCollection) if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a) tags.Add(a.Tag ?? "");
                    if (TitleBlockPick.HasNumber(tags)) found.Add(br); else todo.Enqueue(br.BlockTableRecord);
                }
            }
            return found;
        }

        /// <summary>The layer is frozen, or (unless <paramref name="frozenOnly"/>) switched off. An insert on a layer that is only off still shows its parts on other layers.</summary>
        private static bool LayerHidden(ObjectId layer, Transaction tr, bool frozenOnly) =>
            tr.GetObject(layer, OpenMode.ForRead) is LayerTableRecord l && (l.IsFrozen || (!frozenOnly && l.IsOff));

        /// <summary>A plain text or MText (not an attribute definition) as a <see cref="TextItem"/>, moved by <paramref name="to"/>.</summary>
        private static TextItem? TextOf(Autodesk.AutoCAD.DatabaseServices.DBObject obj, Matrix3d to)
        {
            try
            {
                switch (obj)
                {
                    case AttributeDefinition:
                        return null;
                    case DBText t when !string.IsNullOrWhiteSpace(t.TextString):
                        var p = t.Position.TransformBy(to);
                        return new TextItem(t.TextString, p.X, p.Y, t.Height * Scale(to));
                    case MText mt when !string.IsNullOrWhiteSpace(mt.Text):
                        var q = mt.Location.TransformBy(to);
                        return new TextItem(mt.Text.Replace("\r", "").Replace('\n', ' '), q.X, q.Y, mt.TextHeight * Scale(to));
                }
            }
            catch (System.Exception) { }
            return null;
        }

        private static double Scale(Matrix3d m) => new Vector3d(1, 0, 0).TransformBy(m).Length;

        /// <summary>
        /// Where an attribute sits on its block, as fractions of the block's extents from the top-left corner.
        /// An empty attribute has no extents: its insertion point gets a small box.
        /// </summary>
        private static FieldBox? Box(AttributeReference a, Extents3d block)
        {
            double w = block.MaxPoint.X - block.MinPoint.X, h = block.MaxPoint.Y - block.MinPoint.Y;
            if (w <= 0 || h <= 0) return null;
            double x0, y0, x1, y1;
            try
            {
                var ex = a.GeometricExtents;
                (x0, y0, x1, y1) = (ex.MinPoint.X, ex.MinPoint.Y, ex.MaxPoint.X, ex.MaxPoint.Y);
            }
            catch (System.Exception)
            {
                var p = a.Position;
                var size = Math.Max(a.Height, h * 0.01);
                (x0, y0, x1, y1) = (p.X, p.Y, p.X + size * 6, p.Y + size);
            }
            return new FieldBox
            {
                X = Math.Round((x0 - block.MinPoint.X) / w, 4),
                Y = Math.Round((block.MaxPoint.Y - y1) / h, 4),
                W = Math.Round((x1 - x0) / w, 4),
                H = Math.Round((y1 - y0) / h, 4),
            };
        }

        internal static string BlockName(BlockReference br, Transaction tr)
        {
            try
            {
                var btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                return ((BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead)).Name;
            }
            catch (System.Exception) { return br.Name; }
        }

        private void ReadDrawingProperties(ModelSnapshot m)
        {
            m.Collection("kinds.DrawingProperties");
            var info = Db.SummaryInfo;
            var e = new SnapshotElement { Id = "drawing-properties", Kind = "DrawingProperties", Category = "Drawing Properties", Name = "Drawing Properties" };
            e.Props["Title"] = info.Title;
            e.Props["Subject"] = info.Subject;
            e.Props["Author"] = info.Author;
            e.Props["Keywords"] = info.Keywords;
            e.Props["Comments"] = info.Comments;
            e.Props["RevisionNumber"] = info.RevisionNumber;
            var custom = info.CustomProperties;
            while (custom.MoveNext())
            {
                var key = custom.Key?.ToString();
                if (!string.IsNullOrEmpty(key)) e.Props[key!] = custom.Value?.ToString() ?? "";
            }
            m.Elements.Add(e);
            var revision = e.Props.FirstOrDefault(kv => kv.Key.IndexOf("Revision", StringComparison.OrdinalIgnoreCase) >= 0 && !string.IsNullOrEmpty(kv.Value));
            if (revision.Key is not null) m.Document["Revision"] = revision.Value;
        }

        // ---------------- civil objects ----------------

        internal sealed class ReadContext
        {
            public ReadContext(ModelSnapshot model, Transaction tr, IDictionary<string, double> tolerances)
            {
                Model = model; Tr = tr; Tolerances = tolerances;
            }
            public ModelSnapshot Model { get; }
            public Transaction Tr { get; }
            public IDictionary<string, double> Tolerances { get; }
            public List<Pipe> Pipes { get; } = new List<Pipe>();
            public List<Structure> Structures { get; } = new List<Structure>();
            public Dictionary<string, SnapshotElement> ById { get; } = new Dictionary<string, SnapshotElement>(StringComparer.OrdinalIgnoreCase);
            public HashSet<ObjectId> Seen { get; } = new HashSet<ObjectId>();
            public int Solids { get; set; }
            public double Mm(string key, double fallback) => Tolerances.TryGetValue(key, out var v) && v > 0 ? v : fallback;
            /// <summary>Drawing units per millimetre (metric drawings in metres: 0.001).</summary>
            public double UnitsPerMm { get; set; } = 0.001;

            public SnapshotElement Add(ObjectId id, string kind, string? category, string? name, string? layer)
            {
                Seen.Add(id);
                var e = new SnapshotElement { Id = Id(id), Kind = kind, Category = category, Name = name };
                if (layer is not null) e.Props["Layer"] = layer;
                if (NamedCivilKinds.Contains(kind)) e.AlsoKinds = new List<string> { "Civil3DObject" };
                Model.Elements.Add(e);
                ById[e.Id] = e;
                return e;
            }
        }

        private void ReadCivilObjects(ReadContext ctx, CivilDocument civil)
        {
            var m = ctx.Model;
            foreach (var k in new[] { "Surface", "Alignment", "Profile", "ProfileView", "Assembly", "Subassembly", "Corridor", "Civil3DObject", "FeatureLine" })
                m.Collection("kinds." + k);
            var tr = ctx.Tr;
            ctx.UnitsPerMm = civil.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString().StartsWith("Feet", StringComparison.OrdinalIgnoreCase)
                ? 1 / 304.8 : 0.001;

            foreach (ObjectId id in civil.GetSurfaceIds())
                if (tr.GetObject(id, OpenMode.ForRead) is CivilEntity s)
                    Style(ctx.Add(id, "Surface", s.GetType().Name, s.Name, s.Layer), s);

            var alignmentIds = new List<ObjectId>();
            foreach (ObjectId id in civil.GetAlignmentIds()) alignmentIds.Add(id);
            foreach (ObjectId siteId in civil.GetSiteIds())
                if (tr.GetObject(siteId, OpenMode.ForRead) is Site site)
                {
                    ctx.Add(siteId, "Site", "Site", site.Name, null);
                    foreach (ObjectId id in site.GetAlignmentIds()) if (!alignmentIds.Contains(id)) alignmentIds.Add(id);
                }
            foreach (var id in alignmentIds)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not Alignment a) continue;
                Style(ctx.Add(id, "Alignment", "Alignment", a.Name, a.Layer), a);
                foreach (ObjectId pid in a.GetProfileIds())
                    if (tr.GetObject(pid, OpenMode.ForRead) is Profile p)
                    {
                        var e = On(ctx.Add(pid, "Profile", "Profile", p.Name, p.Layer), a);
                        e.Props["ProfileType"] = SafeName(() => p.ProfileType.ToString());
                        Style(e, p);
                    }
                foreach (ObjectId vid in a.GetProfileViewIds())
                    if (tr.GetObject(vid, OpenMode.ForRead) is ProfileView v)
                        Style(On(ctx.Add(vid, "ProfileView", "Profile View", v.Name, v.Layer), a), v);
            }

            foreach (ObjectId id in civil.AssemblyCollection)
                if (tr.GetObject(id, OpenMode.ForRead) is Assembly a) ctx.Add(id, "Assembly", "Assembly", a.Name, a.Layer);
            foreach (ObjectId id in civil.SubassemblyCollection)
                if (tr.GetObject(id, OpenMode.ForRead) is Subassembly s) ctx.Add(id, "Subassembly", "Subassembly", s.Name, s.Layer);
            foreach (ObjectId id in civil.CorridorCollection)
                if (tr.GetObject(id, OpenMode.ForRead) is Corridor c) Style(ctx.Add(id, "Corridor", "Corridor", c.Name, c.Layer), c);
        }

        /// <summary>Which alignment a profile or profile view belongs to: its suggested name follows that alignment.</summary>
        private static SnapshotElement On(SnapshotElement e, Alignment a)
        {
            e.Props["AlignmentName"] = a.Name;
            e.Props["AlignmentId"] = Id(a.ObjectId);
            return e;
        }

        private static void Style(SnapshotElement e, CivilEntity c)
        {
            try { e.Props["Style"] = c.StyleName; } catch (System.Exception) { }
            try { e.Props["Description"] = c.Description; } catch (System.Exception) { }
        }

        private static void ReadGravityNetworks(ReadContext ctx, CivilDocument civil)
        {
            var m = ctx.Model;
            foreach (var k in new[] { "PipeNetwork", "Pipe", "Structure", "NetworkPart" }) m.Collection("kinds." + k);
            var tr = ctx.Tr;
            var dupMm = ctx.Mm("duplicateMm", 10);
            foreach (ObjectId nid in civil.GetPipeNetworkIds())
            {
                if (tr.GetObject(nid, OpenMode.ForRead) is not Network net) continue;
                var ne = ctx.Add(nid, "PipeNetwork", "Pipe Network", net.Name, null);
                ne.Props["ReferenceSurface"] = SafeName(() => net.ReferenceSurfaceName);
                ne.Props["PartsList"] = SafeName(() => net.PartsListName);

                foreach (ObjectId pid in net.GetPipeIds())
                {
                    if (tr.GetObject(pid, OpenMode.ForRead) is not Pipe p) continue;
                    ctx.Pipes.Add(p);
                    var e = ctx.Add(pid, "Pipe", "Pipe", p.Name, p.Layer);
                    Part(e, p, net.Name);
                    int open = 0;
                    var where = new List<string>();
                    if (p.StartStructureId.IsNull) { open++; where.Add("start"); }
                    if (p.EndStructureId.IsNull) { open++; where.Add("end"); }
                    e.Props["OpenEnds"] = open.ToString(Inv);
                    if (open > 0) e.Props["OpenEndDetail"] = "No structure at the " + string.Join(" and ", where) + ".";
                    e.Props["InnerDiameter"] = p.InnerDiameterOrWidth.ToString("0.###", Inv);
                    e.Props["Slope"] = (p.Slope * 100).ToString("0.###", Inv);
                    e.AlsoKinds = new List<string> { "NetworkPart" };
                    var a = Key(p.StartPoint, dupMm * ctx.UnitsPerMm);
                    var b = Key(p.EndPoint, dupMm * ctx.UnitsPerMm);
                    e.Props["DuplicateKey"] = p.PartSizeName + "|" + (string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a);
                }
                foreach (ObjectId sid in net.GetStructureIds())
                {
                    if (tr.GetObject(sid, OpenMode.ForRead) is not Structure s) continue;
                    ctx.Structures.Add(s);
                    var e = ctx.Add(sid, "Structure", "Structure", s.Name, s.Layer);
                    Part(e, s, net.Name);
                    e.Props["ConnectedPipes"] = s.ConnectedPipesCount.ToString(Inv);
                    e.Props["RimElevation"] = s.RimElevation.ToString("0.###", Inv);
                    e.Props["SumpElevation"] = s.SumpElevation.ToString("0.###", Inv);
                    e.AlsoKinds = new List<string> { "NetworkPart" };
                    e.Props["DuplicateKey"] = s.PartSizeName + "|" + Key(s.Location, dupMm * ctx.UnitsPerMm);
                }
            }
        }

        private static void Part(SnapshotElement e, Part p, string network)
        {
            e.Props["NetworkName"] = network;
            e.Props["PartFamily"] = SafeName(() => p.PartFamilyName);
            e.Props["PartSize"] = SafeName(() => p.PartSizeName);
            e.Props["Description"] = SafeName(() => p.PartDescription);
            e.Props["Material"] = SafeName(() => p.Material);
            e.Props["ReferenceSurface"] = SafeName(() => p.RefSurfaceName);
            e.Props["ReferenceAlignment"] = SafeName(() => p.RefAlignmentName);
            try { e.Props["Style"] = p.StyleName; } catch (System.Exception) { }
        }

        private static string SafeName(Func<string?> read)
        {
            try { return read() ?? ""; } catch (System.Exception) { return ""; }
        }

        internal static string Key(Point3d p, double cell)
        {
            if (cell <= 0) cell = 0.01;
            string R(double v) => Math.Round(v / cell).ToString(Inv);
            return R(p.X) + "," + R(p.Y) + "," + R(p.Z);
        }

        private static void ReadPressureNetworks(ReadContext ctx, CivilDocument civil)
        {
            var m = ctx.Model;
            foreach (var k in new[] { "PressureNetwork", "PressurePipe", "PressureFitting", "PressureAppurtenance", "PressurePart" }) m.Collection("kinds." + k);
            var tr = ctx.Tr;
            foreach (ObjectId nid in civil.GetPressurePipeNetworkIds())
            {
                if (tr.GetObject(nid, OpenMode.ForRead) is not PressurePipeNetwork net) continue;
                ctx.Add(nid, "PressureNetwork", "Pressure Network", net.Name, null);
                void AddPart(ObjectId id, string kind)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is not PressurePart p) return;
                    var e = ctx.Add(id, kind, kind, p.Name, p.Layer);
                    e.AlsoKinds = new List<string> { "PressurePart" };
                    e.Props["NetworkName"] = net.Name;
                    e.Props["PartFamily"] = SafeName(() => p.PartFamilyName);
                    e.Props["Description"] = SafeName(() => p.PartDescription);
                    e.Props["ReferenceSurface"] = SafeName(() => p.ReferenceSurfaceName);
                    int open = 0;
                    var where = new List<string>();
                    for (int i = 0; i < p.ConnectionCount; i++)
                    {
                        try
                        {
                            using var c = p.GetConnectionAt(i);
                            if (c is null || c.Open || c.ConnectedId.IsNull)
                            {
                                open++;
                                if (c is not null) where.Add(string.Format(Inv, "({0:0.###}, {1:0.###}, {2:0.###})", c.Position.X, c.Position.Y, c.Position.Z));
                            }
                        }
                        catch (System.Exception) { }
                    }
                    e.Props["OpenEnds"] = open.ToString(Inv);
                    if (open > 0) e.Props["OpenEndDetail"] = where.Count > 0 ? "Not joined at " + string.Join(", ", where) + "." : "An end is not joined.";
                }
                foreach (ObjectId id in net.GetPipeIds()) AddPart(id, "PressurePipe");
                foreach (ObjectId id in net.GetFittingIds()) AddPart(id, "PressureFitting");
                foreach (ObjectId id in net.GetAppurtenanceIds()) AddPart(id, "PressureAppurtenance");
            }
        }

        // ---------------- model space ----------------

        private void ReadModelSpace(ReadContext ctx)
        {
            var m = ctx.Model;
            var tr = ctx.Tr;
            var scaled = m.Collection("scaledBlockReferences");
            var exploded = m.Collection("explodedOrStaticLinework");
            var duplicates = m.Collection("duplicateLinework");
            m.Collection("kinds.Entity");
            var seenLinework = new Dictionary<string, (ObjectId Id, string Layer)>();
            var cell = ctx.Mm("duplicateMm", 10) * ctx.UnitsPerMm;

            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Db), OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                Autodesk.AutoCAD.DatabaseServices.DBObject obj;
                try { obj = tr.GetObject(id, OpenMode.ForRead); }
                catch (System.Exception) { continue; }
                switch (obj)
                {
                    case CivilEntity c when !ctx.Seen.Contains(id):
                        var kind = c switch
                        {
                            FeatureLine => "FeatureLine",
                            SampleLineGroup => "SampleLineGroup",
                            Parcel => "Parcel",
                            _ => c.GetType().Name,
                        };
                        if (kind is "CogoPoint" or "SampleLine" or "SectionView" or "Section") break; // numerous, not named objects
                        var e = ctx.Add(id, kind, kind, SafeName(() => c.Name), c.Layer);
                        Style(e, c);
                        break;
                    case BlockReference br:
                        var s = br.ScaleFactors;
                        if (Math.Abs(s.X - 1) > 1e-6 || Math.Abs(s.Y - 1) > 1e-6 || Math.Abs(s.Z - 1) > 1e-6)
                            scaled.Add(new SnapshotItem
                            {
                                Id = Id(id), ElementName = br.Name, Category = "Block",
                                Name = string.Format(Inv, "Block '{0}' on layer {1} is scaled {2:0.###} x {3:0.###} x {4:0.###}.", br.Name, br.Layer, s.X, s.Y, s.Z),
                                Suggested = "Insert at scale 1 (use a block drawn at the right size, or an annotative block)",
                            });
                        break;
                    case Face or PolyFaceMesh or PolygonMesh:
                        exploded.Add(new SnapshotItem { Id = Id(id), Category = obj.GetType().Name, ElementName = obj.GetType().Name, Name = $"{obj.GetType().Name} on layer {((AcEntity)obj).Layer}: looks like an exploded surface or object." });
                        break;
                    case Solid3d:
                        ctx.Solids++;
                        break;
                    case Polyline3d p3:
                        exploded.Add(new SnapshotItem { Id = Id(id), Category = "3D Polyline", ElementName = "3D polyline", Name = $"3D polyline on layer {p3.Layer}: static linework where a feature line or civil object may be expected." });
                        break;
                }

                if (obj is Line or Arc or Polyline or Polyline3d or Circle)
                {
                    var c = (Curve)obj;
                    string? key = null;
                    try
                    {
                        var a = Key(c.StartPoint, cell);
                        var b = Key(c.EndPoint, cell);
                        var mid = Key(c.GetPointAtDist(c.GetDistanceAtParameter(c.EndParam) / 2), cell);
                        key = obj.GetType().Name + "|" + c.Layer + "|" + (string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a) + "|" + mid;
                    }
                    catch (System.Exception) { }
                    if (key is null) continue;
                    if (seenLinework.TryGetValue(key, out var first))
                        duplicates.Add(new SnapshotItem
                        {
                            Id = Id(id), ElementName = obj.GetType().Name, Category = c.Layer,
                            Name = $"{obj.GetType().Name} on layer {c.Layer} lies on top of an identical one (handle {Id(first.Id)}).",
                            Suggested = $"Delete this copy (keep {Id(first.Id)})",
                        });
                    else seenLinework[key] = (id, c.Layer);
                }
            }
        }

        // ---------------- property sets ----------------

        private void ReadPropertySets(ReadContext ctx)
        {
            var tr = ctx.Tr;
            int read = 0;
            foreach (var e in ctx.Model.Elements.ToList())
            {
                if (e.Kind is "Layer" or "DrawingProperties") continue;
                if (!long.TryParse(e.Id, NumberStyles.HexNumber, Inv, out var h)) continue;
                if (!Db.TryGetObjectId(new Handle(h), out var id)) continue;
                var obj = tr.GetObject(id, OpenMode.ForRead);
                ObjectIdCollection sets;
                try { sets = PropertyDataServices.GetPropertySets(obj); }
                catch (System.Exception) { continue; }
                foreach (ObjectId sid in sets)
                {
                    if (tr.GetObject(sid, OpenMode.ForRead) is not PropertySet ps) continue;
                    var setName = ps.PropertySetDefinitionName;
                    foreach (PropertySetData data in ps.PropertySetData)
                    {
                        try
                        {
                            var name = ps.PropertyIdToName(data.Id);
                            var value = ps.GetAt(data.Id)?.ToString() ?? "";
                            if (!e.Props.ContainsKey(name)) e.Props[name] = value;
                            e.Props[setName + "." + name] = value;
                            // Marked as a property set field, for comparing the exports with the model.
                            e.Props[Core.Exports.ExportData.Mark + setName + "|" + name] = value;
                            read++;
                        }
                        catch (System.Exception) { }
                    }
                }
            }
            ctx.Model.Document["CustomPropertiesRead"] = "true";
            ctx.Model.Document["PropertySetValuesRead"] = read.ToString(Inv);
        }
    }
}
