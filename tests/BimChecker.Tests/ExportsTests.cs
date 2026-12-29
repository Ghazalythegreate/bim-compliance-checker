using System.IO.Compression;
using System.Text;
using BimChecker.Core.Exports;

namespace BimChecker.Tests;

public class ExportsTests
{
    // ---------------- IFC ----------------

    /// <summary>The GlobalId Civil 3D writes: a fixed first half, the handle in the second.</summary>
    internal static string Guid(ulong handle, ulong high = 0x89dcce7c33018f66)
    {
        const string a = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
        var c = new char[22];
        var v = ((System.Numerics.BigInteger)high << 64) | handle;
        for (int i = 21; i >= 0; i--) { c[i] = a[(int)(v & 63)]; v >>= 6; }
        return new string(c);
    }

    internal static string Ifc(string body, string schema = "IFC2X3", string unit = "#5= IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);") => $"""
        ISO-10303-21;
        HEADER;
        /* a comment; with a semicolon */
        FILE_DESCRIPTION(('ViewDefinition [CoordinationView_V2.0]'),'2;1');
        FILE_NAME($,'2026-12-19T15:59:45',('X'),('',''),'EDMsix','Autodesk Civil 3D 2024','');
        FILE_SCHEMA(('{schema}'));
        ENDSEC;
        DATA;
        {unit}
        #6= IFCUNITASSIGNMENT((#5));
        #10= IFCCARTESIANPOINT((0.,0.,0.));
        #11= IFCAXIS2PLACEMENT3D(#10,$,$);
        #12= IFCLOCALPLACEMENT($,#11);
        {body}
        ENDSEC;
        END-ISO-10303-21;
        """;

    /// <summary>A box as a faceted brep with two faces (enough for its points), placed by #place.</summary>
    internal static string Box(int id, ulong handle, string place, double x1, double y1, double z1, double x2, double y2, double z2, string name = "BUILDINGELEMENTPROXY(1)")
    {
        FormattableString s = $"""
            #{id}= IFCBUILDINGELEMENTPROXY('{Guid(handle)}',$,'{name}',$,$,{place},#{id + 1},$,$);
            #{id + 1}= IFCPRODUCTDEFINITIONSHAPE($,$,(#{id + 2}));
            #{id + 2}= IFCSHAPEREPRESENTATION($,'Body','Brep',(#{id + 3}));
            #{id + 3}= IFCFACETEDBREP(#{id + 4});
            #{id + 4}= IFCCLOSEDSHELL((#{id + 5}));
            #{id + 5}= IFCFACE((#{id + 6}));
            #{id + 6}= IFCFACEOUTERBOUND(#{id + 7},.T.);
            #{id + 7}= IFCPOLYLOOP((#{id + 8},#{id + 9}));
            #{id + 8}= IFCCARTESIANPOINT(({x1:0.0###},{y1:0.0###},{z1:0.0###}));
            #{id + 9}= IFCCARTESIANPOINT(({x2:0.0###},{y2:0.0###},{z2:0.0###}));
            """;
        return FormattableString.Invariant(s);
    }

    /// <summary>A straight round pipe as Civil 3D exports it: a faceted body whose points are two rings of 12, one at each end.</summary>
    internal static string Pipe(int id, ulong handle, string place, double[] a, double[] b, double radius, double[]? extra = null)
    {
        var points = Rings(a, b, radius);
        if (extra is not null) points.Add(extra);
        var sb = new StringBuilder();
        sb.AppendLine($"#{id}= IFCBUILDINGELEMENTPROXY('{Guid(handle)}',$,'BUILDINGELEMENTPROXY(1)',$,$,{place},#{id + 1},$,$);");
        sb.AppendLine($"#{id + 1}= IFCPRODUCTDEFINITIONSHAPE($,$,(#{id + 2}));");
        sb.AppendLine($"#{id + 2}= IFCSHAPEREPRESENTATION($,'Body','Brep',(#{id + 3}));");
        sb.AppendLine($"#{id + 3}= IFCFACETEDBREP(#{id + 4});");
        sb.AppendLine($"#{id + 4}= IFCCLOSEDSHELL((#{id + 5}));");
        sb.AppendLine($"#{id + 5}= IFCFACE((#{id + 6}));");
        sb.AppendLine($"#{id + 6}= IFCFACEOUTERBOUND(#{id + 7},.T.);");
        sb.AppendLine($"#{id + 7}= IFCPOLYLOOP(({string.Join(",", points.Select((_, i) => "#" + (id + 8 + i)))}));");
        for (int i = 0; i < points.Count; i++)
            sb.AppendLine(FormattableString.Invariant($"#{id + 8 + i}= IFCCARTESIANPOINT(({points[i][0]:0.0#####},{points[i][1]:0.0#####},{points[i][2]:0.0#####}));"));
        return sb.ToString().TrimEnd();
    }

    internal static List<double[]> Rings(double[] a, double[] b, double radius, int n = 12)
    {
        double[] d = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
        double len = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        d = [d[0] / len, d[1] / len, d[2] / len];
        // Two directions square to the pipe.
        double[] up = Math.Abs(d[2]) < 0.9 ? [0, 0, 1] : [1, 0, 0];
        double[] u = [d[1] * up[2] - d[2] * up[1], d[2] * up[0] - d[0] * up[2], d[0] * up[1] - d[1] * up[0]];
        double ul = Math.Sqrt(u[0] * u[0] + u[1] * u[1] + u[2] * u[2]);
        u = [u[0] / ul, u[1] / ul, u[2] / ul];
        double[] v = [d[1] * u[2] - d[2] * u[1], d[2] * u[0] - d[0] * u[2], d[0] * u[1] - d[1] * u[0]];
        var points = new List<double[]>();
        foreach (var c in new[] { a, b })
            for (int i = 0; i < n; i++)
            {
                double t = 2 * Math.PI * i / n, cs = Math.Cos(t) * radius, sn = Math.Sin(t) * radius;
                points.Add([c[0] + u[0] * cs + v[0] * sn, c[1] + u[1] * cs + v[1] * sn, c[2] + u[2] * cs + v[2] * sn]);
            }
        return points;
    }

    [Fact]
    public void A_straight_pipe_is_measured_on_its_body()
    {
        var v = PipeBody.Measure(Rings([247881.805, 2714422.111, 0.639], [247875.763, 2714390.535, 0.604], 0.625))!;
        var (s, e) = v.Start![1] > v.End![1] ? (v.Start, v.End) : (v.End, v.Start);
        Assert.Equal(247881.805, s[0], 4); Assert.Equal(2714422.111, s[1], 4); Assert.Equal(0.639, s[2], 4);
        Assert.Equal(247875.763, e[0], 4); Assert.Equal(2714390.535, e[1], 4); Assert.Equal(0.604, e[2], 4);
        Assert.Equal(1.25, v.Outer!.Value, 4);
    }

    [Fact]
    public void A_pipe_shorter_than_it_is_wide_is_still_measured_along_its_own_line()
    {
        var v = PipeBody.Measure(Rings([10, 20, 1], [10.3, 20, 1], 0.8))!;
        Assert.Equal(0.3, Math.Abs(v.End![0] - v.Start![0]), 6);
        Assert.Equal(1.6, v.Outer!.Value, 6);
    }

    [Fact]
    public void A_body_that_is_not_a_straight_pipe_is_not_measured()
    {
        // A point in the middle (a bend, a step): nothing is concluded.
        var bent = Rings([0, 0, 0], [10, 0, 0], 0.5);
        bent.Add([5, 0, 0.9]);
        Assert.Null(PipeBody.Measure(bent));
        // Ends that are not flat.
        var skew = Rings([0, 0, 0], [10, 0, 0], 0.5);
        skew[3] = [skew[3][0] + 0.2, skew[3][1], skew[3][2]];
        Assert.Null(PipeBody.Measure(skew));
        // Too few points to be a body.
        Assert.Null(PipeBody.Measure([[0, 0, 0], [1, 0, 0]]));
    }

    [Fact]
    public void Ifc_pipe_gives_its_ends_and_outer_size_and_a_placed_structure_its_position()
    {
        var body = """
            #30= IFCCARTESIANPOINT((500.,600.,0.));
            #33= IFCAXIS2PLACEMENT3D(#30,$,$);
            #34= IFCLOCALPLACEMENT($,#33);
            """ + "\n" + Pipe(100, 0xA1, "#12", [10, 20, 1.5], [14, 28, 1.4], 0.3) + "\n" + Box(200, 0xA2, "#34", -1, -1, 0, 1, 1, 3) + "\n" + Pipe(300, 0xA3, "#12", [0, 0, 0], [5, 0, 0], 0.3, [2.5, 0, 0.5]);
        var f = IfcExportReader.ReadText(Ifc(body));
        var p = f.Objects.Single(o => o.Handle == "A1").Values!;
        Assert.True(p.IsPipe);
        Assert.Equal(0.6, p.Outer!.Value, 5);
        Assert.Equal(10, Math.Min(p.Start![0], p.End![0]), 5);
        Assert.Equal(1.4, Math.Min(p.Start[2], p.End![2]), 5);
        var s = f.Objects.Single(o => o.Handle == "A2").Values!;
        Assert.False(s.IsPipe);
        Assert.Equal([500, 600], s.At);
        // The third body has a point in its middle: it is there, but nothing was measured on it.
        Assert.Null(f.Objects.Single(o => o.Handle == "A3").Values);
    }

    [Fact]
    public void Ifc_gives_handles_boxes_layer_schema_and_date()
    {
        var text = Ifc(Box(100, 0x52FF698, "#12", 10, 20, 1, 14, 28, 2) + "\n" + Box(200, 0x52FF69B, "#12", 0, 0, 0, 1, 1, 1, "MH; 'odd' name") +
                       "\n#300= IFCPRESENTATIONLAYERWITHSTYLE('C-STRM-PIPE',$,(#102),$,.U.,.U.,.U.,());");
        var f = IfcExportReader.ReadText(text.Replace("'MH; 'odd' name'", "'MH; ''odd'' name'"));
        Assert.Null(f.Error);
        Assert.Equal("IFC2X3", f.Schema);
        Assert.Equal(new DateTime(2026, 12, 19, 15, 59, 45), f.MadeAt);
        Assert.True(f.HasHandles);
        Assert.Equal(2, f.Objects.Count);
        var o = f.Objects[0];
        Assert.Equal("52FF698", o.Handle);
        Assert.Null(o.Name);                       // "BUILDINGELEMENTPROXY(1)" is no name
        Assert.Equal("C-STRM-PIPE", o.Layer);
        Assert.Equal([10, 20, 1], o.Min);
        Assert.Equal([14, 28, 2], o.Max);
        Assert.True(o.ExactBox);
        Assert.False(o.Flat);
        Assert.Equal("MH; 'odd' name", f.Objects[1].Name);
    }

    [Fact]
    public void Ifc_placement_is_applied_with_its_rotation_and_parent()
    {
        // The object's own placement: origin (100, 200, 5), x axis pointing north; under a parent moved by (1000, 0, 0).
        var body = """
            #20= IFCCARTESIANPOINT((1000.,0.,0.));
            #21= IFCAXIS2PLACEMENT3D(#20,$,$);
            #22= IFCLOCALPLACEMENT($,#21);
            #30= IFCCARTESIANPOINT((100.,200.,5.));
            #31= IFCDIRECTION((0.,0.,1.));
            #32= IFCDIRECTION((0.,1.,0.));
            #33= IFCAXIS2PLACEMENT3D(#30,#31,#32);
            #34= IFCLOCALPLACEMENT(#22,#33);
            """ + "\n" + Box(100, 0xA1, "#34", 0, 0, 0, 2, 1, 3) + "\n" + Box(200, 0xA2, "#12", 0, 0, 0, 1, 1, 1);
        var o = IfcExportReader.ReadText(Ifc(body)).Objects[0];
        // local (2, 1, 3): x goes north, y goes west -> world (1100 - 1, 200 + 2, 5 + 3)
        Assert.Equal(1099, o.Min![0], 6); Assert.Equal(200, o.Min[1], 6); Assert.Equal(5, o.Min[2], 6);
        Assert.Equal(1100, o.Max![0], 6); Assert.Equal(202, o.Max[1], 6); Assert.Equal(8, o.Max[2], 6);
    }

    [Fact]
    public void Ifc_in_millimetres_is_read_in_metres()
    {
        var f = IfcExportReader.ReadText(Ifc(Box(100, 0xA1, "#12", 1000, 2000, 0, 3000, 2500, 500) + "\n" + Box(200, 0xA2, "#12", 0, 0, 0, 1, 1, 1), unit: "#5= IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);"));
        Assert.Equal([1, 2, 0], f.Objects[0].Min);
        Assert.Equal([3, 2.5, 0.5], f.Objects[0].Max);
    }

    [Fact]
    public void Ifc_flat_shape_is_a_2d_object()
    {
        var f = IfcExportReader.ReadText(Ifc(Box(100, 0xA1, "#12", 0, 0, 0, 0.5, 0.2, 0) + "\n" + Box(200, 0xA2, "#12", 0, 0, 0, 1, 1, 1)));
        Assert.True(f.Objects[0].Flat);
        Assert.False(f.Objects[1].Flat);
    }

    [Fact]
    public void Ifc_from_another_program_has_no_handles()
    {
        var text = Ifc(Box(100, 0xA1, "#12", 0, 0, 0, 1, 1, 1) + "\n" + Box(200, 0xA2, "#12", 5, 5, 0, 6, 6, 1)).Replace(Guid(0xA2), "3cUkl32yn9qRSPvBJVyWYp");
        var f = IfcExportReader.ReadText(text);
        Assert.False(f.HasHandles);
        Assert.All(f.Objects, o => Assert.Null(o.Handle));
        Assert.True(f.HasBoxes);
    }

    [Fact]
    public void Not_an_ifc_is_refused()
    {
        Assert.NotNull(IfcExportReader.ReadText("PK\u0003\u0004 zipped").Error);
    }

    // ---------------- NWC ----------------

    internal static byte[] Zlib(byte[] raw)
    {
        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(raw);
        return ms.ToArray();
    }

    /// <summary>
    /// Builds the inside of an NWC block the way Civil 3D's export writes it: each property as its number, its name the
    /// first time, a type and the value (text, or a number on an 8 byte boundary), and each object closed by its handle.
    /// </summary>
    internal sealed class Nwc
    {
        private readonly MemoryStream _ms = new();
        private readonly Dictionary<string, uint> _ids = [];
        private void U(uint v) => _ms.Write(BitConverter.GetBytes(v));
        private void S(string s) { var b = Encoding.ASCII.GetBytes(s); U((uint)b.Length); _ms.Write(b); while (_ms.Length % 4 != 0) _ms.WriteByte(0); }

        private void Name(string name)
        {
            if (_ids.TryGetValue(name, out uint id)) { U(1); U(id); return; }
            id = (uint)(100 + _ids.Count);
            _ids[name] = id;
            U(id); U(0x34); S(name); S("AeccMetaDataAttributeId:" + id + "\0");
        }

        public Nwc Text(string name, string value) { Name(name); U(4); S(value); return this; }
        public Nwc Number(string name, double value) { Name(name); U(1); if (_ms.Length % 8 != 0) U(0); _ms.Write(BitConverter.GetBytes(value)); return this; }

        public Nwc Handle(ulong handle, bool padded = false)
        {
            _ms.Write([0xff, 0xff, 0xff, 0xff, 1, 0, 0, 0, 0x73, 0, 0, 0, 0, 0, 0, 1]);
            if (padded) U(0);
            _ms.Write(BitConverter.GetBytes(handle));
            U(0x56);
            return this;
        }

        public Nwc Object(string cls, ulong handle, bool padded = false) => (cls.Length > 0 ? Text("Information:General Object Type", cls) : this).Handle(handle, padded);

        public Nwc Pipe(ulong handle, string name, string layer, double x1, double y1, double z1, double x2, double y2, double z2, string outer, string inner, string size) =>
            Text("Information:Name", name).Text("General:Layer name", layer).Text("Information:General Object Type", "AeccDbPipe").Text("General:Part Size Name", size)
                .Text("Geometry:Start Point", FormattableString.Invariant($"({x1:0.0000}m,{y1:0.0000}m,{z1:0.0000}m)")).Text("Geometry:End Point", FormattableString.Invariant($"({x2:0.0000}m,{y2:0.0000}m,{z2:0.0000}m)"))
                .Number("Geometry:Pipe Start Easting", x1).Number("Geometry:Pipe Start Northing", y1).Number("Geometry:Start Centerline Elevation", z1)
                .Number("Geometry:Pipe End Easting", x2).Number("Geometry:Pipe End Northing", y2).Number("Geometry:End Centerline Elevation", z2)
                .Text("General:Outer Diameter or Width", outer).Text("General:Inner Diameter or Width", inner).Handle(handle);

        public Nwc Structure(ulong handle, string name, string layer, double x, double y, double rim, double sump, string size) =>
            Text("Information:Name", name).Text("General:Layer name", layer).Text("Information:General Object Type", "AeccDbStructure").Text("General:Part Size Name", size)
                .Number("Geometry:Structure Easting", x).Number("Geometry:Structure Northing", y)
                .Number("Insertion Rim Behavior:Insertion Rim Elevation", rim).Number("Sump Behavior:Sump Elevation", sump).Handle(handle, true);

        public byte[] Raw() => _ms.ToArray();
        public byte[] File() => Encoding.ASCII.GetBytes("#LcUStream-V1.1 binary\n").Concat(Zlib(Raw())).ToArray();
    }

    [Fact]
    public void Nwc_handles_are_read_from_its_packed_blocks()
    {
        var a = new Nwc().Object("AeccDbPipe", 0x52FF698).Object("AeccDbStructure", 0x5301FA7, true).Raw();
        // a layer has a handle but no class: it is not an object
        var b = new Nwc().Object("", 0x4A9).Object("AcDb3dSolid", 0x77).Raw();
        var file = Encoding.ASCII.GetBytes("#LcUStream-V1.1 binary\n").Concat(Zlib(a)).Concat(new byte[] { 1, 2, 0x78, 3 }).Concat(Zlib(b)).ToArray();
        var f = NwcExportReader.Read(file);
        Assert.Null(f.Error);
        Assert.True(f.HasHandles);
        Assert.Equal(["52FF698", "5301FA7", "77"], f.Objects.Select(o => o.Handle));
        Assert.Equal(["AeccDbPipe", "AeccDbStructure", "AcDb3dSolid"], f.Objects.Select(o => o.Type));
        Assert.All(f.Objects, o => Assert.Null(o.Values));
    }

    [Fact]
    public void Nwc_gives_the_values_civil_3d_wrote_for_pipes_and_structures()
    {
        var f = NwcExportReader.Read(new Nwc()
            .Pipe(0xA1, "CO-01", "C-STRM-PIPE", 247897.5866, 2714466.209, 3.109, 247900.25, 2714470.5, 3.05, "1600.000mm", "1350.000mm", "JCB-P-Hsr_Conc-Pipe_1350")
            .Structure(0xA2, "MH-01", "C-STRM-STRC", 247900.25, 2714470.5, 6.2, 2.9, "Hsr_Drainage-MH-Type_2")
            .Pipe(0xA3, "CO-02", "C-STRM-PIPE", 1, 2, 3, 4, 5, 6, "0.870m", "0.750m", "750").File());
        Assert.Null(f.Error);
        Assert.Equal(3, f.Objects.Count);
        var p = f.Objects[0];
        Assert.Equal(("A1", "AeccDbPipe", "CO-01", "C-STRM-PIPE"), (p.Handle, p.Type, p.Name, p.Layer));
        Assert.Equal([247897.5866, 2714466.209, 3.109], p.Values!.Start);
        Assert.Equal([247900.25, 2714470.5, 3.05], p.Values.End);
        Assert.Equal(1.6, p.Values.Outer!.Value, 9);
        Assert.Equal(1.35, p.Values.Inner!.Value, 9);
        Assert.Equal("JCB-P-Hsr_Conc-Pipe_1350", p.Values.PartSize);
        var s = f.Objects[1];
        Assert.Equal(("A2", "MH-01"), (s.Handle, s.Name));
        Assert.Equal([247900.25, 2714470.5], s.Values!.At);
        Assert.Equal((6.2, 2.9), (s.Values.Rim, s.Values.Sump));
        // Properties written the second time carry no name, only their number; sizes in metres are read too.
        var q = f.Objects[2];
        Assert.Equal(("CO-02", "C-STRM-PIPE"), (q.Name, q.Layer));
        Assert.Equal([4, 5, 6], q.Values!.End);
        Assert.Equal(0.87, q.Values.Outer!.Value, 9);
    }

    [Theory]
    [InlineData("1600.000mm", 1.6)]
    [InlineData("0.870m", 0.87)]
    [InlineData("12.5cm", 0.125)]
    [InlineData("2ft", 0.6096)]
    public void Nwc_lengths_are_read_in_metres(string text, double metres) => Assert.Equal(metres, NwcExportReader.Length(text)!.Value, 9);

    [Fact]
    public void Nwc_length_in_an_unknown_unit_is_not_guessed() => Assert.Null(NwcExportReader.Length("3 furlongs"));

    internal static byte[] HandleRecord(string cls, ulong handle, bool padded) => new Nwc().Object(cls, handle, padded).Raw();

    [Fact]
    public void Nwc_that_is_not_understood_is_refused()
    {
        Assert.NotNull(NwcExportReader.Read(Encoding.ASCII.GetBytes("not an nwc at all, just text")).Error);
        Assert.NotNull(NwcExportReader.Read(Zlib(Encoding.ASCII.GetBytes("packed, but with no object ids inside"))).Error);
    }

    // ---------------- comparison ----------------

    /// <summary>A pipe 10 m long from (x, 0) at level 1, or a structure at (x, 0) with rim 3 and sump 0; anything else has no values.</summary>
    private static PartValues? V(bool pipe, bool structure, double x) => pipe
        ? new PartValues { Start = [x, 0, 1], End = [x + 10, 0, 1], Outer = 0.6, Inner = 0.5, PartSize = "500 mm Concrete Pipe" }
        : structure ? new PartValues { At = [x, 0], Rim = 3, Sump = 0, PartSize = "MH Type 2" } : null;

    private static ModelObject M(string handle, string cls, double x = 0, string? layer = null, bool hidden = false, string? name = null, bool structure = false) => new()
    {
        Handle = handle, Class = cls, Layer = layer, Name = name, Hidden = hidden, HiddenWhy = hidden ? $"layer {layer} is frozen" : null,
        Min = [x, 0, 0], Max = [x + 10, 0, 0], Slack = 0.5, Values = V(cls == "AECC_PIPE", cls == "AECC_STRUCTURE", x),
    };

    /// <summary>The same object as an export holds it; an IFC measures only a pipe's ends and outer size and a structure's position.</summary>
    private static ExportObject E(string handle, double x = 0, string type = "IFCBUILDINGELEMENTPROXY", bool structure = false)
    {
        var v = V(!structure, structure, x)!;
        if (type.StartsWith("IFC", StringComparison.Ordinal)) { v.Inner = null; v.PartSize = null; v.Rim = null; v.Sump = null; }
        return new ExportObject { Handle = handle, Type = type, Min = [x - 0.4, -0.4, -0.4], Max = [x + 10.4, 0.4, 0.4], ExactBox = true, Values = v };
    }

    private static ExportObject N(string handle, double x = 0, bool structure = false) => E(handle, x, structure ? "AeccDbStructure" : "AeccDbPipe", structure);

    private static ExportFile File(string kind, params ExportObject[] objects) => new() { Kind = kind, Path = "m." + kind.ToLowerInvariant(), HasHandles = true, HasBoxes = kind == "IFC", Objects = [.. objects] };

    [Fact]
    public void Same_objects_in_the_same_place_give_no_findings()
    {
        var model = new[] { M("A1", "AECC_PIPE"), M("A2", "AECC_STRUCTURE", 50), M("L1", "LAYER") };
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("A2", 50, structure: true)), File("NWC", N("A1"), N("A2", 50, true), new ExportObject { Handle = "L1" }));
        Assert.Empty(r.Findings);
        Assert.Equal(2, r.ModelObjects);
        Assert.Equal(2, r.Found["IFC"]);
        Assert.Equal(2, r.Placed["IFC"]);
        Assert.Equal(2, r.Placed["NWC"]);
        Assert.Equal(["NWC: checked on 1 pipe (both ends, levels, outer size, inner size, part size); 1 structure (position, rim level, sump level, part size).",
            "IFC: checked on 1 pipe (both ends, levels, outer size); 1 structure (position)."], r.Coverage());
    }

    [Fact]
    public void Missing_extra_and_moved_are_told_apart()
    {
        var model = new[] { M("A1", "AECC_PIPE", layer: "C-STRM-PIPE"), M("A2", "AECC_PIPE", 50), M("A3", "AECC_PIPE", 100, "C-STRM-EXST", hidden: true) };
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1", 3), E("B9", 500)), null);
        var kinds = r.Findings.Select(f => f.Export + " " + f.Kind + " " + f.Handle).ToList();
        Assert.Equal(["NWC no-file ", "IFC missing A2", "IFC missing A3", "IFC moved A1", "IFC extra B9"], kinds);
        Assert.Contains("layer C-STRM-EXST is frozen", r.Findings[2].Text);
        Assert.Equal("Pipe on layer C-STRM-PIPE (id A1) is not the same in the IFC as in the model: its start is 3.00 m away in plan (model E 0.000, N 0.000; IFC E 3.000, N 0.000); its end is 3.00 m away in plan (model E 10.000, N 0.000; IFC E 13.000, N 0.000).", r.Findings[3].Text);
        // One row per fact, each with why and what to do (10.6).
        var rows = r.Rows();
        Assert.Equal(["moved", "missing", "missing", "extra", "no-file"], rows.Select(x => x.Kind));
        var hidden = Assert.Single(rows, x => x.Handles.Contains("A3"));
        Assert.EndsWith("the export takes only what is shown. Show it and export again.", hidden.Text);
        var missing = Assert.Single(rows, x => x.Handles.Contains("A2"));
        Assert.Contains("is in the model but not in the IFC. Either it was added to the model after the export was made, or it was left out when exporting. Export again and check that it is there.", missing.Text);
        Assert.Equal("IFC", missing.SeenIn);
        Assert.EndsWith("If the model is right, export the IFC again from it.", Assert.Single(rows, x => x.Kind == "moved").Text);
    }

    [Fact]
    public void Within_the_tolerance_is_not_moved()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1", 0.004)), File("NWC", N("A1")));
        Assert.Empty(r.Findings);
        r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1", 0.02)), File("NWC", N("A1")));
        Assert.Equal(ExportFinding.Moved, Assert.Single(r.Findings).Kind);
    }

    [Fact]
    public void Each_value_that_differs_is_said_with_both_numbers()
    {
        var pipe = N("A1");
        pipe.Values!.End![2] = 0.95; pipe.Values.Outer = 0.65; pipe.Values.Inner = 0.55; pipe.Values.PartSize = "550 mm Concrete Pipe";
        pipe.Name = "CO-2"; pipe.Layer = "C-STRM-PIPE";
        var mh = N("A2", 50, true);
        mh.Values!.Rim = 3.25; mh.Values.Sump = -0.1;
        var mp = M("A1", "AECC_PIPE", layer: "C-STRM-EXST"); mp.Name = "CO-1";
        var r = ExportMatch.Compare([mp, M("A2", "AECC_STRUCTURE", 50)], null, null, File("NWC", pipe, mh));
        var f = r.Findings.Where(x => x.Kind == ExportFinding.Moved).ToList();
        Assert.Equal(2, f.Count);
        Assert.Equal("Pipe CO-1 on layer C-STRM-EXST (id A1) is not the same in the NWC as in the model: its end level is 1.000 in the model and 0.950 in the NWC; " +
            "its outer size is 600 mm in the model and 650 mm in the NWC; its inner size is 500 mm in the model and 550 mm in the NWC; " +
            "its part size is \"500 mm Concrete Pipe\" in the model and \"550 mm Concrete Pipe\" in the NWC; its name is \"CO-1\" in the model and \"CO-2\" in the NWC; " +
            "its layer is \"C-STRM-EXST\" in the model and \"C-STRM-PIPE\" in the NWC.", f[0].Text);
        Assert.Equal("Structure (id A2) is not the same in the NWC as in the model: its rim level is 3.000 in the model and 3.250 in the NWC; its sump level is 0.000 in the model and -0.100 in the NWC.", f[1].Text);
        Assert.Contains("level 1.000", f[0].ModelBox);
        Assert.Contains("level 0.950", f[0].ExportBox);
    }

    [Fact]
    public void What_cannot_be_measured_is_said_as_not_checked_never_as_fine()
    {
        // A pressure pipe and a solid have no values to compare; a pipe whose IFC body could not be measured neither.
        var bare = E("A3"); bare.Values = null;
        var model = new[] { M("A1", "AECC_PIPE"), M("P1", "AECC_PRESSURE_PIPE"), M("D1", "3DSOLID"), M("A3", "AECC_PIPE", 100) };
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("P1"), E("D1"), bare), null);
        Assert.DoesNotContain(r.Findings, f => f.Kind == ExportFinding.Moved);
        Assert.Equal(4, r.Found["IFC"]);
        Assert.Equal(1, r.Placed["IFC"]);
        var line = Assert.Single(r.Coverage());
        Assert.StartsWith("IFC: checked on 1 pipe (both ends, levels, outer size). There, but not checked: ", line);
        Assert.Contains("1 pressure pipe", line);
        Assert.Contains("1 pipe", line.Substring(line.IndexOf("There,")));
        Assert.Contains("1 3D solid", line);
    }

    [Fact]
    public void A_pipe_that_still_ends_at_a_deleted_structure_says_so()
    {
        // The model's pipe was made 5 m longer at its start; the export still starts at a manhole that was deleted.
        var mp = M("A1", "AECC_PIPE"); mp.Values!.Start = [-5, 0, 1];
        var gone = N("B9", 0, true); gone.Name = "MH-19";
        var r = ExportMatch.Compare([mp], null, null, File("NWC", N("A1"), gone));
        var f = Assert.Single(r.Findings, x => x.Kind == ExportFinding.Moved);
        Assert.Contains("it is 15.00 m long in the model and 10.00 m in the NWC", f.Text);
        Assert.EndsWith("In the NWC it still ends at structure MH-19 (id B9), which is no longer in the model.", f.Text);
    }

    [Fact]
    public void Only_3D_is_compared_and_a_surface_in_a_network_model_is_named()
    {
        var model = new[] { M("A1", "AECC_PIPE"), M("S1", "AECC_TIN_SURFACE"), M("P1", "LWPOLYLINE"), M("Q1", "AECC_SUBASSEMBLY"), M("T1", "AECC_PIPE_LABEL") };
        var flat = E("F9"); flat.Flat = true;
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("S1"), E("P1"), E("Q1"), flat), File("NWC", new ExportObject { Handle = "A1" }, new ExportObject { Handle = "T1" }));
        // The polyline, the subassembly, the label and a 2D object that is not in the model: nothing is said about them.
        Assert.Equal(["IFC surface S1"], r.Findings.Select(f => f.Export + " " + f.Kind + " " + f.Handle));
        Assert.EndsWith("is in the IFC. A network model is submitted without surfaces: remove it from the model and export again.", Assert.Single(r.Lines()));
        Assert.Equal(1, r.ModelObjects);
    }

    [Fact]
    public void An_object_wrong_in_both_exports_is_one_line()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1"), E("B9", 500, structure: true)), File("NWC", N("A1"), N("B9", 500, true)));
        var line = Assert.Single(r.Lines());
        Assert.StartsWith("Structure", line);
        Assert.Contains("at E ", line);
        Assert.Contains("is in the NWC and the IFC but not in the model. It was most likely deleted from the model after the export was made. Export the NWC and the IFC again from the current model.", line);
        Assert.Equal("NWC and IFC", Assert.Single(r.Rows()).SeenIn);
    }

    [Fact]
    public void The_window_says_which_exports_a_model_has()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "M1.nwc", "M1.IFC", "M2.ifc" };
        Assert.Equal("NWC and IFC", BimChecker.Core.Review.FolderReview.ExportsFound("x/M1.dwg", names));
        Assert.Equal("IFC only", BimChecker.Core.Review.FolderReview.ExportsFound("M2.dwg", names));
        Assert.Equal("", BimChecker.Core.Review.FolderReview.ExportsFound("M3.dwg", names));
    }

    /// <summary>
    /// A network is only a container (Ghazaly, 2026-12-28): the network object itself sits on layer 0 in Civil 3D, and
    /// nothing is said about it, in the model or in an export. Its parts are what is compared.
    /// </summary>
    [Theory]
    [InlineData("AECC_NETWORK")]
    [InlineData("AeccDbNetwork")]
    [InlineData("AECC_PRESSURE_PIPE_NETWORK")]
    [InlineData("AECC_PRESSUREPIPENETWORK")]
    [InlineData("AECC_PRESSURE_NETWORK")]
    [InlineData("AECC_PIPE_NETWORK")]
    [InlineData("AECC_SITE")]
    [InlineData("AECC_NETWORK_PART_CONNECTOR")]
    public void A_network_or_other_container_is_never_a_finding(string cls)
    {
        var model = new[] { M("A1", "AECC_PIPE", layer: "C-STRM-PIPE"), M("N1", cls, layer: "0") };
        // In neither export: not "missing".
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1")), File("NWC", new ExportObject { Handle = "A1" }));
        Assert.Empty(r.Findings);
        Assert.Equal(1, r.ModelObjects);
        // In both exports: not "extra", and nothing about its layer.
        r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("N1")), File("NWC", new ExportObject { Handle = "A1" }, new ExportObject { Handle = "N1", Type = "AeccDbNetwork" }));
        Assert.Empty(r.Findings);
        Assert.DoesNotContain(r.Lines(), l => l.Contains("layer 0"));
    }

    [Fact]
    public void A_part_on_layer_0_is_still_compared()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE", layer: "0")], null, File("IFC"), File("NWC", new ExportObject { Handle = "A1" }));
        Assert.Equal("Pipe on layer 0 (id A1) is in the model but missing from the IFC.", Assert.Single(r.Findings).Text);
    }

    [Fact]
    public void A_road_model_is_not_compared_yet()
    {
        var r = ExportMatch.Compare([M("C1", "AECC_CORRIDOR"), M("D1", "3DSOLID")], null, File("IFC", E("X1"), E("X2")), File("NWC", new ExportObject { Handle = "X1" }));
        Assert.Empty(r.Findings);
        Assert.Empty(r.Compared);
        Assert.Contains("road model", Assert.Single(r.Notes));
    }

    [Fact]
    public void A_surface_is_fine_in_a_model_without_networks()
    {
        var model = new[] { M("C1", "AECC_CORRIDOR"), M("S1", "AECC_TIN_SURFACE") };
        var r = ExportMatch.Compare(model, null, File("IFC", E("C1"), E("S1")), File("NWC", new ExportObject { Handle = "C1" }, new ExportObject { Handle = "S1" }));
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void Old_export_and_wrong_version_are_findings()
    {
        var ifc = File("IFC", E("A1"));
        ifc.Schema = "IFC2X3";
        ifc.MadeAt = new DateTime(2026, 12, 19, 15, 59, 0);
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], new DateTime(2026, 12, 22, 9, 45, 0), ifc, File("NWC", new ExportObject { Handle = "A1" }),
            new ExportOptions { IfcSchema = "IFC4x3", IfcSchemaSource = "BIM Execution Plan" });
        Assert.Equal([ExportFinding.Version, ExportFinding.Older], r.Findings.Select(f => f.Kind));
        Assert.Equal("The IFC is version 2x3. The project asks for IFC 4.3 (BIM Execution Plan). Export it again as IFC 4.3.", r.Findings[0].Text);
        Assert.Contains("19 Dec 2026 15:59", r.Findings[1].Text);

        ifc.Schema = "IFC4X3_ADD2";
        ifc.MadeAt = new DateTime(2026, 12, 22, 9, 50, 0);
        Assert.Empty(ExportMatch.Compare([M("A1", "AECC_PIPE")], new DateTime(2026, 12, 22, 9, 45, 0), ifc, File("NWC", new ExportObject { Handle = "A1" }), new ExportOptions { IfcSchema = "IFC4x3" }).Findings);
    }

    [Fact]
    public void No_exports_or_an_unreadable_one_gives_a_note_not_findings()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, null, null);
        Assert.Empty(r.Findings);
        Assert.Contains("No NWC or IFC", Assert.Single(r.Notes));

        r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1")), ExportFile.Failed("m.nwc", "NWC", "This NWC could not be read."));
        Assert.Empty(r.Findings);
        Assert.Contains("NWC (m.nwc): not compared. This NWC could not be read.", r.Notes);
        Assert.Equal(["IFC"], r.Compared);
    }

    [Theory]
    [InlineData("AECC_PIPE", ModelObjectKind.Physical)]
    [InlineData("AeccDbPipe", ModelObjectKind.Physical)]
    [InlineData("AECC_STRUCTURE", ModelObjectKind.Physical)]
    [InlineData("AECC_PRESSURE_FITTING", ModelObjectKind.Physical)]
    [InlineData("3DSOLID", ModelObjectKind.Physical)]
    [InlineData("AcDb3dSolid", ModelObjectKind.Physical)]
    [InlineData("AECC_CORRIDOR", ModelObjectKind.Physical)]
    [InlineData("AECC_TIN_SURFACE", ModelObjectKind.Surface)]
    [InlineData("AeccDbSurfaceTin", ModelObjectKind.Surface)]
    [InlineData("AECC_PIPE_LABEL", ModelObjectKind.NotModel)]
    [InlineData("AECC_NETWORK", ModelObjectKind.NotModel)]
    [InlineData("AECC_GRAPH_PROFILE_NETWORK_PART", ModelObjectKind.NotModel)]
    [InlineData("AECC_NETWORK_PART_CONNECTOR", ModelObjectKind.NotModel)]
    [InlineData("AECC_ALIGNMENT", ModelObjectKind.NotModel)]
    [InlineData("AECC_SUBASSEMBLY", ModelObjectKind.NotModel)]
    [InlineData("AECC_PROFILE_VIEW", ModelObjectKind.NotModel)]
    [InlineData("MTEXT", ModelObjectKind.NotModel)]
    [InlineData("LWPOLYLINE", ModelObjectKind.Flat)]
    [InlineData("LINE", ModelObjectKind.Flat)]
    [InlineData("POLYLINE_3D", ModelObjectKind.Flat)]
    [InlineData("AECC_FEATURE_LINE", ModelObjectKind.Flat)]
    [InlineData("LAYER", ModelObjectKind.NotGraphic)]
    public void Classes_are_sorted_into_kinds(string cls, ModelObjectKind kind) => Assert.Equal(kind, ModelObjects.KindOf(new ModelObject { Handle = "1", Class = cls }));

    [Fact]
    public void A_block_is_physical_only_with_height()
    {
        Assert.Equal(ModelObjectKind.Flat, ModelObjects.KindOf(new ModelObject { Handle = "1", Class = "INSERT", Min = [0, 0, 0], Max = [1, 1, 0] }));
        Assert.Equal(ModelObjectKind.Physical, ModelObjects.KindOf(new ModelObject { Handle = "1", Class = "INSERT", Min = [0, 0, 0], Max = [1, 1, 10] }));
    }

    /// <summary>A box section between two points: the four outer and four inner corners at each end, level across the pipe.</summary>
    internal static List<double[]> BoxEnds(double[] a, double[] b, double width, double height, double wall = 0.1)
    {
        double[] d = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
        double len = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        d = [d[0] / len, d[1] / len, d[2] / len];
        double n = Math.Sqrt(d[0] * d[0] + d[1] * d[1]);
        double[] across = [d[1] / n, -d[0] / n, 0];
        double[] up = [across[1] * d[2] - across[2] * d[1], across[2] * d[0] - across[0] * d[2], across[0] * d[1] - across[1] * d[0]];
        var points = new List<double[]>();
        foreach (var c in new[] { a, b })
            foreach (var (w, h) in new[] { (width / 2, height / 2), (width / 2 - wall, height / 2 - wall) })
                foreach (var (sw, sh) in new[] { (1, 1), (1, -1), (-1, -1), (-1, 1) })
                    points.Add([c[0] + sw * w * across[0] + sh * h * up[0], c[1] + sw * w * across[1] + sh * h * up[1], c[2] + sw * w * across[2] + sh * h * up[2]]);
        return points;
    }

    /// <summary>Found on 44051 (10.5): a square duct of 1000 mm was reported as 1414 mm, its diagonal.</summary>
    [Fact]
    public void A_box_section_is_measured_by_width_and_height_not_across_its_diagonal()
    {
        var square = PipeBody.Measure(BoxEnds([259996.553, 2710318.965, 9.574], [259981.877, 2710301.501, 9.575], 1.0, 1.0))!;
        Assert.Equal(1.0, square.Outer!.Value, 3);
        Assert.Equal(1.0, square.OuterHeight!.Value, 3);
        Assert.Equal(9.574, Math.Max(square.Start![2], square.End![2]) - 0.001, 2);

        var flat = PipeBody.Measure(BoxEnds([0, 0, 0], [30, 5, 0.2], 1.2, 0.6))!;
        Assert.Equal(1.2, flat.Outer!.Value, 3);
        Assert.Equal(0.6, flat.OuterHeight!.Value, 3);
    }

    [Fact]
    public void The_model_of_a_box_duct_and_its_IFC_body_agree_and_a_real_change_is_still_found()
    {
        double[] a = [100, 200, 9.5], b = [120, 230, 9.6];
        var model = new ModelObject { Handle = "C63E65", Class = "AECC_PIPE", Name = "RCD-HV-001", Layer = "C-POWR", Min = [100, 200, 9.5], Max = [120, 230, 9.6],
            Values = new PartValues { Start = a, End = b, Outer = 1.0, Inner = 0.8, OuterHeight = 1.0 } };
        ExportFile Ifc(double w, double h) => new() { Kind = ExportFile.Ifc, HasHandles = true, HasBoxes = true, Objects = [new ExportObject { Handle = "C63E65", Type = "IFCFLOWSEGMENT", Min = [99, 199, 9], Max = [121, 231, 10.2], ExactBox = true, Values = PipeBody.Measure(BoxEnds(b, a, w, h)) }] };

        var same = ExportMatch.Compare([model], null, Ifc(1.0, 1.0), null);
        Assert.DoesNotContain(same.Findings, f => f.Kind == ExportFinding.Moved);
        Assert.Contains("outer width", string.Join(" ", same.Coverage()));
        Assert.Contains("outer height", string.Join(" ", same.Coverage()));

        var changed = Assert.Single(ExportMatch.Compare([model], null, Ifc(1.0, 1.2), null).Findings, f => f.Kind == ExportFinding.Moved);
        Assert.Contains("its outer height is 1000 mm in the model and 1200 mm in the IFC", changed.Text);

        // The model gives no height (older data): the size is then not compared, and never across the diagonal.
        model.Values.OuterHeight = null;
        var unknown = ExportMatch.Compare([model], null, Ifc(1.0, 1.0), null);
        Assert.DoesNotContain(unknown.Findings, f => f.Kind == ExportFinding.Moved);
        Assert.DoesNotContain("outer", string.Join(" ", unknown.Coverage()));
    }

    [Fact]
    public void Related_findings_are_one_row_and_what_both_exports_say_is_said_once()
    {
        // The model's pipe was made 5 m longer after the export; the exports still end it at a manhole that was deleted.
        var pipe = M("A1", "AECC_PIPE", name: "CO-86");
        pipe.Values = new PartValues { Start = [0, 0, 1], End = [15, 0, 1], Outer = 0.5 };
        ExportObject Old(string kind) => new() { Handle = "A1", Type = kind == "NWC" ? "AeccDbPipe" : "IFCFLOWSEGMENT", Name = "CO-86", Values = new PartValues { Start = [5, 0, 1], End = [15, 0, 1], Outer = 0.5 } };
        ExportObject Mh(string kind) => new() { Handle = "B9", Type = kind == "NWC" ? "AeccDbStructure" : "IFCPROXY", Name = kind == "NWC" ? "MH-19" : null, Values = new PartValues { At = [5, 0] }, Min = [4, -1, 0], Max = [6, 1, 3] };
        var r = ExportMatch.Compare([pipe], null, File("IFC", Old("IFC"), Mh("IFC")), File("NWC", Old("NWC"), Mh("NWC")));
        Assert.Equal(4, r.Findings.Count);
        var row = Assert.Single(r.Rows());
        Assert.True(row.Joined);
        Assert.Equal("NWC and IFC", row.SeenIn);
        Assert.Equal(["A1", "B9"], row.Handles);
        Assert.Equal("Pipe CO-86 (id A1) is not the same in the NWC and the IFC as in the model: it is 15.00 m long in the model and 10.00 m in the NWC and the IFC; " +
            "its start is 5.00 m away in plan (model E 0.000, N 0.000; NWC and IFC E 5.000, N 0.000). " +
            "At the same place the NWC and the IFC still hold structure MH-19 (id B9), which is not in the model any more. " +
            "So this part of the network was changed in the model after the export was made. If the model is right, export the NWC and the IFC again from it.", row.Text);
        Assert.Equal([row.Text], r.Lines());
    }

    [Fact]
    public void A_value_only_one_export_carries_says_so_and_a_default_name_is_not_doubled()
    {
        var mh = M("A1", "AECC_STRUCTURE", name: "Structure - (4)", structure: true);
        mh.Values = new PartValues { At = [0, 0], Rim = 2, Sump = -1 };
        var nwc = new ExportObject { Handle = "A1", Type = "AeccDbStructure", Name = "Structure - (4)", Values = new PartValues { At = [0, 0], Rim = 2, Sump = -1.047 } };
        var ifc = new ExportObject { Handle = "A1", Type = "IFCPROXY", Values = new PartValues { At = [0, 0] } };
        var r = ExportMatch.Compare([mh], null, File("IFC", ifc), File("NWC", nwc));
        var row = Assert.Single(r.Rows());
        Assert.Equal("NWC", row.SeenIn);
        Assert.Equal("Structure \"Structure - (4)\" (id A1) is not the same in the NWC as in the model: its sump level is -1.000 in the model and -1.047 in the NWC. " +
            "The sump level cannot be compared in the IFC: an IFC holds the shape of the object, not this value. " +
            "So the NWC does not show this as the model has it now. If the model is right, export the NWC again from it.", row.Text);
    }

    [Fact]
    public void Many_missing_objects_are_one_line_with_a_count_and_each_one_a_row()
    {
        var model = Enumerable.Range(1, 6).Select(i => M("A" + i, "AECC_PIPE", i * 50, name: "CO-" + i)).ToArray();
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1", 50)), null);
        Assert.Equal(5, r.Rows().Count(x => x.Kind == ExportFinding.Missing));
        var line = Assert.Single(r.Lines(), l => l.StartsWith("5 objects of the model are not in the IFC: pipe CO-2 (id A2); pipe CO-3 (id A3); pipe CO-4 (id A4); and 2 more."));
        Assert.EndsWith("The Excel sheet 'Exports' lists each one.", line);
    }

    private static Dictionary<string, string> D(params string[] pairs)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < pairs.Length; i += 2) d[pairs[i]] = pairs[i + 1];
        return d;
    }

    [Fact]
    public void A_data_field_filled_in_the_model_must_be_in_the_export_with_the_same_value()
    {
        var m = M("A1", "AECC_PIPE", name: "CO-1");
        m.Data = D("Classification Parameters|Uniclass_2015_Pr_Code", "Pr_65_52", "Classification Parameters|Uniclass_2015_Ss_Code", "Ss_50_70_80", "Classification Parameters|Clash_Test_Code", "",
            "COBie Parameters|COBie.Type.Name", "Pipe", "COBie Parameters|Length", "1.50", "COBie Parameters|Installed", "True");
        var nwc = N("A1");
        nwc.Data = D("Classification Parameters|Uniclass_2015_Pr_Code", "Pr_65_53", "Classification Parameters|Uniclass_2015_Ss_Code", "", "COBie Parameters|Length", "1.5", "COBie Parameters|Installed", "Yes");
        var ifc = E("A1");
        // The IFC names the set differently; the field is still found by its own name.
        ifc.Data = D("Pset_Class|Uniclass_2015_Pr_Code", "Pr_65_52", "Pset_Class|Uniclass_2015_Ss_Code", "Ss_50_70_80", "X|COBie.Type.Name", "Pipe", "X|Length", "1.5", "X|Installed", "True");
        var r = ExportMatch.Compare([m], null, File("IFC", ifc), File("NWC", nwc));
        var f = Assert.Single(r.Findings);
        Assert.Equal((ExportFinding.Data, "NWC"), (f.Kind, f.Export));
        // An empty field in the model is not asked for; 1.50 and 1.5, True and Yes are the same.
        Assert.Equal(["its field Uniclass_2015_Pr_Code is \"Pr_65_52\" in the model and \"Pr_65_53\" in the NWC",
            "its field Uniclass_2015_Ss_Code is \"Ss_50_70_80\" in the model and empty in the NWC",
            "its field COBie.Type.Name is \"Pipe\" in the model and missing in the NWC"], f.Diffs.Select(d => d.Text));
        var row = Assert.Single(r.Rows());
        Assert.Equal("Data not the same as the model", row.Result);
        Assert.StartsWith("Pipe CO-1 (id A1) does not carry the same data in the NWC as in the model: its field Uniclass_2015_Pr_Code is \"Pr_65_52\" in the model and \"Pr_65_53\" in the NWC;", row.Text);
        Assert.Contains("In the IFC the data fields are as in the model.", row.Text);
        Assert.EndsWith("Others search and classify the object by these fields. If the model is right, export the NWC again from it.", row.Text);
        Assert.Contains("data fields", string.Join(" ", r.Coverage()));
    }

    [Fact]
    public void A_property_set_that_was_not_exported_is_one_finding_not_one_per_object()
    {
        var model = Enumerable.Range(1, 5).Select(i => M("A" + i, "AECC_PIPE", i * 50)).ToArray();
        foreach (var m in model) m.Data = D("Classification Parameters|Uniclass_2015_Pr_Code", "Pr_65_52", "COBie Parameters|COBie.Type.Name", "Pipe");
        var ifc = model.Select((m, i) => { var e = E(m.Handle, (i + 1) * 50); e.Data = D("COBie Parameters|COBie.Type.Name", i == 0 ? "Duct" : "Pipe"); return e; }).ToArray();
        var r = ExportMatch.Compare(model, null, File("IFC", ifc), null);
        var data = r.Findings.Where(f => f.Kind == ExportFinding.Data).ToList();
        Assert.Equal(2, data.Count);
        Assert.Equal("The IFC does not carry a data field that the model fills in on all 5 objects: Uniclass_2015_Pr_Code. The property sets were not included when the IFC was made. " +
            "Others search and classify the objects by these fields, so include the property sets and export the IFC again.", data[0].Text);
        Assert.Equal("A1", data[1].Handle);
        Assert.Equal("its field COBie.Type.Name is \"Pipe\" in the model and \"Duct\" in the IFC", Assert.Single(data[1].Diffs).Text);
    }

    [Fact]
    public void Data_fields_that_were_not_read_are_not_compared_and_nothing_is_concluded()
    {
        var m = M("A1", "AECC_PIPE");
        var e = E("A1");
        e.Data = D("S|F", "x");
        // The model's fields were not read (null): nothing is compared.
        Assert.Empty(ExportMatch.Compare([m], null, File("IFC", e), null).Findings.Where(f => f.Kind == ExportFinding.Data));
        // The export's fields could not be read: a note, not a finding.
        m.Data = D("S|F", "x");
        e.Data = null;
        var r = ExportMatch.Compare([m], null, File("IFC", e), null);
        Assert.DoesNotContain(r.Findings, f => f.Kind == ExportFinding.Data);
        Assert.Contains("IFC: the data fields (property sets) were not compared, because they could not be read from this IFC.", r.Notes);
    }

    [Fact]
    public void The_model_objects_get_their_property_set_fields_from_what_the_add_in_read()
    {
        var snap = new BimChecker.Core.Engine.ModelSnapshot { Objects = [M("52FF698", "AECC_PIPE"), M("AB", "AECC_PIPE")] };
        var el = new BimChecker.Core.Engine.SnapshotElement { Id = "52ff698" };
        el.Props["Uniclass_2015_Pr_Code"] = "Pr_65_52";
        el.Props["Classification Parameters.Uniclass_2015_Pr_Code"] = "Pr_65_52";
        el.Props[ExportData.Mark + "Classification Parameters|Uniclass_2015_Pr_Code"] = "Pr_65_52";
        el.Props[ExportData.Mark + "COBie Parameters|COBie.Type.Name"] = "";
        snap.Elements.Add(el);
        // Not read: nothing is filled.
        ExportData.Fill(snap);
        Assert.Null(snap.Objects[0].Data);
        snap.Document["CustomPropertiesRead"] = "true";
        ExportData.Fill(snap);
        Assert.Equal(new Dictionary<string, string> { ["Classification Parameters|Uniclass_2015_Pr_Code"] = "Pr_65_52", ["COBie Parameters|COBie.Type.Name"] = "" }, snap.Objects[0].Data);
        // An object the add-in read no element for keeps null: not compared.
        Assert.Null(snap.Objects[1].Data);
    }
}
