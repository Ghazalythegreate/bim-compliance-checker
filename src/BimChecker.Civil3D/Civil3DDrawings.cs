using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;
#if !ENGINE
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

namespace BimChecker.Civil3D
{
    /// <summary>
    /// The second way to read a drawing: the background reader (BimChecker.Dwg) comes first, and gives the same values, so keep the two alike.
    /// Reads a drawing DWG for the drawing check without opening it on screen: title blocks on every layout, layers,
    /// viewport scales and xrefs. The file is opened for reading only and never saved. No Civil 3D objects are read.
    /// </summary>
    internal static class Civil3DDrawings
    {
        public static DrawingFile Read(string path)
        {
            string name = Path.GetFileName(path);
            using var work = StepTrace.Work("Civil 3D | drawing check | " + name);
            var file = new DrawingFile { Path = path };
            // A cloud file that is online only: Windows is asked for it first, by reading it once.
            if (CloudOnly(path))
            {
                StepTrace.Step("downloading " + name, log: true);
                try
                {
                    var buffer = new byte[1 << 20];
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    while (stream.Read(buffer, 0, buffer.Length) > 0) { }
                }
                catch (System.Exception ex) { AddinSettings.Log($"Drawing check, download of {name}: {ex.Message}"); }
            }
            StepTrace.Step("reading the drawing " + name);
            System.Exception? first;
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using (var db = new Database(false, true))
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    db.CloseInput(true);
                    Took(clock, "load");
                    Read(db, file, inMemory: true);
                    clock.Restart();
                }
                Took(clock, "close");
                return file;
            }
            catch (System.Exception ex)
            {
                first = ex;
                AddinSettings.Log($"Drawing check, {name}: {ex}");
            }
#if ENGINE
            // In the Core Console there is no other open drawing and none can be opened: the file was read the only way there is.
            bool cloud = CloudOnly(path), tried = false;
#else
            // A drawing that is open here and locked can still be read where it is open.
            try
            {
                foreach (Autodesk.AutoCAD.ApplicationServices.Document doc in AcApp.DocumentManager)
                {
                    if (!string.Equals(doc.Name, path, StringComparison.OrdinalIgnoreCase)) continue;
                    file = new DrawingFile { Path = path };
                    Read(doc.Database, file, inMemory: false);
                    return file;
                }
            }
            catch (System.Exception again) { AddinSettings.Log($"Drawing check, open drawing {name}: {again}"); }

            bool cloud = CloudOnly(path);
            bool tried = false;
            // Last try: open it read-only the way models are opened, read it, close it without saving.
            if (!cloud && AcApp.DocumentManager.IsApplicationContext && StepTrace.LeftOut("opening " + name) is null)
            {
                tried = true;
                Autodesk.AutoCAD.ApplicationServices.Document? opened = null;
                try
                {
                    StepTrace.Step("opening " + name);
                    opened = AcApp.DocumentManager.Open(path, true);
                    file = new DrawingFile { Path = path };
                    using (opened.LockDocument()) Read(opened.Database, file, inMemory: false);
                    return file;
                }
                catch (System.Exception ex)
                {
                    AddinSettings.Log($"Drawing check, opening {name} read-only: {ex}");
                    first = ex is Autodesk.AutoCAD.Runtime.Exception ? ex : first;
                }
                finally
                {
                    StepTrace.Step("closing " + name + " without saving");
                    try { opened?.CloseAndDiscard(); }
                    catch (System.Exception ex) { AddinSettings.Log($"Drawing check, closing {name}: {ex.Message}"); }
                }
            }
#endif
            file = new DrawingFile { Path = path };
            file.Error = DwgOpenAdvice.Message(cloud, first?.Message, tried);
            return file;
        }

        /// <summary>The time of a step in log.txt, so that a slow drawing shows where its minutes go.</summary>
        private static void Took(System.Diagnostics.Stopwatch clock, string step)
        {
            AddinSettings.Log($"  time: {step} {clock.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s");
            clock.Restart();
        }

        private static bool CloudOnly(string path)
        {
            try { return DwgOpenAdvice.IsCloudOnly(File.GetAttributes(path)); }
            catch (System.Exception) { return false; }
        }

        private static void Read(Database db, DrawingFile file, bool inMemory)
        {
            var before = HostApplicationServices.WorkingDatabase;
            try
            {
                // Text sizes and block positions are worked out in the working database.
                HostApplicationServices.WorkingDatabase = db;
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                var m = new ModelSnapshot { Platform = "civil3D", FileName = file.Name, FilePath = file.Path };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var reader = new Civil3DModelHost(db, inMemory);
                reader.ReadLayersAndLayouts(m, tr);
                Took(clock, "layer list");
                reader.ReadTitleBlocks(m, tr);
                Took(clock, "title blocks");
                var used = LayersOnDrawing(db, tr);
                Took(clock, $"layers of {used.Values.Sum()} objects");
                file.Layers = m.Elements.Where(e => e.Kind == "Layer").ToList();
                foreach (var l in file.Layers)
                {
                    int n = used.TryGetValue(l.Id, out var c) ? c : 0;
                    l.Props["ObjectCount"] = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    l.Props["OnDrawing"] = n > 0 ? "true" : "false";
                }
                foreach (var g in m.Elements.Where(e => e.Kind == "TitleBlock").GroupBy(e => e.Get("Container") ?? ""))
                {
                    var block = TitleBlockPick.Choose(g, g.Key, file.Name);
                    if (block is null || g.Key.IndexOf("SPLASH", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    file.Sheets.Add(new DrawingSheet { Name = g.Key, TitleBlock = block, Viewports = Viewports(db, tr, g.Key) });
                }
                try { file.Xrefs = Xrefs(db, tr, file.Path); }
                catch (System.Exception ex) { AddinSettings.Log($"Drawing check, xrefs of {file.Name}: {ex.Message}"); }
                Took(clock, "viewports and xrefs");
                tr.Commit();
                Took(clock, "letting go of the objects");
            }
            finally { HostApplicationServices.WorkingDatabase = before; }
        }

        /// <summary>
        /// How many elements of the drawing are on each layer (by layer id): model space, layouts, and the parts of the
        /// blocks inserted there. Unused block definitions and the content of xrefs do not count.
        /// </summary>
        private static Dictionary<string, int> LayersOnDrawing(Database db, Transaction tr)
        {
            var counts = new Dictionary<string, int>();
            var done = new HashSet<ObjectId>();
            var todo = new Stack<ObjectId>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId id in bt) if (((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).IsLayout) todo.Push(id);
            void Count(Entity e) { var k = Civil3DModelHost.Id(e.LayerId); counts[k] = counts.TryGetValue(k, out var n) ? n + 1 : 1; }
            while (todo.Count > 0)
            {
                var at = todo.Pop();
                if (!done.Add(at)) continue;
                var space = (BlockTableRecord)tr.GetObject(at, OpenMode.ForRead);
                if (space.IsFromExternalReference) continue;
                foreach (ObjectId id in space)
                {
                    if (tr.GetObject(id, OpenMode.ForRead, false, true) is not Entity e || !e.Visible) continue;
                    // The definition of an attribute is not drawn; the attributes of the inserted block are.
                    if (e is AttributeDefinition d && !d.Constant && !space.IsLayout) continue;
                    Count(e);
                    if (e is not BlockReference br) continue;
                    todo.Push(br.BlockTableRecord);
                    foreach (ObjectId aid in br.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a && a.Visible && !a.Invisible) Count(a);
                }
            }
            return counts;
        }

        private static List<DrawingViewport> Viewports(Database db, Transaction tr, string layoutName)
        {
            var list = new List<DrawingViewport>();
            try
            {
                var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                if (!dict.Contains(layoutName)) return list;
                var lay = (Layout)tr.GetObject(dict.GetAt(layoutName), OpenMode.ForRead);
                var space = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead);
                var all = new List<Viewport>();
                foreach (ObjectId id in space) if (tr.GetObject(id, OpenMode.ForRead) is Viewport v) all.Add(v);
                // The first viewport of a layout is the paper itself. Layouts are drawn in millimetres.
                double mm = db.Insunits switch
                {
                    UnitsValue.Millimeters => 1, UnitsValue.Centimeters => 10, UnitsValue.Feet => 304.8, UnitsValue.Inches => 25.4, _ => 1000,
                };
                foreach (var v in all.Skip(1))
                {
                    if (!v.On || v.PerspectiveOn || v.CustomScale <= 0) continue;
                    // Drawings with the wrong units setting are common, so metres and millimetres are both accepted.
                    var scales = new[] { mm, 1000.0, 1.0 }.Distinct().Select(f => f / v.CustomScale).ToList();
                    list.Add(new DrawingViewport { Area = v.Width * v.Height, Scales = scales });
                }
            }
            catch (System.Exception ex) { AddinSettings.Log($"Drawing check, viewports of {layoutName}: {ex.Message}"); }
            return list;
        }

        /// <summary>Drawings attached to this one (an xref inside an xref is that drawing's own matter).</summary>
        private static List<DrawingXref> Xrefs(Database db, Transaction tr, string path)
        {
            var list = new List<DrawingXref>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId id in bt)
            {
                var b = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (!b.IsFromExternalReference || b.GetBlockReferenceIds(true, false).Count == 0) continue;
                list.Add(new DrawingXref { Name = b.Name, SavedPath = b.PathName ?? "", Found = DrawingXref.Exists(path, b.PathName ?? "") });
            }
            return list;
        }
    }
}
