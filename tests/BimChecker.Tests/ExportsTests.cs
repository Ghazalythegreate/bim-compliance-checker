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

    internal static byte[] HandleRecord(string cls, ulong handle, bool padded)
    {
        var ms = new MemoryStream();
        void W(params byte[] b) => ms.Write(b);
        W(Encoding.ASCII.GetBytes("Information:General Object Type\0" + cls + "\0\0"));
        W(0x42, 0, 0, 0, 0xff, 0xff, 0xff, 0xff, 1, 0, 0, 0, 0x73, 0, 0, 0, 0, 0, 0, 1);
        if (padded) W(0, 0, 0, 0);
        W(BitConverter.GetBytes(handle));
        W(0x56, 0, 0, 0);
        return ms.ToArray();
    }

    [Fact]
    public void Nwc_handles_are_read_from_its_packed_blocks()
    {
        var a = HandleRecord("AeccDbPipe", 0x52FF698, false).Concat(HandleRecord("AeccDbStructure", 0x5301FA7, true)).ToArray();
        // a layer has a handle but no class: it is not an object
        var b = HandleRecord("", 0x4A9, false).Concat(HandleRecord("AcDb3dSolid", 0x77, false)).ToArray();
        var file = Encoding.ASCII.GetBytes("#LcUStream-V1.1 binary\n").Concat(Zlib(a)).Concat(new byte[] { 1, 2, 0x78, 3 }).Concat(Zlib(b)).ToArray();
        var f = NwcExportReader.Read(file);
        Assert.Null(f.Error);
        Assert.True(f.HasHandles);
        Assert.Equal(["52FF698", "5301FA7", "77"], f.Objects.Select(o => o.Handle));
        Assert.Equal(["AeccDbPipe", "AeccDbStructure", "AcDb3dSolid"], f.Objects.Select(o => o.Type));
    }

    [Fact]
    public void Nwc_that_is_not_understood_is_refused()
    {
        Assert.NotNull(NwcExportReader.Read(Encoding.ASCII.GetBytes("not an nwc at all, just text")).Error);
        Assert.NotNull(NwcExportReader.Read(Zlib(Encoding.ASCII.GetBytes("packed, but with no object ids inside"))).Error);
    }

    // ---------------- comparison ----------------

    private static ModelObject M(string handle, string cls, double x = 0, string? layer = null, bool hidden = false) => new()
    {
        Handle = handle, Class = cls, Layer = layer, Hidden = hidden, HiddenWhy = hidden ? $"layer {layer} is frozen" : null,
        Min = [x, 0, 0], Max = [x + 10, 0, 0], Slack = 0.5,
    };

    private static ExportObject E(string handle, double x = 0, string type = "IFCBUILDINGELEMENTPROXY") => new()
    {
        Handle = handle, Type = type, Min = [x - 0.4, -0.4, -0.4], Max = [x + 10.4, 0.4, 0.4], ExactBox = true,
    };

    private static ExportFile File(string kind, params ExportObject[] objects) => new() { Kind = kind, Path = "m." + kind.ToLowerInvariant(), HasHandles = true, HasBoxes = kind == "IFC", Objects = [.. objects] };

    [Fact]
    public void Same_objects_in_the_same_place_give_no_findings()
    {
        var model = new[] { M("A1", "AECC_PIPE"), M("A2", "AECC_STRUCTURE", 50), M("L1", "LAYER") };
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("A2", 50)), File("NWC", new ExportObject { Handle = "A1" }, new ExportObject { Handle = "A2" }, new ExportObject { Handle = "L1" }));
        Assert.Empty(r.Findings);
        Assert.Equal(2, r.ModelObjects);
        Assert.Equal(2, r.Found["IFC"]);
        Assert.Equal(2, r.Placed["IFC"]);
        Assert.Equal(0, r.Placed["NWC"]);
    }

    [Fact]
    public void Missing_extra_and_moved_are_told_apart()
    {
        var model = new[] { M("A1", "AECC_PIPE", layer: "C-STRM-PIPE"), M("A2", "AECC_PIPE", 50), M("A3", "AECC_PIPE", 100, "C-STRM-EXST", hidden: true) };
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1", 3), E("B9", 500)), null);
        var kinds = r.Findings.Select(f => f.Export + " " + f.Kind + " " + f.Handle).ToList();
        Assert.Equal(["IFC missing A2", "IFC missing A3", "IFC moved A1", "IFC extra B9", "NWC no-file "], kinds);
        Assert.Contains("layer C-STRM-EXST is frozen", r.Findings[1].Text);
        Assert.Equal("Pipe on layer C-STRM-PIPE (id A1) is not in the same place, or not the same size, in the IFC as in the model. The difference is 2.9 m.", r.Findings[2].Text);
        var line = Assert.Single(r.Lines(), l => l.StartsWith("Missing from the IFC: 2 objects of the model are not in this export"));
        Assert.Contains("1 of them are not shown", line);
    }

    [Fact]
    public void Within_the_tolerance_is_not_moved()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1", 0.04)), File("NWC", new ExportObject { Handle = "A1" }));
        Assert.Empty(r.Findings);
        r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1", 0.2)), File("NWC", new ExportObject { Handle = "A1" }));
        Assert.Equal(ExportFinding.Moved, Assert.Single(r.Findings).Kind);
    }

    [Fact]
    public void Only_3D_is_compared_and_a_surface_in_a_network_model_is_named()
    {
        var model = new[] { M("A1", "AECC_PIPE"), M("S1", "AECC_TIN_SURFACE"), M("P1", "LWPOLYLINE"), M("Q1", "AECC_SUBASSEMBLY"), M("T1", "AECC_PIPE_LABEL") };
        var flat = E("F9"); flat.Flat = true;
        var r = ExportMatch.Compare(model, null, File("IFC", E("A1"), E("S1"), E("P1"), E("Q1"), flat), File("NWC", new ExportObject { Handle = "A1" }, new ExportObject { Handle = "T1" }));
        // The polyline, the subassembly, the label and a 2D object that is not in the model: nothing is said about them.
        Assert.Equal(["IFC surface S1"], r.Findings.Select(f => f.Export + " " + f.Kind + " " + f.Handle));
        Assert.StartsWith("Surface in the IFC: 1 surface", Assert.Single(r.Lines()));
        Assert.Equal(1, r.ModelObjects);
    }

    [Fact]
    public void An_object_wrong_in_both_exports_is_one_line()
    {
        var r = ExportMatch.Compare([M("A1", "AECC_PIPE")], null, File("IFC", E("A1"), E("B9", 500)), File("NWC", new ExportObject { Handle = "A1" }, new ExportObject { Handle = "B9", Type = "AeccDbStructure" }));
        var line = Assert.Single(r.Lines());
        Assert.StartsWith("Extra in the NWC and the IFC: 1 object is in these exports but not in the model: structure", line);
        Assert.Contains("at E ", line);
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
}
