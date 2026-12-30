using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using BimChecker.Navisworks.Core;
using Xunit;

public class ReaderTests
{
    sealed class Item : ITreeItem
    {
        public string Name { get; set; } = "";
        public string TypeName { get; set; } = "";
        public bool IsFile { get; set; }
        public bool IsLayer { get; set; }
        public bool IsCollection { get; set; }
        public bool IsInsert { get; set; }
        public bool IsComposite { get; set; }
        public bool HasGeometry { get; set; }
        public bool IsHidden { get; set; }
        public List<Item> Kids = new();
        public IEnumerable<ITreeItem> Children => Kids;
        public Box? Position = new Box(0, 0, 0, 1, 1, 1);
        public Box? GetBox() => Position;
        public IEnumerable<PropertyValue> GetProperties() { yield return new PropertyValue("Item", "Layer", "L-" + Name); }
    }

    static Item File_(string n, params Item[] k) => new() { Name = n, TypeName = "File", IsFile = true, Kids = k.ToList() };
    static Item Layer(string n, params Item[] k) => new() { Name = n, TypeName = "Layer", IsLayer = true, Kids = k.ToList() };
    static Item Shape(string n, string type = "Solid") => new() { Name = n, TypeName = type, HasGeometry = true };
    static Item Block(string n, params Item[] k) => new() { Name = n, TypeName = "Insert", IsInsert = true, Kids = k.ToList() };

    static TreeReader Read(Item root) { var t = new TreeReader(); t.Read(root); return t; }

    static Item Sample() => File_("Federated.nwd",
        File_("Roads.nwc", Layer("C-ROAD-FINISHED", Shape("FG", "TIN Surface"))),
        File_("Lighting.nwc", Layer("E-LITE-POLE", Block("LP-10m", Shape("a"), Shape("b")), Block("LP-10m", Shape("a"), Shape("b")))),
        File_("Storm.nwc", Layer("C-STRM-MANHOLES", new Item { Name = "MH-01", TypeName = "Structure", IsComposite = true, Kids = { Shape("x") } }, Shape("P-01", "Pipe"))));

    [Fact]
    public void Groups_objects_by_nested_file_layer_and_type()
    {
        var t = Read(Sample());
        Assert.Equal(new[] { "Federated.nwd", "Roads.nwc", "Lighting.nwc", "Storm.nwc" }, t.Files);
        Assert.Equal(5, t.ObjectCount);
        var poles = t.Groups.Single(g => g.File == "Lighting.nwc");
        Assert.Equal(2, poles.Objects.Count);               // a block is one pole, not its solids
        Assert.Equal("E-LITE-POLE", poles.Path);
        Assert.Equal(Kinds.Pole, poles.Kind);
        Assert.Equal(new[] { "Roads.nwc" }, t.Groups.Where(g => g.ReadShape).Select(g => g.File));
    }

    [Fact]
    public void An_attached_drawing_is_opened_not_counted_as_one_object()
    {
        var t = Read(File_("A.dwg", Block("xref", Layer("ROAD", Shape("1"), Shape("2")))));
        Assert.Equal(2, t.ObjectCount);
        Assert.Equal("xref > ROAD", t.Groups.Single().Path);
    }

    [Theory]
    [InlineData("C-ROAD-FINISHED", "TIN Surface", Kinds.Ground)]
    [InlineData("Manholes", "TIN Surface", Kinds.Ground)]
    [InlineData("C-ROAD-LIGHTING", "Insert", Kinds.Pole)]
    [InlineData("Level 1 > Toposolids", "Solid", Kinds.Ground)]
    [InlineData("C-STRM-MH", "Structure", Kinds.Cover)]
    [InlineData("WaterPipes", "Solid", Kinds.Buried)]
    [InlineData("Structural Columns", "Solid", Kinds.Other)]
    [InlineData("BROADCAST", "Solid", Kinds.Other)]
    [InlineData("Design Assignment", "Solid", Kinds.Other)]
    public void Guesses_kind_from_whole_words(string path, string type, string kind) => Assert.Equal(kind, Kinds.Guess(path, type));

    [Fact]
    public void Matrix_rotates_then_moves_then_scales()
    {
        // 90 degrees about z, then a move of 10, 20, 30 (row vectors), millimetres to metres.
        var m = new double[] { 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 10, 20, 30, 1 };
        var r = new double[3];
        Matrix.Apply(m, 1, 2, 3, 0.001, r, 0);
        Assert.Equal(new[] { 0.008, 0.021, 0.033 }, r.Select(v => Math.Round(v, 9)));
    }

    [Fact]
    public void Shapes_keep_precision_at_map_coordinates_and_report_a_wrong_position()
    {
        var s = new MemoryStream();
        var w = new ShapeWriter(s, 500000, 2700000, 0, 2);
        var tri = new[] { 500000.123, 2700000.456, 12.5, 500001, 2700000.456, 12.5, 500000.123, 2700001, 12.75 };
        var right = new Box(500000.123, 2700000.456, 12.5, 500001, 2700001, 12.75);
        w.Begin(1); w.Triangle(tri); w.End(right);
        w.Begin(2); w.Triangle(tri); w.Triangle(tri); w.End(new Box(500000.123, 2700000.456, 2.5, 500001, 2700001, 12.75));
        Assert.Equal(0.123f, BitConverter.ToSingle(s.ToArray(), 0), 4);
        Assert.Equal(0, w.Entries[0].BoxDifference!.Value, 6);
        Assert.Equal(10, w.Entries[1].BoxDifference!.Value, 6);
        Assert.Contains("limit", w.Entries[1].Note);
        Assert.Equal(2, w.Triangles);
        Assert.Equal(72, s.Length);
    }

    [Fact]
    public void Saves_a_zip_whose_tables_line_up()
    {
        var t = Read(Sample());
        var dir = Directory.CreateTempSubdirectory().FullName;
        var bin = Path.Combine(dir, "s.bin");
        ShapeWriter w;
        using (w = new ShapeWriter(File.Create(bin), 0, 0, 0, 100)) { w.Begin(1); w.Triangle(new double[9]); w.End(null); }
        var zipPath = Path.Combine(dir, "r.zip");
        ResultFile.Save(zipPath, t, new[] { new KeyValuePair<string, string>("Model", "a\tb") }, bin, w, new double[3]);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var e in zip.Entries.Where(e => e.Name.EndsWith(".tsv") && e.Name != "properties.tsv"))
        {
            var lines = new StreamReader(e.Open()).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(lines.Length > 1, e.Name);
            Assert.Single(lines.Select(l => l.Count(c => c == '\t')).Distinct());
        }
        Assert.Equal(36, zip.GetEntry("shapes.bin")!.Length);
        Assert.NotNull(zip.GetEntry("properties.tsv"));
    }

    [Fact]
    public void Stopping_stops()
    {
        var root = File_("A", Layer("L", Enumerable.Range(0, 500).Select(i => Shape("" + i)).ToArray()));
        Assert.Throws<ReadStopped>(() => new TreeReader(_ => throw new ReadStopped()).Read(root));
    }
}
