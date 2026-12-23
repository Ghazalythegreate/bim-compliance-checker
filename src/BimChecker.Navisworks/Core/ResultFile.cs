using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace BimChecker.Navisworks.Core
{
    /// <summary>The zip the reader saves. Plain tab-separated tables, so Excel opens them and no JSON library is needed inside Navisworks.</summary>
    public static class ResultFile
    {
        public static void Save(string path, TreeReader tree, IEnumerable<KeyValuePair<string, string>> about, string? shapesFile, ShapeWriter? shapes, double[] origin)
        {
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                Table(zip, "about.tsv", new[] { "What", "Value" }, about.Select(a => new[] { a.Key, a.Value })
                    .Concat(new[] { new[] { "Origin of shapes.bin (m)", string.Join(" ", origin.Select(N)) } }));
                Table(zip, "groups.tsv", new[] { "Group", "File", "Path", "Type", "Kind guessed", "Shape asked", "Objects", "MinX", "MinY", "MinZ", "MaxX", "MaxY", "MaxZ" },
                    tree.Groups.Select(g => new[] { I(g.Id), g.File, g.Path, g.TypeName, g.Kind, g.ReadShape ? "yes" : "", I(g.Objects.Count) }.Concat(Sides(g.Box.IsNothing ? (Box?)null : g.Box)).ToArray()));
                Table(zip, "properties.tsv", new[] { "Group", "Tab", "Property", "Objects sampled with it", "Example 1", "Example 2", "Example 3" },
                    tree.Groups.SelectMany(g => g.Properties.Select(p => new[] { I(g.Id), p.Tab, p.Name, I(p.Count) }.Concat(p.Examples).ToArray())));
                Table(zip, "objects.tsv", new[] { "Object", "Group", "Name", "Hidden", "MinX", "MinY", "MinZ", "MaxX", "MaxY", "MaxZ" },
                    tree.Groups.SelectMany(g => g.Objects.Select(o => new[] { I(o.Id), I(g.Id), o.Name, o.Hidden ? "yes" : "" }.Concat(Sides(o.Box)).ToArray())));
                if (shapes != null && shapesFile != null)
                {
                    Table(zip, "shapes.tsv", new[] { "Object", "First triangle", "Triangles", "Box difference (m)", "Note" },
                        shapes.Entries.Select(e => new[] { I(e.ObjectId), e.FirstTriangle.ToString(CultureInfo.InvariantCulture), e.Triangles.ToString(CultureInfo.InvariantCulture), e.BoxDifference is double d ? N(d) : "", e.Note }));
                    zip.CreateEntryFromFile(shapesFile, "shapes.bin", CompressionLevel.Optimal);
                }
                Text(zip, "README.txt",
                    "Saved by the federated model reader (Navisworks). The model was only read, never changed, and is not included.\r\n\r\n" +
                    "groups.tsv      layers, categories and types, with a guess of what each one is\r\n" +
                    "objects.tsv     every object: name and position (metres)\r\n" +
                    "properties.tsv  the properties each group has, with up to three example values\r\n" +
                    "shapes.*        the full shape of the ground and road groups that were ticked, and a few samples of other groups\r\n");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static IEnumerable<string> Sides(Box? box) => box is Box b
            ? new[] { b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ }.Select(N) : Enumerable.Repeat("", 6);

        private static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
        private static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        private static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static void Table(ZipArchive zip, string name, string[] head, IEnumerable<string[]> rows)
        {
            using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(true));
            w.WriteLine(string.Join("\t", head));
            foreach (var r in rows) w.WriteLine(string.Join("\t", r.Select(Clean)));
        }

        private static void Text(ZipArchive zip, string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
    }
}
