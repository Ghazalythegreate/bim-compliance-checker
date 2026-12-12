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
    /// Plan snapshots for the report: model space drawn off screen, zoomed to the object, with a red ring around it.
    /// Nothing in the drawing is changed.
    /// </summary>
    internal static class Civil3DSnapshots
    {
        private const int Width = 900;
        private const int Height = 600;

        public static IDictionary<string, byte[]> Make(AcDocument doc, IList<string> handles, Action<string> progress)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var db = doc.Database;
            var gsm = doc.GraphicsManager;
            using var descriptor = new KernelDescriptor();
            descriptor.addRequirement(KernelDescriptor.Drawing3D);
            var kernel = Manager.AcquireGraphicsKernel(descriptor);
            try
            {
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                using var device = gsm.CreateAutoCADOffScreenDevice(kernel);
                using var model = gsm.CreateAutoCADModel(kernel);
                using var view = new GsView();
                device.OnSize(new Size(Width, Height));
                device.Add(view);
                view.Add(ms, model);

                int n = 0;
                foreach (var h in handles)
                {
                    if (!long.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var value)) continue;
                    if (!db.TryGetObjectId(new Handle(value), out var id) || id.IsErased) continue;
                    if (tr.GetObject(id, OpenMode.ForRead) is not AcEntity e) continue;
                    Extents3d ex;
                    try { ex = e.GeometricExtents; } catch (System.Exception) { continue; }
                    progress($"Snapshot {++n} of {handles.Count}...");
                    try
                    {
                        var c = new Point3d((ex.MinPoint.X + ex.MaxPoint.X) / 2, (ex.MinPoint.Y + ex.MaxPoint.Y) / 2, 0);
                        var half = Math.Max(Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y), 1.0) * 1.5;
                        view.ZoomExtents(new Point3d(c.X - half, c.Y - half, ex.MinPoint.Z), new Point3d(c.X + half, c.Y + half, ex.MaxPoint.Z));
                        view.Update();
                        using var bitmap = view.GetSnapshot(new Rectangle(0, 0, Width, Height));
                        using (var g = Graphics.FromImage(bitmap))
                        using (var pen = new Pen(Color.Red, 4))
                        {
                            var r = Math.Min(Width, Height) / 3.2f;
                            g.DrawEllipse(pen, Width / 2f - r, Height / 2f - r, 2 * r, 2 * r);
                        }
                        using var stream = new MemoryStream();
                        bitmap.Save(stream, ImageFormat.Png);
                        result[h] = stream.ToArray();
                    }
                    catch (System.Exception exn) { AddinSettings.Log($"Civil 3D snapshot {h}: {exn.Message}"); }
                }
                view.EraseAll();
                device.EraseAll();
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
