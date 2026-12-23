using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using BimChecker.Navisworks.Core;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace BimChecker.Navisworks
{
    [Plugin("BimFederatedReader", "BIMC", DisplayName = "Read federated model",
        ToolTip = "Saves the object names, layers, positions and the road and ground shapes to a file. The model is not changed.")]
    [AddInPlugin(AddInLocation.AddIn)]
    public sealed class ReaderPlugin : AddInPlugin
    {
        private const string Title = "Read federated model";
        private const string Version = "test version 1";
        private const long TriangleLimit = 4000000;
        private const int SamplesPerGroup = 2;
        private const int SampledGroupsPerKind = 40;

        public override int Execute(params string[] parameters)
        {
            try { Run(); }
            catch (ReadStopped) { MessageBox.Show("Stopped. Nothing was saved.", Title); }
            catch (Exception e)
            {
                var log = Log(e.ToString());
                MessageBox.Show("The reader stopped because of an error, and nothing was saved.\n\n" + e.Message + "\n\nPlease send this file:\n" + log, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 0;
        }

        private static void Run()
        {
            var doc = NavisApp.ActiveDocument;
            if (doc is null || doc.IsClear || doc.Models.Count == 0) { MessageBox.Show("Open the federated model first, then press the button again.", Title); return; }

            var toMetres = UnitConversion.ScaleFactor(doc.Units, Units.Meters);
            var clock = Stopwatch.StartNew();

            // 1. Names, layers and positions of everything.
            TreeReader tree = null!;
            WithProgress("Reading names and positions...", p =>
            {
                tree = new TreeReader(n => Check(p, 1 - 1 / (1 + n / 50000.0)));    // the total is not known yet
                foreach (Model m in doc.Models) tree.Read(new NavisItem(m.RootItem, toMetres));
            });
            var treeSeconds = clock.Elapsed.TotalSeconds;
            if (tree.ObjectCount == 0) { MessageBox.Show("No objects with a shape were found in this model.", Title); return; }

            // 2. The user confirms which groups are the finished ground and road.
            using (var window = new GroupsWindow(tree))
                if (window.ShowDialog(NavisApp.Gui.MainWindow) != DialogResult.OK) return;

            string path;
            using (var save = new SaveFileDialog { Title = "Save the result", Filter = "Zip file (*.zip)|*.zip", FileName = SafeName(Path.GetFileNameWithoutExtension(doc.FileName)) + " - federated reader.zip" })
            {
                if (save.ShowDialog(NavisApp.Gui.MainWindow) != DialogResult.OK) return;
                path = save.FileName;
            }

            // 3. Shapes: every ticked group in full, plus a few samples of poles, covers and pipes.
            clock.Restart();
            var ground = tree.Groups.Where(g => g.ReadShape).SelectMany(g => g.Objects).ToList();
            var samples = tree.Groups.Where(g => !g.ReadShape && g.Kind != Kinds.Other && g.Kind != Kinds.Ground).GroupBy(g => g.Kind)
                .SelectMany(k => k.OrderByDescending(g => g.Objects.Count).Take(SampledGroupsPerKind)).SelectMany(g => g.Objects.Take(SamplesPerGroup));
            var wanted = samples.Concat(ground).ToList();   // samples first: they are small, and ground may reach the limit
            var origin = Origin(tree);
            var temp = Path.GetTempFileName();
            try
            {
                ShapeWriter shapes;
                using (var stream = new FileStream(temp, FileMode.Create))
                using (shapes = new ShapeWriter(stream, origin[0], origin[1], origin[2], TriangleLimit))
                {
                    WithProgress("Reading the road and ground shapes...", p =>
                    {
                        var reader = new NavisShapes(toMetres);
                        for (int i = 0; i < wanted.Count; i++)
                        {
                            var at = (double)i / wanted.Count;
                            Check(p, at);
                            shapes.Begin(wanted[i].Id);
                            var note = "";
                            if (shapes.Full) note = "Not read: the size limit was reached";
                            else
                                try { reader.Read(((NavisItem)wanted[i].Item).Item, shapes, () => Check(p, at)); }
                                catch (Exception e) when (!(e is ReadStopped)) { note = "Not fully read: " + e.Message; Log(e.ToString()); }
                            shapes.End(wanted[i].Box, note);
                        }
                    });
                }
                ResultFile.Save(path, tree, About(doc, tree, toMetres, treeSeconds, clock.Elapsed.TotalSeconds), temp, shapes, origin);
                Done(path, tree, shapes, wanted.Count);
            }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }

        private static void Done(string path, TreeReader tree, ShapeWriter shapes, int wanted)
        {
            var bad = shapes.Entries.Count(e => e.BoxDifference > 0.05);
            var text = $"Saved.\n\n{tree.ObjectCount:N0} objects in {tree.Files.Count:N0} file(s), {shapes.Entries.Count(e => e.Triangles > 0):N0} of {wanted:N0} shapes read.";
            if (shapes.Full) text += "\n\nThe road and ground shapes are larger than the limit, so some were left out. Send the file anyway.";
            if (bad > 0) text += $"\n\n{bad:N0} shape(s) don't sit where Navisworks says they should. Send the file anyway: it shows what to correct.";
            MessageBox.Show(text + "\n\nPlease send this file:\n" + path, Title);
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception) { }
        }

        private static IEnumerable<KeyValuePair<string, string>> About(Document doc, TreeReader tree, double toMetres, double treeSeconds, double shapeSeconds)
        {
            KeyValuePair<string, string> Row(string k, object v) => new KeyValuePair<string, string>(k, Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "");
            yield return Row("Reader", Version);
            yield return Row("Navisworks", NavisApp.Title + " / API " + typeof(NavisApp).Assembly.GetName().Version);
            yield return Row("Model", Path.GetFileName(doc.FileName));
            yield return Row("Units", doc.Units);
            yield return Row("Metres per unit", toMetres);
            yield return Row("Objects", tree.ObjectCount);
            yield return Row("Items that could not be read", tree.Unreadable);
            yield return Row("Seconds for names and positions", Math.Round(treeSeconds, 1));
            yield return Row("Seconds for shapes", Math.Round(shapeSeconds, 1));
            foreach (Model m in doc.Models) yield return Row("Appended file", Path.GetFileName(m.FileName) + " (from " + Path.GetFileName(m.SourceFileName) + ", " + m.Units + ")");
            foreach (var f in tree.Files) yield return Row("File in the tree", f);
        }

        /// <summary>
        /// Middle of the model, in whole metres. The median object is used, because one stray object kilometres away would pull an average off.
        /// </summary>
        private static double[] Origin(TreeReader tree)
        {
            var boxes = tree.Groups.SelectMany(g => g.Objects).Where(o => o.Box.HasValue).Select(o => o.Box!.Value).ToList();
            if (boxes.Count == 0) return new double[3];
            double Median(Func<Box, double> f) { var v = boxes.Select(f).OrderBy(x => x).ToList(); return Math.Round(v[v.Count / 2]); }
            return new[] { Median(b => (b.MinX + b.MaxX) / 2), Median(b => (b.MinY + b.MaxY) / 2), 0 };
        }

        private static void WithProgress(string text, Action<Progress> work)
        {
            var p = NavisApp.BeginProgress(text);
            try { work(p); }
            finally { NavisApp.EndProgress(); }
        }

        private static void Check(Progress p, double share) { if (!p.Update(share)) throw new ReadStopped(); }

        private static string SafeName(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "Model";
            foreach (var c in Path.GetInvalidFileNameChars()) s = s!.Replace(c, '_');
            return s!;
        }

        private static string Log(string text)
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BimChecker");
            var file = Path.Combine(folder, "navisworks-log.txt");
            try { Directory.CreateDirectory(folder); File.AppendAllText(file, DateTime.Now.ToString("s") + " " + Version + "\r\n" + text + "\r\n\r\n"); } catch (Exception) { }
            return file;
        }
    }
}
