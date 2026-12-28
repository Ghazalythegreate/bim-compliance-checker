using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Engine;
using BimChecker.Core.Exports;
using AcEntity = Autodesk.AutoCAD.DatabaseServices.Entity;
using CivilEntity = Autodesk.Civil.DatabaseServices.Entity;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Lists the objects of model space for the export check: handle, class, layer, whether it is shown, and where it
    /// is. Read-only. Positions are only read for objects an export should hold (pipes, structures, solids, blocks...),
    /// so labels and views cost nothing.
    /// </summary>
    internal static class Civil3DExportObjects
    {
        /// <param name="toMetres">Metres per drawing unit.</param>
        public static void Read(Database db, Transaction tr, ModelSnapshot m, double toMetres)
        {
            var list = new List<ModelObject>();
            var layerState = new Dictionary<ObjectId, string?>();
            int xrefs = 0;
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                try
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is not AcEntity e) continue;
                    var o = new ModelObject { Handle = Civil3DModelHost.Id(id), Class = ClassOf(id), Layer = e.Layer };
                    try { if (e is CivilEntity c) o.Name = c.Name; else if (e is BlockReference b) o.Name = Civil3DModelHost.BlockName(b, tr); }
                    catch (System.Exception) { }

                    if (!layerState.TryGetValue(e.LayerId, out var why))
                    {
                        why = tr.GetObject(e.LayerId, OpenMode.ForRead) is LayerTableRecord l ? (l.IsFrozen ? $"layer {l.Name} is frozen" : l.IsOff ? $"layer {l.Name} is off" : null) : null;
                        layerState[e.LayerId] = why;
                    }
                    if (!e.Visible) why = "the object is hidden";
                    o.Hidden = why is not null;
                    o.HiddenWhy = why;

                    if (e is BlockReference br && tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) is BlockTableRecord def && def.IsFromExternalReference)
                    {
                        // An xref's objects carry the ids of another file: they cannot be matched, and a submitted model has none.
                        o.Class = "XREF";
                        xrefs++;
                    }
                    else Place(e, o, toMetres);
                    list.Add(o);
                }
                catch (System.Exception ex) { AddinSettings.Log($"Civil 3D export objects, {Civil3DModelHost.Id(id)}: {ex.Message}"); }
            }
            // A layer has a handle too, and the NWC lists it: it must not look like an object that is not in the model.
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in layers)
                try { list.Add(new ModelObject { Handle = Civil3DModelHost.Id(id), Class = "LAYER", Name = ((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name }); }
                catch (System.Exception) { }

            m.Objects = list;
            try { m.SavedAt = db.Tdupdate; } catch (System.Exception) { }
            if (xrefs > 0) m.ReadNotes.Add($"The model holds {xrefs} {(xrefs == 1 ? "xref" : "xrefs")}. Objects of an xref cannot be matched with the exports: they show as \"not in the model\".");
        }

        private static string ClassOf(ObjectId id)
        {
            var c = id.ObjectClass;
            return string.IsNullOrEmpty(c.DxfName) ? c.Name : c.DxfName;
        }

        /// <summary>Where the object is: what must lie inside its exported shape, and how far that shape may reach beyond it.</summary>
        private static void Place(AcEntity e, ModelObject o, double k)
        {
            try
            {
                switch (e)
                {
                    case Pipe p:
                    {
                        Point3d a = p.StartPoint, b = p.EndPoint;
                        o.Min = new[] { Math.Min(a.X, b.X) * k, Math.Min(a.Y, b.Y) * k, Math.Min(a.Z, b.Z) * k };
                        o.Max = new[] { Math.Max(a.X, b.X) * k, Math.Max(a.Y, b.Y) * k, Math.Max(a.Z, b.Z) * k };
                        o.Line = new[] { a.X * k, a.Y * k, b.X * k, b.Y * k };
                        double size = Math.Max(Safe(() => p.OuterDiameterOrWidth), Safe(() => p.OuterHeight));
                        // The exported body is the pipe's outside: half its size around the centre line. A curved pipe bulges out further.
                        o.Slack = (size > 0 ? size / 2 : 1) * k * 1.1;
                        bool curved = false;
                        try { curved = p.SubEntityType != PipeSubEntityType.Straight; } catch (System.Exception) { }
                        if (curved) o.Slack += a.DistanceTo(b) * k * 0.5;
                        return;
                    }
                    case Structure s:
                    {
                        var at = s.Location;
                        double rim = Safe(() => s.RimElevation, double.NaN), sump = Safe(() => s.SumpElevation, double.NaN);
                        if (double.IsNaN(rim) || double.IsNaN(sump)) { o.Min = new[] { at.X * k, at.Y * k }; o.Max = new[] { at.X * k, at.Y * k }; }
                        else { o.Min = new[] { at.X * k, at.Y * k, Math.Min(rim, sump) * k }; o.Max = new[] { at.X * k, at.Y * k, Math.Max(rim, sump) * k }; }
                        double size = Math.Max(Math.Max(Safe(() => s.DiameterOrWidth), Safe(() => s.Length)), Safe(() => s.InnerDiameterOrWidth));
                        // The body reaches at most its own size from the insertion point (eccentric cones, turned boxes), and a floor below the sump.
                        o.Slack = Math.Max(size > 0 ? size * k * 1.25 : 3, 1);
                        return;
                    }
                }
                var probe = new ModelObject { Handle = o.Handle, Class = o.Class };
                var kind = ModelObjects.KindOf(probe);
                bool block = e is BlockReference;
                if (kind != ModelObjectKind.Physical && !block) return;
                var x = e.GeometricExtents;
                o.Min = new[] { x.MinPoint.X * k, x.MinPoint.Y * k, x.MinPoint.Z * k };
                o.Max = new[] { x.MaxPoint.X * k, x.MaxPoint.Y * k, x.MaxPoint.Z * k };
                // Civil 3D objects other than pipes and structures (pressure parts, corridors) are drawn by their style: the box is a guide, not exact.
                o.Slack = e is CivilEntity ? Math.Max(Math.Max(o.Max[0] - o.Min[0], o.Max[1] - o.Min[1]) * 0.25, 1) : 0;
            }
            catch (System.Exception) { o.Min = null; o.Max = null; }
        }

        private static double Safe(Func<double> read, double fallback = 0)
        {
            try { var v = read(); return double.IsNaN(v) || double.IsInfinity(v) ? fallback : v; }
            catch (System.Exception) { return fallback; }
        }
    }
}
