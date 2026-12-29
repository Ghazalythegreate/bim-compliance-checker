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

        /// <summary>
        /// The object's own values, as Civil 3D has them: a pipe's two ends on its centre line with their levels and its
        /// sizes, a structure's position, rim and sump. These are the values the NWC carries and the IFC body shows.
        /// Other 3D objects only get a box for the plan; a Civil 3D object drawn by its style gets nothing.
        /// </summary>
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
                        double outer = Safe(() => p.OuterDiameterOrWidth), inner = Safe(() => p.InnerDiameterOrWidth);
                        // A box section (rectangular pipe, culvert, duct bank): width and height, not a diameter.
                        bool boxSection = Text(() => p.CrossSectionalShape.ToString())?.IndexOf("Rect", StringComparison.OrdinalIgnoreCase) >= 0;
                        double outerHeight = boxSection ? Safe(() => p.OuterHeight) : 0;
                        o.Slack = (outer > 0 ? outer / 2 : 0.5) * k;
                        o.Values = new PartValues
                        {
                            Start = new[] { a.X * k, a.Y * k, a.Z * k },
                            End = new[] { b.X * k, b.Y * k, b.Z * k },
                            Outer = outer > 0 ? outer * k : (double?)null,
                            Inner = inner > 0 ? inner * k : (double?)null,
                            OuterHeight = outerHeight > 0 ? outerHeight * k : (double?)null,
                            PartSize = Text(() => p.PartSizeName),
                        };
                        return;
                    }
                    case Structure s:
                    {
                        var at = s.Location;
                        double rim = Safe(() => s.RimElevation, double.NaN), sump = Safe(() => s.SumpElevation, double.NaN);
                        double size = Math.Max(Safe(() => s.DiameterOrWidth), Safe(() => s.InnerDiameterOrWidth));
                        double half = (size > 0 ? size / 2 : 0.5) * k;
                        o.Min = new[] { at.X * k - half, at.Y * k - half };
                        o.Max = new[] { at.X * k + half, at.Y * k + half };
                        o.Values = new PartValues
                        {
                            At = new[] { at.X * k, at.Y * k },
                            Rim = double.IsNaN(rim) ? (double?)null : rim * k,
                            Sump = double.IsNaN(sump) ? (double?)null : sump * k,
                            PartSize = Text(() => s.PartSizeName),
                        };
                        return;
                    }
                }
                // Other Civil 3D objects (pressure parts, corridors) are drawn by their style: asking for their box is
                // slow and has closed Civil 3D before, and it is not compared anyway.
                if (e is CivilEntity) return;
                var probe = new ModelObject { Handle = o.Handle, Class = o.Class };
                var kind = ModelObjects.KindOf(probe);
                bool block = e is BlockReference;
                if (kind != ModelObjectKind.Physical && !block) return;
                var x = e.GeometricExtents;
                o.Min = new[] { x.MinPoint.X * k, x.MinPoint.Y * k, x.MinPoint.Z * k };
                o.Max = new[] { x.MaxPoint.X * k, x.MaxPoint.Y * k, x.MaxPoint.Z * k };
            }
            catch (System.Exception) { o.Min = null; o.Max = null; }
        }

        private static string? Text(Func<string> read)
        {
            try { var v = read(); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
            catch (System.Exception) { return null; }
        }

        private static double Safe(Func<double> read, double fallback = 0)
        {
            try { var v = read(); return double.IsNaN(v) || double.IsInfinity(v) ? fallback : v; }
            catch (System.Exception) { return fallback; }
        }
    }
}
