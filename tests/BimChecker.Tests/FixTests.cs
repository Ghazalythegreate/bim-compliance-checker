using BimChecker.Core.Engine;
using BimChecker.Core.Fixes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Rules;
using ClosedXML.Excel;

namespace BimChecker.Tests;

/// <summary>The sheet "Fixes to apply" and the tool that applies its ticked rows (2026-12-30).</summary>
public class FixTests
{
    private const string File0 = "P2426-1B1-ECH-DD-08001.dwg";

    private static SnapshotElement E(ModelSnapshot m, string id, string kind, string name, params (string, string)[] props)
    {
        var e = new SnapshotElement { Id = id, Kind = kind, Category = kind, Name = name };
        if (kind is "Alignment" or "PipeNetwork") e.AlsoKinds = ["Civil3DObject"];
        e.Props["Name"] = name;
        foreach (var (k, v) in props) e.Props[k] = v;
        m.Elements.Add(e);
        return e;
    }

    private static (string, string)[] Part(string family, string ifc = "PH") =>
        [("NetworkName", "JCB_DRA_N_PR_SW_1B1_001"), ("PartFamily", family), ("Uniclass_2015_Ss_Code", "Ss_50_70_80"), ("Uniclass_2015_Ss_Title", "Storm water gravity drainage systems"),
         ("Uniclass_2015_Pr_Code", "PH"), ("Uniclass_2015_Pr_Title", ""), ("Ifc_Entity", ifc), ("Ifc_Enumeration", ifc), ("Clash_Test_Code", "PH")];

    private static ModelSnapshot Checked()
    {
        var m = new ModelSnapshot { Platform = "civil3D", FileName = File0 };
        foreach (var k in new[] { "kinds.Alignment", "kinds.PipeNetwork", "kinds.Pipe", "kinds.Structure", "kinds.Layer", "kinds.Civil3DObject" }) m.Collection(k);
        E(m, "A1", "Alignment", "JCB_DRA_AL_PR_1B1_004");
        E(m, "N1", "PipeNetwork", "JCB_DRA_N_PR_SW_1B1_001");
        E(m, "B1", "Pipe", "CO-58", Part("Concrete Pipe SI"));
        E(m, "C1", "Structure", "MH-01", Part("JAC-STR-Circular Storm MH"));
        E(m, "C2", "Structure", "T-01", Part("JAC-STR-SimpleBox"));
        E(m, "C3", "Structure", "S-01", Part("JAC-STR-RectSlabTopRectFrame"));
        E(m, "D1", "Layer", "CO", ("ObjectCount", "81"), ("CanPurge", "false"));
        E(m, "D2", "Layer", "C-STRM-PIPE-Q", ("ObjectCount", "3"), ("CanPurge", "false"));
        E(m, "D3", "Layer", "old stuff", ("ObjectCount", "0"), ("CanPurge", "true"));
        return m;
    }

    private static string Excel(string stage = "DCP3")
    {
        var m = Checked();
        var hsr = Path.Combine(SplashScreenTests.RepoRoot(), "rulesets", "hsr");
        var midp = DocumentRegister.Load(SplashScreenTests.Midp(Fixtures.TempDir(), stage, "DETAIL DESIGN CONTROL POINT " + stage[3]), "Documents", "Number");
        var reports = new Dictionary<string, CheckReport?>();
        foreach (var tool in new[] { "model", "nongraphical" })
        {
            var rules = RuleSetLoader.Load(Path.Combine(hsr, $"hsr-{tool}.rules.json"));
            var profile = ProjectProfile.Load(Path.Combine(hsr, "hsr.project-profile.json"));
            reports[tool] = new CheckRunner(rules, profile, new CheckOptions { IncludeProposed = true, Register = midp }).Run(m);
        }
        var path = Path.Combine(Fixtures.TempDir(), "findings.xlsx");
        AccSummary.From(reports, m.FileName).SaveExcel(path);
        return path;
    }

    /// <summary>Fills in the sheet the way a modeler does, in a real spreadsheet library, and saves it.</summary>
    private static FixWorkbook Tick(string path, Action<string, string, Action<string>, Action<string>> each)
    {
        using (var wb = new XLWorkbook(path))
        {
            var ws = wb.Worksheet(FixWorkbook.SheetName);
            int head = ws.RowsUsed().First(r => r.Cell(1).GetString() == "No").RowNumber();
            for (int r = head + 1; r <= ws.LastRowUsed()!.RowNumber(); r++)
            {
                int row = r;
                each(ws.Cell(r, 12).GetString(), ws.Cell(r, 6).GetString(), v => ws.Cell(row, 8).Value = v, v => ws.Cell(row, 9).Value = v);
            }
            wb.Save();
        }
        return FixWorkbook.Read(path);
    }

    private static FixRow Row(string id, string what, string field, string now, string to, string tick = "Yes") => new() { Id = id, What = what, Field = field, Now = now, New = to, Tick = tick };
    private static FixWorkbook Book(params FixRow[] rows)
    {
        var w = new FixWorkbook();
        w.Rules.Model = File0;
        w.Rows.AddRange(rows);
        for (int i = 0; i < rows.Length; i++) rows[i].No = i + 1;
        return w;
    }
    private static FixModel Open(params FixObject[] objects)
    {
        var m = new FixModel { FileName = File0 };
        foreach (var o in objects) m.Objects[o.Id] = o;
        return m;
    }
    private static FixObject Al(string id, string name, bool reference = false) => new() { Id = id, Kind = "Alignment", Name = name, Reference = reference };

    /// <summary>A drawing in memory that refuses what Civil 3D refuses: a name or layer that is there already.</summary>
    private sealed class Drawing(FixModel m) : IFixApplier
    {
        public Dictionary<string, string> Names { get; } = m.Objects.Values.ToDictionary(o => o.Id, o => o.Name);
        public Dictionary<string, string> Layers { get; } = m.Layers.ToDictionary(l => l.Id, l => l.Name);
        public List<string> Log { get; } = [];
        public void RenameObject(string id, string name)
        {
            if (Names.Any(n => n.Key != id && n.Value == name && m.Objects[n.Key].Scope == m.Objects[id].Scope)) throw new InvalidOperationException("Duplicate name");
            Names[id] = name;
        }
        public void RenameLayer(string id, string name)
        {
            if (Layers.Any(n => n.Key != id && n.Value == name)) throw new InvalidOperationException("eDuplicateRecordName");
            Layers[id] = name;
        }
        public int MoveToLayer(string id, string layer) { if (!Layers.ContainsValue(layer)) throw new InvalidOperationException("no layer"); Log.Add($"{Layers[id]}>{layer}"); return 2; }
        public void SetValue(string id, string field, string value) => Log.Add($"{id}.{field}={value}");
    }

    [Fact]
    public void The_sheet_lists_names_layers_and_values_one_per_row()
    {
        var w = FixWorkbook.Read(Excel());
        string To(string id, string field) => w.Rows.Single(r => r.Id == id && r.Field == field).New;
        Assert.Equal("JCB_DRA_M_PR_SW_1B1_004", To("A1", "Name"));
        Assert.Equal("RIGIDSEGMENT", To("B1", "Ifc_Enumeration"));
        Assert.Equal("", To("B1", "Clash_Test_Code"));
        Assert.StartsWith("Pr_", To("B1", "Uniclass_2015_Pr_Code"));
        Assert.DoesNotContain(w.Rows, r => r.Id == "B1" && r.Field == "Uniclass_2015_Ss_Code"); // already right
        Assert.Contains(w.Rows, r => r.Id == "D1" && r.What == FixKinds.Layer && r.New == "");      // no single answer: the modeler's
        Assert.Equal("C-STRM-PIPE-N", To("D2", "Layer name"));
        Assert.DoesNotContain(w.Rows, r => r.Id == "D3");                                            // empty: purge, not a rename
        Assert.All(w.Rows, r => Assert.False(r.Ticked));
        Assert.Equal(File0, w.Rules.Model);
    }

    [Fact]
    public void A_structure_is_a_manhole_only_when_its_part_name_says_so()
    {
        var w = FixWorkbook.Read(Excel());
        (string, string) Ifc(string id) => (w.Rows.Single(r => r.Id == id && r.Field == "Ifc_Entity").New, w.Rows.Single(r => r.Id == id && r.Field == "Ifc_Enumeration").New);
        Assert.Equal(("IfcDistributionChamberElement", "MANHOLE"), Ifc("C1"));
        Assert.Equal(("IfcTank", "STORAGE"), Ifc("C2"));
        Assert.Equal(("IfcDistributionChamberElement", ""), Ifc("C3"));
    }

    [Fact]
    public void Before_DCP3_no_IFC_rows() => Assert.DoesNotContain(FixWorkbook.Read(Excel("DCP2")).Rows, r => r.What == FixKinds.Ifc);

    [Fact]
    public void The_rules_sheet_is_hidden_and_the_tick_column_has_a_list()
    {
        using var wb = new XLWorkbook(Excel());
        Assert.Equal(XLWorksheetVisibility.Hidden, wb.Worksheet(FixWorkbook.DataSheet).Visibility);
        Assert.Equal(2, wb.Worksheet(FixWorkbook.SheetName).Position);
        Assert.Contains("Yes,No", wb.Worksheet(FixWorkbook.SheetName).DataValidations.Single().Value);
    }

    [Fact]
    public void Ticked_in_a_spreadsheet_read_back_and_applied()
    {
        var w = Tick(Excel(), (id, field, value, tick) =>
        {
            if (id == "A1" && field == "Name") tick("Yes");
            if (id == "B1" && field == "Clash_Test_Code") { value("CT-01"); tick("x"); }
            if (id == "B1" && field == "Ifc_Entity") tick("No");
            if (id == "C1" && field == "Ifc_Enumeration") tick("maybe");
            if (id == "C3" && field == "Ifc_Enumeration") tick("Yes"); // ticked, but nothing filled in
        });
        var pipe = new FixObject { Id = "B1", Kind = "Pipe", Name = "CO-58" };
        pipe.Fields["Clash_Test_Code"] = new FixField { Value = "PH" };
        var box = new FixObject { Id = "C3", Kind = "Structure", Name = "S-01" };
        box.Fields["Ifc_Enumeration"] = new FixField { Value = "PH" };
        var model = Open(Al("A1", "JCB_DRA_AL_PR_1B1_004"), pipe, box);
        var plan = FixPlan.Make(w, model);
        Assert.Null(plan.Stop);
        Assert.Equal(2, plan.Ready);
        Assert.Contains("empty", plan.Steps.Single(s => s.State == FixState.Skipped).Note);
        Assert.Contains(plan.Notes, n => n.Contains("maybe"));
        var d = new Drawing(model);
        FixRun.Apply(plan, d);
        Assert.Equal("JCB_DRA_M_PR_SW_1B1_004", d.Names["A1"]);
        Assert.Equal(["B1.Clash_Test_Code=CT-01"], d.Log);

        var result = Path.Combine(Fixtures.TempDir(), "applied.xlsx");
        FixRun.SaveResults(result, plan, File0, "findings.xlsx", "M", new DateTime(2026, 12, 30), "BIM Fix");
        using var wb = new XLWorkbook(result);
        Assert.Contains("2 done, 0 failed, 1 skipped", wb.Worksheet(1).Cell(3, 1).GetString());
    }

    [Theory]
    [InlineData("P2426-1B1-ECH-DD-08001 (1).dwg", true)]
    [InlineData(@"C:\ACC\p2426-1b1-ech-dd-08001.DWG", true)]
    [InlineData("P2426-1B1-ECH-DD-08002.dwg", false)]
    public void The_Excel_works_on_its_own_model_only(string file, bool ok)
    {
        var m = Open(Al("A1", "OLD"));
        m.FileName = file;
        var plan = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "OLD", "NEW")), m);
        Assert.Equal(ok, plan.Stop is null);
        Assert.Equal(ok ? 1 : 0, plan.Ready);
    }

    [Fact]
    public void What_is_not_as_in_the_Excel_is_skipped_with_the_reason()
    {
        var plan = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "OLD", "NEW1"), Row("A2", FixKinds.Name, "Name", "OLD2", "NEW2"), Row("A3", FixKinds.Name, "Name", "OLD3", "NEW3"),
            Row("A4", FixKinds.Name, "Name", "OLD4", "TAKEN"), Row("A5", FixKinds.Name, "Name", "OLD5", "OLD5")),
            Open(Al("A1", "CHANGED"), Al("A2", "OLD2", reference: true), Al("A4", "OLD4"), Al("A5", "OLD5"), Al("A9", "TAKEN")));
        Assert.Equal(0, plan.Ready);
        string Note(int no) => plan.Steps.Single(s => s.Row.No == no).Note;
        Assert.Contains("CHANGED", Note(1));
        Assert.Contains("data shortcut", Note(2));
        Assert.Contains("Not in the open model", Note(3));
        Assert.Contains("already has this name", Note(4));
        Assert.Contains("already has this value", Note(5));
    }

    [Fact]
    public void Names_that_move_up_one_are_made_in_the_right_order()
    {
        var m = Open(Al("A1", "N1"), Al("A2", "N2"), Al("A3", "N3"));
        var plan = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "N1", "N2"), Row("A2", FixKinds.Name, "Name", "N2", "N3"), Row("A3", FixKinds.Name, "Name", "N3", "N4")), m);
        var d = new Drawing(m);
        FixRun.Apply(plan, d);
        Assert.All(plan.Steps, s => Assert.Equal(FixState.Done, s.State));
        Assert.Equal(["N2", "N3", "N4"], d.Names.Values);
    }

    [Fact]
    public void A_skipped_row_keeps_its_name_so_the_row_that_needs_it_is_skipped_too()
    {
        var plan = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "N1", "N2"), Row("A2", FixKinds.Name, "Name", "N2", "N9")), Open(Al("A1", "N1"), Al("A2", "N2"), Al("A9", "N9")));
        Assert.Equal(0, plan.Ready);
    }

    [Fact]
    public void Swapped_names_and_two_rows_with_one_name_are_left_to_the_modeler()
    {
        var swap = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "N1", "N2"), Row("A2", FixKinds.Name, "Name", "N2", "N1")), Open(Al("A1", "N1"), Al("A2", "N2")));
        Assert.All(swap.Steps, s => Assert.Contains("circle", s.Note));
        var twin = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "N1", "N5"), Row("A2", FixKinds.Name, "Name", "N2", "N5")), Open(Al("A1", "N1"), Al("A2", "N2")));
        Assert.Equal(0, twin.Ready);
    }

    [Fact]
    public void Two_alignments_may_each_have_a_profile_with_the_same_name()
    {
        FixObject P(string id, string on) => new() { Id = id, Kind = "Profile", Name = "OLD" + id, Scope = on };
        var rows = new[] { Row("P1", FixKinds.Name, "Name", "OLDP1", "SAME"), Row("P2", FixKinds.Name, "Name", "OLDP2", "SAME") };
        Assert.Equal(2, FixPlan.Make(Book(rows), Open(P("P1", "A1"), P("P2", "A2"))).Ready);
        Assert.Equal(0, FixPlan.Make(Book(rows), Open(P("P1", "A1"), P("P2", "A1"))).Ready);
    }

    [Fact]
    public void Typed_values_have_to_follow_the_project_rules()
    {
        var w = FixWorkbook.Read(Excel());
        Assert.Null(w.Rules.NameProblem("Alignment", "JCB_DRA_M_PR_SW_1B1_004"));
        Assert.Contains("does not follow JCB-HSR-TMP-C3D-Object Naming Convention, Revision 2", w.Rules.NameProblem("Alignment", "my alignment"));
        Assert.Contains("type code", w.Rules.NameProblem("Alignment", "JCB_DRA_SU_PR_SW_1B1_004"));
        Assert.Null(w.Rules.LayerProblem("C-STRM-PIPE-N"));
        Assert.NotNull(w.Rules.LayerProblem("storm pipes"));
        Assert.NotNull(w.Rules.LayerProblem("QQ-STRM-PIPE-N"));
        Assert.Null(w.Rules.ValueProblem("Uniclass_2015_Pr_Code", "Pr_65_52"));
        Assert.Contains("LOIN", w.Rules.ValueProblem("Uniclass_2015_Pr_Code", "Pr_99_99"));
        Assert.Null(w.Rules.ValueProblem("Clash_Test_Code", "anything"));
    }

    [Fact]
    public void A_layer_that_exists_gets_the_objects_and_a_new_one_is_a_rename()
    {
        var m = Open();
        m.Layers.AddRange([new() { Id = "1", Name = "CO" }, new() { Id = "2", Name = "PIPES" }, new() { Id = "3", Name = "C-STRM-PIPE-N" }, new() { Id = "4", Name = "X|A", FromXref = true }, new() { Id = "5", Name = "old" }]);
        var plan = FixPlan.Make(Book(Row("1", FixKinds.Layer, "Layer name", "CO", "C-STRM-PIPE-N"), Row("2", FixKinds.Layer, "Layer name", "PIPES", "C-ROAD-N"),
            Row("4", FixKinds.Layer, "Layer name", "X|A", "C-ROAD-E"), Row("5", FixKinds.Layer, "Layer name", "old", "C-ROAD-N")), m);
        var d = new Drawing(m);
        FixRun.Apply(plan, d);
        Assert.Equal("C-ROAD-N", d.Layers["2"]);
        Assert.Equal(["CO>C-STRM-PIPE-N", "old>C-ROAD-N"], d.Log);
        Assert.Contains("attached drawing", plan.Steps.Single(s => s.Row.Id == "4").Note);
    }

    [Fact]
    public void Fields_Civil_3D_fills_in_or_that_are_not_there_are_skipped()
    {
        var o = new FixObject { Id = "B1", Kind = "Pipe" };
        o.Fields["Auto"] = new FixField { State = FieldState.ReadOnly };
        o.Fields["Later"] = new FixField { State = FieldState.CanAttach, Set = "Classification Parameters" };
        var plan = FixPlan.Make(Book(Row("B1", FixKinds.Ifc, "Auto", "", "A"), Row("B1", FixKinds.Ifc, "Later", "", "A"), Row("B1", FixKinds.Ifc, "Gone", "", "A")), Open(o));
        Assert.Equal([FixState.Skipped, FixState.Ready, FixState.Skipped], plan.Steps.Select(s => s.State));
        Assert.Contains("Classification Parameters", plan.Steps[1].Note);
    }

    [Fact]
    public void One_refusal_does_not_stop_the_others()
    {
        var m = Open(Al("A1", "N1"), Al("A2", "N2"));
        var plan = FixPlan.Make(Book(Row("A1", FixKinds.Name, "Name", "N1", "N5"), Row("A2", FixKinds.Name, "Name", "N2", "N6")), m);
        var d = new Drawing(m);
        d.Names["ghost"] = "N5"; m.Objects["ghost"] = Al("ghost", "N5"); // taken after the plan was made
        FixRun.Apply(plan, d);
        Assert.Equal([FixState.Failed, FixState.Done], plan.Steps.OrderBy(s => s.Row.No).Select(s => s.State));
    }

    [Fact]
    public void An_old_findings_Excel_is_refused_in_plain_words()
    {
        var path = Path.Combine(Fixtures.TempDir(), "old.xlsx");
        XlsxWriter.Write(path, [new XlsxSheet { Name = "Object names", Columns = [("No", 5)] }]);
        Assert.Contains("no sheet 'Fixes to apply'", Assert.Throws<InvalidDataException>(() => FixWorkbook.Read(path)).Message);
    }
}
