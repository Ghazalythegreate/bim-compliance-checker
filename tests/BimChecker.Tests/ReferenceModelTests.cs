using BimChecker.Core.Reference;

namespace BimChecker.Tests;

/// <summary>Test version 9.2: "Collect reference model" - network types, the saved file and its plan pictures.</summary>
public class ReferenceModelTests
{
    /// <summary>A street lighting model: dry ducts in a pipe network, never connected; poles as blocks.</summary>
    internal static ReferenceModel Sample()
    {
        var m = new ReferenceModel { FileName = "P2426-1B1-ECB-M3-08001-2", Units = "Meters" };
        void Net(string name, string kind = "gravity") => m.Networks.Add(new RefNetwork { Id = name, Name = name, Kind = kind });
        RefPart Duct(string net, string id, double x0, double x1, string layer, string? ss = null) => new()
        {
            Id = id, Kind = "Pipe", Name = net + "_" + id, Layer = layer, Network = net, Start = [x0, 0, 99.2], End = [x1, 0, 99.2],
            OuterSize = 0.11, Ground = new() { ["FGL"] = [100, 100, 100] },
            Props = ss is null ? null : new() { ["Uniclass.Uniclass_2015_Ss_Code"] = ss },
        };

        Net("JCB_UTI_N_PR_SL_1B1_001");
        // Two runs that meet, one run 0.4 m short of the next (a gap), all unconnected in Civil 3D.
        m.Parts.Add(Duct("JCB_UTI_N_PR_SL_1B1_001", "D1", 0, 30, "C-LITE-DUCT-2W", "Ss_70_80_25_70"));
        m.Parts.Add(Duct("JCB_UTI_N_PR_SL_1B1_001", "D2", 30, 60, "C-LITE-DUCT-2W", "Ss_70_80_25_70"));
        m.Parts.Add(Duct("JCB_UTI_N_PR_SL_1B1_001", "D3", 60.4, 90, "C-LITE-DUCT-2W", "Ss_70_80_25_70"));
        m.Blocks.Add(new RefBlock { Id = "B1", Name = "POLE-TYP14B", Layer = "C-LITE-POLE-TYP14B", Position = [0, 0, 100] });
        m.Blocks.Add(new RefBlock { Id = "B2", Name = "POLE-TYP14B", Layer = "C-LITE-POLE-TYP14B", Position = [90, 0, 100] });
        m.Alignments.Add(new RefAlignment { Id = "A1", Name = "JCB_TRN_M_PR_R_1B1_001", StartStation = 0, EndStation = 90, Points = [[0, 0, 3], [90, 90, 3]] });

        Net("JCB_DRA_N_PR_SW_1B1_002");
        m.Parts.Add(Duct("JCB_DRA_N_PR_SW_1B1_002", "S1", 0, 40, "C-STRM-PIPE"));
        m.Parts.Add(new RefPart { Id = "MH1", Kind = "Structure", Name = "MH1", Layer = "C-STRM-MHOL", Network = "JCB_DRA_N_PR_SW_1B1_002", Location = [40, 10, 99], OuterSize = 1.2 });

        Net("Power ducts");
        m.Parts.Add(Duct("Power ducts", "P1", 0, 50, "C-POWR-DUCT-22UG-N"));

        Net("Network - (1)");
        m.Parts.Add(Duct("Network - (1)", "X1", 0, 10, "0"));

        Net("JCB_UTI_N_PR_SL_1B1_009");
        m.Parts.Add(Duct("JCB_UTI_N_PR_SL_1B1_009", "C1", 0, 10, "C-STRM-PIPE", "Ss_50_35_08_85"));

        Net("JCB_UTI_N_PR_PW-DIST_1B1_003", "pressure");
        m.Parts.Add(new RefPart { Id = "W1", Kind = "PressurePipe", Name = "W1", Layer = "C-WATR-PIPE", Network = "JCB_UTI_N_PR_PW-DIST_1B1_003", NetworkKind = "pressure", Start = [0, 5, 98], End = [20, 5, 98] });
        foreach (var n in m.Networks) n.PartCount = m.PartsOf(n).Count();
        return m;
    }

    private static RefNetwork Get(ReferenceModel m, string name) => m.Networks.Single(n => n.Name == name);

    [Fact]
    public void Network_types_are_suggested_from_function_code_uniclass_and_layer_with_the_reason()
    {
        var m = Sample();
        NetworkClassifier.Classify(m);

        var sl = Get(m, "JCB_UTI_N_PR_SL_1B1_001");
        Assert.Equal("street-lighting", sl.SuggestedType);
        Assert.Contains("function code SL", sl.SuggestedReason);
        Assert.Contains("Uniclass Ss_70_80_25_70", sl.SuggestedReason);
        Assert.Contains("layer C-LITE", sl.SuggestedReason);
        Assert.Equal("street-lighting", sl.Type);

        Assert.Equal("storm", Get(m, "JCB_DRA_N_PR_SW_1B1_002").SuggestedType);
        var water = Get(m, "JCB_UTI_N_PR_PW-DIST_1B1_003");
        Assert.Equal("potable", water.SuggestedType);
        Assert.Contains("pressure network", water.SuggestedReason);
    }

    [Fact]
    public void LV_MV_and_HV_are_one_Power_type_and_the_voltage_is_kept_as_a_note()
    {
        var m = Sample();
        NetworkClassifier.Classify(m);
        var power = Get(m, "Power ducts");
        Assert.Equal("power", power.SuggestedType);
        Assert.Equal("MV", power.Voltage); // 22 kV in the layer name
        Assert.Contains("layer C-POWR", power.SuggestedReason);

        var hv = new RefNetwork { Name = "JCB_UTI_N_PR_EL-TRAN_1A1_001" };
        Assert.Equal("power", NetworkClassifier.Suggest(hv, [], null).Type);
        Assert.Equal("HV", NetworkClassifier.VoltageOf(hv, []));
    }

    [Fact]
    public void No_clue_or_clues_that_disagree_leave_the_type_for_the_person_to_pick()
    {
        var m = Sample();
        NetworkClassifier.Classify(m);
        var none = Get(m, "Network - (1)");
        Assert.Null(none.SuggestedType);
        Assert.Null(none.Type);
        Assert.Contains("Please pick", none.SuggestedReason);

        var mixed = Get(m, "JCB_UTI_N_PR_SL_1B1_009"); // name says street lighting, layer and Uniclass say storm
        Assert.Null(mixed.SuggestedType);
        Assert.Contains("Clues disagree", mixed.SuggestedReason);
    }

    [Fact]
    public void The_reference_file_keeps_geometry_types_and_example_status_and_has_plan_pictures()
    {
        var m = Sample();
        NetworkClassifier.Classify(m);
        Get(m, "Network - (1)").Type = "other"; // picked by the person
        m.Example = new ReferenceExample { Status = "problems", Comment = "Gap at D3" };
        var path = Path.Combine(Fixtures.TempDir(), ReferencePackage.DefaultFileName(m));
        ReferencePackage.Save(path, m);

        var back = ReferencePackage.Load(path);
        Assert.Equal(m.Parts.Count, back.Parts.Count);
        Assert.Equal([60.4, 0, 99.2], back.Parts.Single(p => p.Id == "D3").Start);
        Assert.Equal("other", Get(back, "Network - (1)").Type);
        Assert.Equal("problems", back.Example.Status);
        Assert.Equal(100, back.Parts.Single(p => p.Id == "D1").Ground!["FGL"][1]);

        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        Assert.Contains(zip.Entries, e => e.FullName == "pictures/overview.svg");
        Assert.Contains(zip.Entries, e => e.FullName == "pictures/JCB_UTI_N_PR_SL_1B1_001.svg");
        Assert.Contains(zip.Entries, e => e.FullName == "README.txt");
    }

    [Fact]
    public void Plan_picture_circles_duct_ends_that_meet_nothing_but_not_ends_at_poles_or_other_ducts()
    {
        var m = Sample();
        NetworkClassifier.Classify(m);
        var svg = ReferencePictures.Network(m, Get(m, "JCB_UTI_N_PR_SL_1B1_001"));
        Assert.StartsWith("<svg", svg);
        // D1 starts at pole B1 and D3 ends at pole B2 (fine for a dry duct); the 0.4 m gap leaves D2's end and D3's start.
        Assert.Contains("2 pipe end(s) meeting nothing", svg);
        Assert.Contains("Street lighting (SL)", svg);
    }
}
