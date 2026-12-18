using System.Text.Json.Nodes;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;
using Xunit;

namespace BimChecker.Tests;

public class EngineTests
{
    private static Rule R(string id, CheckSpec check, Platform p = Platform.Any, FixSpec? fix = null, Automation a = Automation.Automated) => new()
    {
        Id = id, Title = id, Platform = p, Automation = a, Check = check, Fix = fix,
        Source = new RuleSource { Checklist = "Test", Text = id },
    };

    private static ProjectProfile Profile()
    {
        var p = new ProjectProfile(JsonNode.Parse("""
        {
          "coordinates": { "system": "UTM84-38N", "surveyPoint": "0,0,0" },
          "units": { "length": "Millimeters" },
          "limits": { "fileSizeMb": 300 },
          "views": { "navisworks": "TODO: name of the Navisworks view" },
          "classification": { "parameters": ["Uniclass_2015_Ss_Code"], "pattern": "^Ss_\\d{2}_\\d{2}(_\\d{2}){0,2}$" },
          "scope": { "bimUses": ["designAuthoring"] }
        }
        """)!);
        var st = new ProfileStandards(p);
        st.SetScheme("family", new NamingScheme
        {
            Name = "Family",
            Fields =
            [
                new() { Name = "Discipline", Values = ["AR", "ST"] },
                new() { Name = "Category", Separator = "-", Values = ["WAL", "DOR"] },
                new() { Name = "Descriptor", Separator = "-", Pattern = "[A-Za-z0-9]+(?:_[A-Za-z0-9]+)*" },
            ],
        }, "naming.family", "naming.familyTemplate");
        return p;
    }

    private static ModelSnapshot Model()
    {
        var m = new ModelSnapshot { Platform = "revit", FileName = "Test" };
        m.Document["CoordinateSystem"] = "EPSG:32638";
        m.Document["LengthUnit"] = "Millimeters";
        m.Document["FileSizeMb"] = "412.5";
        m.Document["SurveyPoint"] = "0.000,0.000,0.000";
        m.Document["ModelKind"] = "3D";
        m.Elements.Add(new SnapshotElement { Id = "1", Kind = "Family", Name = "AR-WAL-Concrete_200mm", Category = "Walls" });
        m.Elements.Add(new SnapshotElement { Id = "2", Kind = "Family", Name = "AR_WALL-Concrete", Category = "Walls" });
        m.Elements.Add(new SnapshotElement { Id = "3", Kind = "FamilyInstance", Name = "Door 1", Category = "Doors", Props = { ["Uniclass_2015_Ss_Code"] = "Ss_25_30_20" } });
        m.Elements.Add(new SnapshotElement { Id = "4", Kind = "FamilyInstance", Name = "Door 2", Category = "Doors", Props = { ["Uniclass_2015_Ss_Code"] = "" } });
        m.Add("warnings", "Elements overlap", "5");
        m.Add("warnings", "Room not enclosed", "6");
        m.Collection("views").Add(new SnapshotItem { Name = "Home" });
        return m;
    }

    private static RuleResult Run(Rule rule) =>
        new CheckRunner(new RuleSet { Name = "T", Rules = [rule] }, Profile()).Run(Model()).Results.Single();

    [Fact]
    public void Coordinate_system_codes_in_different_notations_match()
    {
        var r = Run(R("cs", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "CoordinateSystem", Expected = "$profile.coordinates.system" }));
        Assert.Equal(ResultStatus.Pass, r.Status);
    }

    [Fact]
    public void Numeric_limits_and_points_are_compared()
    {
        var size = Run(R("size", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "FileSizeMb", Expected = "<= $profile.limits.fileSizeMb" }));
        Assert.Equal(ResultStatus.Fail, size.Status);
        Assert.Contains("412.5", size.Message);
        var sp = Run(R("sp", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "SurveyPoint", Expected = "$profile.coordinates.surveyPoint" }));
        Assert.Equal(ResultStatus.Pass, sp.Status);
    }

    [Fact]
    public void Naming_failures_carry_the_corrected_name()
    {
        var r = Run(R("fam", new CheckSpec { Type = CheckTypes.PropertyPattern, Target = new Selector { Kind = "Family" }, Property = "Name", Pattern = "$profile.naming.family" },
            fix: new FixSpec { Type = FixTypes.Rename, Template = "$profile.naming.familyTemplate" }));
        Assert.Equal(ResultStatus.Fail, r.Status);
        var f = Assert.Single(r.Findings);
        Assert.Equal("2", f.ElementId);
        Assert.Equal("AR-WAL-Concrete", f.Suggested);
    }

    [Fact]
    public void Logical_classification_property_uses_the_profile_parameter_name()
    {
        var r = Run(R("cls", new CheckSpec { Type = CheckTypes.PropertyPattern, Target = new Selector { Kind = "FamilyInstance" }, Property = "Classification.Uniclass.Ss.Number", Pattern = "$profile.classification.pattern" }));
        Assert.Equal(ResultStatus.Fail, r.Status);
        Assert.Equal("4", Assert.Single(r.Findings).ElementId);
    }

    [Fact]
    public void Missing_profile_values_and_unread_data_are_not_checked_rather_than_failed()
    {
        var todo = Run(R("nav", new CheckSpec { Type = CheckTypes.CollectionContains, Collection = "views", Values = ["$profile.views.navisworks"] }));
        Assert.Equal(ResultStatus.NotChecked, todo.Status);
        Assert.Contains("views.navisworks", todo.Message);
        var unread = Run(R("sch", new CheckSpec { Type = CheckTypes.CollectionMaxCount, Collection = "schedules", Max = 0 }));
        Assert.Equal(ResultStatus.NotChecked, unread.Status);
    }

    [Fact]
    public void Collection_limits_list_the_items_and_assisted_rules_ask_for_review()
    {
        var r = Run(R("warn", new CheckSpec { Type = CheckTypes.CollectionMaxCount, Collection = "warnings", Max = 1 }, a: Automation.Assisted));
        Assert.Equal(ResultStatus.Review, r.Status);
        Assert.Equal(2, r.Findings.Count);
    }

    [Fact]
    public void Document_filters_and_platform_limit_where_rules_run()
    {
        var twoD = R("2d", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "CoordinateSystem", Expected = "", DocumentWhere = new() { ["ModelKind"] = "^2D$" } });
        Assert.Equal(ResultStatus.NotApplicable, Run(twoD).Status);
        var c3d = R("c3d", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "LengthUnit", Expected = "m" }, Platform.Civil3D);
        var skipped = new CheckRunner(new RuleSet { Name = "T", Rules = [c3d] }, Profile()).Run(Model());
        Assert.Empty(skipped.Results);   // other-platform rules are left out of the list and the score
        Assert.Equal(1, skipped.SkippedOtherPlatform);
        Assert.StartsWith("1 Civil 3D-only check skipped", skipped.SkippedNote);
    }

    [Fact]
    public void Snapshot_round_trips_through_json_and_report_renders()
    {
        var m = ModelSnapshot.FromJson(Model().ToJson());
        Assert.Equal("EPSG:32638", m.Document["coordinatesystem"]);
        var report = new CheckRunner(new RuleSet { Name = "T", Rules = [R("cs", new CheckSpec { Type = CheckTypes.DocumentValue, Property = "LengthUnit", Expected = "mm" })] }, Profile()).Run(m);
        Assert.Equal(ResultStatus.Pass, report.Results.Single().Status);
        Assert.Contains("BIM compliance check", HtmlReport.Build(report));
        Assert.StartsWith("Rule,Ref,Status", HtmlReport.Csv(report));
    }
}
