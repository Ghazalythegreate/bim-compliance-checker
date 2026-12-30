using System.Globalization;
using Autodesk.Aec.PropertyData;
using Autodesk.Aec.PropertyData.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using BimChecker.Core.Fixes;
using AcEntity = Autodesk.AutoCAD.DatabaseServices.Entity;
using CivilEntity = Autodesk.Civil.DatabaseServices.Entity;
using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;
using DataType = Autodesk.Aec.PropertyData.DataType;
using FieldState = BimChecker.Core.Fixes.FieldState;
using Exception = System.Exception;

namespace BimFix.Civil3D
{
    /// <summary>Reads from the open drawing what the plan needs, and makes the changes. Must run inside the command's transaction.</summary>
    internal sealed class Drawing : IFixApplier
    {
        private readonly Database _db;
        private readonly Transaction _tr;
        private Dictionary<ObjectId, List<ObjectId>>? _onLayer;
        private List<(ObjectId Id, PropertySetDefinition Def)>? _definitions;

        public Drawing(Database db, Transaction tr) { _db = db; _tr = tr; }

        private static string Id(ObjectId id) => id.Handle.Value.ToString("X");

        private ObjectId Find(string id) =>
            long.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) && _db.TryGetObjectId(new Handle(h), out var o) && !o.IsNull && !o.IsErased ? o : ObjectId.Null;

        // ---------------- reading ----------------

        public FixModel Read(FixWorkbook excel, string fileName)
        {
            var m = new FixModel { FileName = fileName };
            foreach (ObjectId id in (LayerTable)_tr.GetObject(_db.LayerTableId, OpenMode.ForRead))
            {
                var l = (LayerTableRecord)_tr.GetObject(id, OpenMode.ForRead);
                m.Layers.Add(new FixLayer { Id = Id(id), Name = l.Name, FromXref = l.IsDependent });
            }
            ReadNames(m);
            foreach (var rows in excel.Rows.Where(r => r.Ticked && r.What != FixKinds.Layer).GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
            {
                var id = Find(rows.Key);
                if (id.IsNull) continue;
                var obj = _tr.GetObject(id, OpenMode.ForRead, false, true);
                if (!m.Objects.TryGetValue(rows.Key, out var o))
                    m.Objects[rows.Key] = o = new FixObject { Id = rows.Key, Kind = obj.GetType().Name, Name = (obj as CivilEntity)?.Name ?? "", Reference = IsReference(obj), CanRename = obj is CivilEntity };
                foreach (var field in rows.Where(r => r.What != FixKinds.Name).Select(r => r.Field).Distinct(StringComparer.OrdinalIgnoreCase))
                    o.Fields[field] = ReadField(obj, field);
            }
            return m;
        }

        /// <summary>Every object of a named kind: a new name must not be taken by any of them.</summary>
        private void ReadNames(FixModel m)
        {
            void Add(ObjectId id, string kind, string scope = "")
            {
                if (_tr.GetObject(id, OpenMode.ForRead, false, true) is CivilEntity e)
                    m.Objects[Id(id)] = new FixObject { Id = Id(id), Kind = kind, Name = e.Name, Scope = scope, Reference = IsReference(e) };
            }
            var civil = CivilDocument.GetCivilDocument(_db);
            foreach (ObjectId id in civil.GetSurfaceIds()) Add(id, "Surface");
            var alignments = new HashSet<ObjectId>(civil.GetAlignmentIds().Cast<ObjectId>());
            foreach (ObjectId sid in civil.GetSiteIds())
                if (_tr.GetObject(sid, OpenMode.ForRead) is Site site)
                    foreach (ObjectId id in site.GetAlignmentIds()) alignments.Add(id);
            foreach (var id in alignments)
            {
                Add(id, "Alignment");
                if (_tr.GetObject(id, OpenMode.ForRead) is not Alignment a) continue;
                foreach (ObjectId p in a.GetProfileIds()) Add(p, "Profile", Id(id));
                foreach (ObjectId v in a.GetProfileViewIds()) Add(v, "ProfileView");
            }
            foreach (ObjectId id in civil.AssemblyCollection) Add(id, "Assembly");
            foreach (ObjectId id in civil.CorridorCollection) Add(id, "Corridor");
            foreach (ObjectId id in civil.GetPipeNetworkIds()) Add(id, "PipeNetwork");
            foreach (ObjectId id in civil.GetPressurePipeNetworkIds()) Add(id, "PressureNetwork");
        }

        private static bool IsReference(DBObject o)
        {
            try { return o is CivilEntity e && (e.IsReferenceObject || e.IsReferenceSubObject); } catch (Exception) { return false; }
        }

        /// <summary>The first property set of the object that has the field, as the checker reads it.</summary>
        private (PropertySet Set, PropertySetData Data, string Value)? Field(DBObject obj, string field)
        {
            foreach (ObjectId sid in PropertyDataServices.GetPropertySets(obj))
            {
                if (_tr.GetObject(sid, OpenMode.ForRead) is not PropertySet ps) continue;
                foreach (PropertySetData d in ps.PropertySetData)
                {
                    string name;
                    try { name = ps.PropertyIdToName(d.Id); } catch (Exception) { continue; }
                    if (!string.Equals(name, field, StringComparison.OrdinalIgnoreCase)) continue;
                    string value;
                    try { value = ps.GetAt(d.Id)?.ToString() ?? ""; } catch (Exception) { value = ""; }
                    return (ps, d, value);
                }
            }
            return null;
        }

        private FixField ReadField(DBObject obj, string field)
        {
            if (Field(obj, field) is { } f)
            {
                var def = _tr.GetObject(f.Set.PropertySetDefinition, OpenMode.ForRead) as PropertySetDefinition;
                var p = def?.Definitions.Cast<PropertyDefinition>().FirstOrDefault(x => x.Id == f.Data.Id);
                return new FixField { Value = f.Value, Set = f.Set.PropertySetDefinitionName, State = p is not null && Fixed(p) ? FieldState.ReadOnly : FieldState.Ready };
            }
            return Attachable(obj, field) is { } a ? new FixField { State = FieldState.CanAttach, Set = a.Def.Name } : new FixField { State = FieldState.NotThere };
        }

        private static bool Fixed(PropertyDefinition p) => p.Automatic || p.IsReadOnly || p.DataType is DataType.AutoIncrement or DataType.AlphaIncrement or DataType.Graphic;

        /// <summary>The one property set definition of the drawing that has the field and is meant for this kind of object; null when none or several.</summary>
        private (ObjectId Id, PropertySetDefinition Def)? Attachable(DBObject obj, string field)
        {
            if (_definitions is null)
            {
                _definitions = new List<(ObjectId, PropertySetDefinition)>();
                foreach (ObjectId id in new DictionaryPropertySetDefinitions(_db).Records)
                    if (_tr.GetObject(id, OpenMode.ForRead) is PropertySetDefinition d && !d.IsStyleBased) _definitions.Add((id, d));
            }
            var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (RXClass? c = obj.GetRXClass(); c is not null; c = c.MyParent) classes.Add(c.Name);
            var fit = _definitions.Where(d => (d.Def.AppliesToAll || d.Def.AppliesToFilter.Cast<string>().Any(classes.Contains))
                && d.Def.Definitions.Cast<PropertyDefinition>().Any(p => string.Equals(p.Name, field, StringComparison.OrdinalIgnoreCase) && !Fixed(p))).ToList();
            return fit.Count == 1 ? fit[0] : null;
        }

        // ---------------- changing: each change in its own inner transaction, undone when it fails ----------------

        private T Change<T>(Func<Transaction, T> make)
        {
            using var inner = _db.TransactionManager.StartTransaction();
            var result = make(inner);
            inner.Commit();
            return result;
        }

        private ObjectId Need(string id) => Find(id) is { IsNull: false } o ? o : throw new InvalidOperationException("the object is not in the model any more");

        public void RenameObject(string id, string name) => Change(tr =>
        {
            var e = (CivilEntity)tr.GetObject(Need(id), OpenMode.ForWrite, false, true);
            e.Name = name;
            Same(e.Name, name);
            return 0;
        });

        public void RenameLayer(string id, string name) => Change(tr =>
        {
            var l = (LayerTableRecord)tr.GetObject(Need(id), OpenMode.ForWrite);
            l.Name = name;
            Same(l.Name, name);
            return 0;
        });

        public int MoveToLayer(string id, string layer) => Change(tr =>
        {
            var from = Need(id);
            var layers = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(layer)) throw new InvalidOperationException($"the layer {layer} is not there");
            var to = layers[layer];
            if (!OnLayer(tr).TryGetValue(from, out var ids)) return 0;
            foreach (var oid in ids) ((AcEntity)tr.GetObject(oid, OpenMode.ForWrite, false, true)).LayerId = to;
            return ids.Count;
        });

        /// <summary>The objects on each layer, in model space, layouts and blocks; attached drawings left out. Read once.</summary>
        private Dictionary<ObjectId, List<ObjectId>> OnLayer(Transaction tr)
        {
            if (_onLayer is not null) return _onLayer;
            var map = new Dictionary<ObjectId, List<ObjectId>>();
            void Add(ObjectId layer, ObjectId id) { if (!map.TryGetValue(layer, out var l)) map[layer] = l = new List<ObjectId>(); l.Add(id); }
            foreach (ObjectId bid in (BlockTable)tr.GetObject(_db.BlockTableId, OpenMode.ForRead))
            {
                var block = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (block.IsFromExternalReference || block.IsDependent) continue;
                foreach (ObjectId id in block)
                {
                    if (tr.GetObject(id, OpenMode.ForRead, false, true) is not AcEntity e) continue;
                    Add(e.LayerId, id);
                    if (e is BlockReference br)
                        foreach (ObjectId aid in br.AttributeCollection)
                            if (tr.GetObject(aid, OpenMode.ForRead, false, true) is AttributeReference a) Add(a.LayerId, aid);
                }
            }
            return _onLayer = map;
        }

        public void SetValue(string id, string field, string value) => Change(tr =>
        {
            var oid = Need(id);
            var obj = tr.GetObject(oid, OpenMode.ForRead, false, true);
            if (Field(obj, field) is null)
            {
                var set = Attachable(obj, field) ?? throw new InvalidOperationException("no property set of this drawing has the field " + field);
                PropertyDataServices.AddPropertySet(tr.GetObject(oid, OpenMode.ForWrite, false, true), set.Id);
            }
            var f = Field(obj, field) ?? throw new InvalidOperationException("the property set could not be attached");
            var ps = (PropertySet)tr.GetObject(f.Set.ObjectId, OpenMode.ForWrite, false, true);
            switch (f.Data.DataType)
            {
                case DataType.Integer:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) throw new InvalidOperationException("this field takes a whole number");
                    ps.SetAt(f.Data.Id, i); break;
                case DataType.Real:
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw new InvalidOperationException("this field takes a number, with a point for decimals");
                    ps.SetAt(f.Data.Id, d); break;
                case DataType.TrueFalse:
                    if (!FixWorkbook.IsYes(value) && !value.Equals("no", StringComparison.OrdinalIgnoreCase) && !value.Equals("false", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("this field takes Yes or No");
                    ps.SetAt(f.Data.Id, FixWorkbook.IsYes(value)); break;
                default:
                    ps.SetAt(f.Data.Id, value);
                    Same(ps.GetAt(f.Data.Id)?.ToString() ?? "", value);
                    break;
            }
            return 0;
        });

        /// <summary>Civil 3D can take a value and store another one: read back, never assumed.</summary>
        private static void Same(string now, string wanted)
        {
            if (now != wanted) throw new InvalidOperationException($"it was stored as \"{now}\"");
        }
    }
}
