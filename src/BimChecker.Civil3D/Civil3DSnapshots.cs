using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsSystem;
using BimChecker.AddinUi;
using AcDocument = Autodesk.AutoCAD.ApplicationServices.Document;
using AcEntity = Autodesk.AutoCAD.DatabaseServices.Entity;
using GsView = Autodesk.AutoCAD.GraphicsSystem.View;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Snapshots for the report, drawn off screen: model space objects zoomed in with a red ring around them;
    /// title blocks on layouts (splash screen) shown whole.
    /// Nothing in the drawing is changed.
    /// </summary>
    internal static class Civil3DSnapshots
    {
        private const int Width = 900;
        private const int Height = 600;

        public static IDictionary<string, byte[]> Make(AcDocument doc, IList<string> handles, Action<string> progress)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (handles.Count == 0) return result;
            using var work = StepTrace.Work($"Civil 3D | {handles.Count} picture(s) | {Path.GetFileName(doc.Name)}");
            StepTrace.Step("starting the picture maker");
            var db = doc.Database;
            var gsm = doc.GraphicsManager;
            using var descriptor = new KernelDescriptor();
            descriptor.addRequirement(KernelDescriptor.Drawing3D);
            var kernel = Manager.AcquireGraphicsKernel(descriptor);
            try
            {
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                // Group the objects by the space they are drawn in: model space, or a layout (splash screen, title blocks).
                var bySpace = new Dictionary<ObjectId, List<(string Handle, AcEntity Entity)>>();
                foreach (var h in handles)
                {
                    if (!long.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var value)) continue;
                    if (!db.TryGetObjectId(new Handle(value), out var id) || id.IsErased) continue;
                    if (tr.GetObject(id, OpenMode.ForRead) is not AcEntity e) continue;
                    if (!bySpace.TryGetValue(e.BlockId, out var list)) bySpace[e.BlockId] = list = new List<(string, AcEntity)>();
                    list.Add((h, e));
                }
                int n = 0;
                foreach (var kv in bySpace)
                {
                    var space = (BlockTableRecord)tr.GetObject(kv.Key, OpenMode.ForRead);
                    using var device = gsm.CreateAutoCADOffScreenDevice(kernel);
                    using var model = gsm.CreateAutoCADModel(kernel);
                    using var view = new GsView();
                    var (w, ht) = (Width, Height);
                    device.OnSize(new Size(w, ht));
                    device.Add(view);
                    view.Add(space, model);
                    foreach (var (h, e) in kv.Value)
                    {
                        Extents3d ex;
                        try { ex = e.GeometricExtents; } catch (System.Exception) { continue; }
                        progress($"Snapshot {++n} of {handles.Count}...");
                        StepTrace.Step($"making picture {n} of {handles.Count} (object {h})", log: false);
                        try
                        {
                            var c = new Point3d((ex.MinPoint.X + ex.MaxPoint.X) / 2, (ex.MinPoint.Y + ex.MaxPoint.Y) / 2, 0);
                            if (space.IsLayout)
                            {
                                // A title block (splash screen) fills the whole picture, 2000 px wide, picture edges = block extents,
                                // so field positions (fractions of the block) map straight onto the picture for markups.
                                double bw = Math.Max(ex.MaxPoint.X - ex.MinPoint.X, 1e-6), bh = Math.Max(ex.MaxPoint.Y - ex.MinPoint.Y, 1e-6);
                                (w, ht) = (2000, (int)Math.Max(200, Math.Min(4000, Math.Round(2000 * bh / bw))));
                                device.OnSize(new Size(w, ht));
                                view.ZoomExtents(ex.MinPoint, ex.MaxPoint);
                            }
                            else
                            {
                                (w, ht) = (Width, Height);
                                device.OnSize(new Size(w, ht));
                                var half = Math.Max(Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y), 1.0) * 1.5;
                                view.ZoomExtents(new Point3d(c.X - half, c.Y - half, ex.MinPoint.Z), new Point3d(c.X + half, c.Y + half, ex.MaxPoint.Z));
                            }
                            view.Update();
                            using var bitmap = view.GetSnapshot(new Rectangle(0, 0, w, ht));
                            if (!space.IsLayout)
                            {
                                using var g = Graphics.FromImage(bitmap);
                                using var pen = new Pen(Color.Red, 4);
                                var r = Math.Min(Width, Height) / 3.2f;
                                g.DrawEllipse(pen, Width / 2f - r, Height / 2f - r, 2 * r, 2 * r);
                            }
                            using var stream = new MemoryStream();
                            bitmap.Save(stream, ImageFormat.Png);
                            result[h] = stream.ToArray();
                        }
                        catch (System.Exception exn) { AddinSettings.Log($"Civil 3D snapshot {h}: {exn.Message}"); }
                    }
                    StepTrace.Step("closing the picture maker");
                    view.EraseAll();
                    device.EraseAll();
                }
                tr.Commit();
            }
            finally
            {
                try { Manager.ReleaseGraphicsKernel(kernel); } catch (System.Exception) { }
            }
            return result;
        }
    }
}
