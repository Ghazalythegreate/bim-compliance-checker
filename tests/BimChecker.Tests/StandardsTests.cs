using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;
using BimChecker.Core.Standards;
using BimChecker.Importer;
using BimChecker.Importer.Standards;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace BimChecker.Tests;

/// <summary>Synthetic standards documents (no client content) in the shapes seen in real BEPs and naming workbooks.</summary>
internal static class StandardsFixtures
{
    public static string Bep(string dir)
    {
        var path = Path.Combine(dir, "XYZ-PLN-BM-000001.docx");
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var styles = main.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = new W.Styles(
            new W.Style(new W.StyleName { Val = "heading 1" }) { StyleId = "Heading1", Type = W.StyleValues.Paragraph },
            new W.Style(new W.StyleName { Val = "heading 2" }) { StyleId = "Heading2", Type = W.StyleValues.Paragraph });
        var body = new W.Body();
        body.Append(Table(["Rev.", "Status"], ["01", "First"], ["02", "Second"]));
        body.Append(Heading("Standards", "Heading1"));
        body.Append(Heading("Model File Size", "Heading2"));
        body.Append(Para("Models should not exceed 250MB."));
        body.Append(Heading("Suitability", "Heading2"));
        body.Append(Para("Table 7 – Suitability Codes"));
        body.Append(Table(["Code", "Description"], ["S0", "Work in progress"], ["S1", "Coordination"], ["S2", "Information"]));
        main.Document = new W.Document(body);
        return path;
    }

    private static W.Paragraph Heading(string text, string style) =>
        new(new W.ParagraphProperties(new W.ParagraphStyleId { Val = style }), new W.Run(new W.Text(text)));

    private static W.Paragraph Para(string text) => new(new W.Run(new W.Text(text)));

    private static W.Table Table(params string[][] rows) =>
        new(rows.Select(r => new W.TableRow(r.Select(c => new W.TableCell(Para(c))))));

    public static string NamingWorkbook(string dir)
    {
        var path = Path.Combine(dir, "naming.xlsx");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Data");
        ws.Cell(2, 2).Value = "Revision no:"; ws.Cell(2, 4).Value = "03";
        // An Excel table with an ABBREVIATION header and a title above it.
        ws.Cell(5, 2).Value = "Architectural";
        ws.Cell(6, 2).Value = "CATEGORIES"; ws.Cell(6, 3).Value = "ABBREVIATION";
        ws.Cell(7, 2).Value = "Walls"; ws.Cell(7, 3).Value = "WAL";
        ws.Cell(8, 2).Value = "Doors"; ws.Cell(8, 3).Value = "DOR";
        ws.Range(6, 2, 8, 3).CreateTable("ArchCats");
        // A table whose code column is only recognisable by its content ("CHARACTERS").
        ws.Cell(5, 6).Value = "MAJOR GROUP"; ws.Cell(5, 7).Value = "CHARACTERS";
        string[][] groups = [["Storm drainage", "STRM"], ["Sanitary sewer", "SANI"], ["Water supply", "WATR"], ["Power", "POWR"]];
        for (int i = 0; i < groups.Length; i++) { ws.Cell(6 + i, 6).Value = groups[i][0]; ws.Cell(6 + i, 7).Value = groups[i][1]; }
        ws.Range(5, 6, 9, 7).CreateTable("MajorGroup");
        // A plain range with a "Discipline Code | Discipline Name" header.
        var pick = wb.AddWorksheet("Picklists");
        pick.Cell(1, 1).Value = "Discipline Code"; pick.Cell(1, 2).Value = "Discipline Name";
        pick.Cell(2, 1).Value = "AR"; pick.Cell(2, 2).Value = "Architectural";
        pick.Cell(3, 1).Value = "ST"; pick.Cell(3, 2).Value = "Structural";
        wb.SaveAs(path);
        return path;
    }
}

public class StandardsDocumentTests
{
    [Fact]
    public void Word_document_keeps_heading_paths_captions_code_tables_and_revision()
    {
        var doc = StandardsDocument.Read(StandardsFixtures.Bep(Fixtures.TempDir()));
        Assert.Equal("PLN-BM-000001", doc.Number);
        Assert.Equal("02", doc.Revision);
        Assert.Contains(doc.Chunks, c => c.Location == "Standards > Model File Size" && c.Text.Contains("250MB"));
        var codes = Assert.Single(doc.CodeTables);
        Assert.Equal("Suitability Codes", codes.Title);
        Assert.Equal("Coordination", codes.Codes["S1"]);
        Assert.Contains("Table 7 – Suitability Codes", codes.Location);
    }

    [Fact]
    public void Excel_code_tables_are_found_by_header_or_by_content()
    {
        var doc = StandardsDocument.Read(StandardsFixtures.NamingWorkbook(Fixtures.TempDir()));
        Assert.Equal("03", doc.Revision);
        var arch = doc.CodeTables.Single(t => t.Id == "ArchCats");
        Assert.Equal("Architectural CATEGORIES", arch.Title);
        Assert.Equal("Walls", arch.Codes["WAL"]);
        var major = doc.CodeTables.Single(t => t.Id == "MajorGroup");
        Assert.Equal("Storm drainage", major.Codes["STRM"]);
        var disc = doc.CodeTables.Single(t => t.Title == "Discipline");
        Assert.Equal("Structural", disc.Codes["ST"]);
        // Rows inside code tables are not repeated in the text.
        Assert.DoesNotContain(doc.Chunks, c => c.Text.Contains("Sanitary sewer"));
    }

    [Fact]
    public void Revision_comes_from_the_file_name_after_the_series_and_generic_list_titles_use_the_sheet_name()
    {
        var dir = Fixtures.TempDir();
        var path = Path.Combine(dir, "XX00000000000M-S00001-ABC-XX-BDS-PC-000001-09_Master_Lists.xlsx");
        using (var wb = new XLWorkbook())
        {
            foreach (var (sheet, codes) in new[] { ("Volume system", new[] { "XX", "ZZ", "M1" }), ("Originator", new[] { "ABC", "DEF", "GHI" }) })
            {
                var ws = wb.AddWorksheet(sheet);
                ws.Cell(1, 1).Value = "Code"; ws.Cell(1, 2).Value = "Description";
                for (int i = 0; i < codes.Length; i++) { ws.Cell(i + 2, 1).Value = codes[i]; ws.Cell(i + 2, 2).Value = "Item " + i; }
            }
            // A history table with a note between revisions: the last revision still wins.
            var h = wb.AddWorksheet("History");
            h.Cell(1, 1).Value = "Revision Number"; h.Cell(1, 2).Value = "Details";
            h.Cell(2, 1).Value = "01"; h.Cell(3, 1).Value = "08 DMP"; h.Cell(4, 1).Value = "09";
            wb.SaveAs(path);
        }
        var doc = StandardsDocument.Read(path);
        Assert.Equal("09", doc.Revision);
        Assert.Equal(["Originator", "Volume system"], doc.CodeTables.Select(t => t.Title).Order().ToArray());
        Assert.Equal(2, doc.CodeTables.Select(t => t.Key).Distinct().Count());
    }
}

public class NamingSchemeTests
{
    private static readonly DictionaryCodeLists Codes = new(new()
    {
        ["disc"] = new() { ["AR"] = "Architectural", ["ST"] = "Structural", ["FL"] = "Fire & Life Safety" },
        ["arCats"] = new() { ["WAL"] = "Walls", ["DOR"] = "Doors" },
        ["stCats"] = new() { ["FLO"] = "Floors", ["COL"] = "Columns" },
    });

    private static NamingScheme Scheme() => new()
    {
        Name = "Object",
        MaxLength = 50,
        AllowedCharacters = "[A-Za-z0-9_-]",
        Fields =
        [
            new() { Name = "Discipline", CodeLists = ["disc"] },
            new() { Name = "Category", Separator = "-", DependsOn = "Discipline", CodeListByValue = new() { ["AR"] = "arCats", ["ST"] = "stCats" } },
            new() { Name = "SubCategory", Separator = "-", Pattern = "[A-Z][A-Za-z0-9]*", Optional = true },
            new() { Name = "Descriptor", Separator = "_", Pattern = "[A-Za-z0-9]+(?:[_-][A-Za-z0-9]+)*" },
        ],
    };

    [Theory]
    [InlineData("ST-FLO-Slab_300mm")]
    [InlineData("AR-WAL_Partition")]
    public void Valid_names_pass_with_and_without_the_optional_field(string name)
    {
        var d = Scheme().Diagnose(name, Codes);
        Assert.True(d.Ok, string.Join("; ", d.Problems));
        Assert.Matches(Scheme().ToRegex(Codes), name);
    }

    [Fact]
    public void Wrong_codes_get_a_suggested_name_from_the_dependent_list()
    {
        var d = Scheme().Diagnose("AR-FLO-Slab_300mm", Codes);   // FLO is a structural category, not architectural
        Assert.False(d.Ok);
        Assert.Contains(d.Problems, p => p.Contains("'FLO' is not a valid Category code for Discipline AR"));

        var byMeaning = Scheme().Diagnose("ST-Columns_400x400", Codes);
        Assert.Equal("ST-COL_400x400", byMeaning.SuggestedName);
    }

    [Fact]
    public void A_written_na_is_reported_and_dropped_from_the_suggestion()
    {
        var scheme = Scheme() with { Fields = Scheme().Fields.Select(f => f.Name == "SubCategory" ? f with { NotApplicable = "n/a" } : f).ToList(), AllowedCharacters = "[A-Za-z0-9_/-]" };
        var d = scheme.Diagnose("AR-WAL-n/a_Partition", Codes);
        Assert.False(d.Ok);
        Assert.Contains(d.Problems, p => p.Contains("Leave 'SubCategory' out"));
        Assert.Equal("AR-WAL_Partition", d.SuggestedName);
    }

    [Fact]
    public void Spaces_length_and_case_are_reported()
    {
        var d = Scheme().Diagnose("ar-WAL_Partition wall", Codes);
        Assert.False(d.Ok);
        Assert.Contains(d.Problems, p => p.Contains("(space)"));
        Assert.Equal("AR-WAL_PartitionWall", d.SuggestedName);
        Assert.Equal("{Discipline}-{Category}[-{SubCategory}]_{Descriptor}", Scheme().ToTemplate());
    }

    // File numbers glue fields together: WBS code + lifecycle letter, package + drawing type + number.
    private static readonly DictionaryCodeLists FileCodes = new(new()
    {
        ["disc"] = new() { ["CE"] = "Civil Engineering", ["AR"] = "Architectural" },
        ["pkg"] = new() { ["00"] = "General", ["01"] = "Substructure" },
        ["dwgType"] = new() { ["0"] = "General", ["1"] = "Overall Plan" },
    });

    private static NamingScheme FileScheme() => new()
    {
        Name = "Drawing / model",
        Fields =
        [
            new() { Name = "WBS", Values = ["AA00010000001", "BB00020000002"] },
            new() { Name = "Lifecycle", Values = ["D", "C"] },
            new() { Name = "Discipline", Separator = "-", CodeLists = ["disc"] },
            new() { Name = "Package", Separator = "-", CodeLists = ["pkg"] },
            new() { Name = "DrawingType", CodeLists = ["dwgType"] },
            new() { Name = "Number", Pattern = "[0-9]{3}" },
            new() { Name = "Revision", Separator = "-", Pattern = "0[1-9]|[1-9][0-9]", Optional = true },
        ],
    };

    [Theory]
    [InlineData("AA00010000001D-CE-001020")]
    [InlineData("BB00020000002C-AR-000001-02")]
    public void Fields_without_separators_are_split_by_their_codes(string name)
    {
        var d = FileScheme().Diagnose(name, FileCodes);
        Assert.True(d.Ok, string.Join("; ", d.Problems));
        Assert.Matches(FileScheme().ToRegex(FileCodes), name);
    }

    [Fact]
    public void A_wrong_glued_code_keeps_its_width_and_long_codes_get_no_guessed_replacement()
    {
        var d = FileScheme().Diagnose("ZZ99990000009D-CI-001020", FileCodes);
        Assert.False(d.Ok);
        Assert.Contains(d.Problems, p => p.Contains("'ZZ99990000009' is not a valid WBS code"));
        Assert.Contains(d.Problems, p => p.Contains("'CI' is not a valid Discipline code"));
        Assert.DoesNotContain(d.Problems, p => p.Contains("Lifecycle"));
        Assert.StartsWith("<WBS>D-", d.SuggestedName);
    }

    [Fact]
    public void Underscores_used_instead_of_the_scheme_separator_are_replaced_in_the_suggestion()
    {
        var scheme = new NamingScheme
        {
            Name = "Civil 3D object", AllowedCharacters = "[A-Z0-9-]",
            Fields =
            [
                new() { Name = "Originator", Pattern = "[A-Z]{3}" },
                new() { Name = "Discipline", Separator = "-", Values = ["TRN", "UTI"] },
                new() { Name = "Type", Separator = "-", Values = ["SU", "N", "S-C"] },
                new() { Name = "Function", Separator = "-", Values = ["FGL", "PW", "PW-TRAN"] },
                new() { Name = "Sequence", Separator = "-", Pattern = "[0-9]{3}" },
            ],
        };
        var codes = new DictionaryCodeLists(new());
        Assert.True(scheme.Diagnose("JCB-UTI-N-PW-TRAN-001", codes).Ok);
        var d = scheme.Diagnose("JCB_UTI_N_PW-TRAN_001", codes);
        Assert.False(d.Ok);
        Assert.Contains(d.Problems, p => p.Contains("'Discipline' should follow '-', found '_'"));
        Assert.Equal("JCB-UTI-N-PW-TRAN-001", d.SuggestedName);
    }
}

public class QcStageTests
{
    [Fact]
    public void Pre_submission_rules_are_off_until_the_project_turns_that_stage_on()
    {
        var rule = new Rule
        {
            Id = "X-1-REV", Title = "Revision suffix", Stage = QcStages.PreSubmission,
            Source = new RuleSource { Checklist = "EDMS", Text = "Revision at the end" },
        };
        var profile = new ProjectProfile(JsonNode.Parse("""{ "scope": { "bimUses": ["designAuthoring"] } }""")!);
        var off = Applicability.For(rule, profile);
        Assert.False(off.Applies);
        Assert.Contains("workflow 2", off.Reason);

        var on = new ProjectProfile(JsonNode.Parse("""{ "scope": { "stages": ["main", "preSubmission"] } }""")!);
        Assert.True(Applicability.For(rule, on).Applies);
        Assert.True(Applicability.For(rule with { Stage = null }, profile).Applies);
    }

    [Fact]
    public void Document_filters_are_profile_references_and_described()
    {
        var rule = new Rule
        {
            Id = "X-2D", Title = "No coordinate system on 2D drawings",
            Source = new RuleSource { Checklist = "Project", Text = "2D drawings have no coordinate system" },
            Check = new CheckSpec { Type = CheckTypes.DocumentValue, Property = "CoordinateSystem", Expected = "",
                                    DocumentWhere = new() { ["ModelKind"] = "^2D$", ["FileName"] = "$profile.naming.drawingFile" } },
        };
        Assert.Contains("$profile.naming.drawingFile", RuleSetLoader.ProfileReferences(rule));
        var text = RuleDescriber.Describe(rule.Check);
        Assert.Contains("empty (not set)", text);
        Assert.Contains("Only for files where the model kind is 2D and the file name follows the project's drawing file naming convention.", text);
    }
}

public class ExtractionAndCoverageTests
{
    private static RuleSet Rules() => new()
    {
        Name = "Test",
        Rules =
        [
            new Rule { Id = "T-1", Title = "File size", Source = new() { Checklist = "c", Text = "Size as per BEP" },
                       Check = new() { Type = CheckTypes.DocumentValue, Property = "FileSizeMb", Expected = "<= $profile.limits.fileSizeMb" } },
            new Rule { Id = "T-2", Title = "Family names", Source = new() { Checklist = "c", Text = "Names as per BEP" },
                       Check = new() { Type = CheckTypes.PropertyPattern, Target = new() { Kind = "Family" }, Property = "Name", Pattern = "$profile.naming.family" },
                       Fix = new() { Type = FixTypes.Rename, Template = "$profile.naming.familyTemplate" } },
            new Rule { Id = "T-3", Title = "Units", Source = new() { Checklist = "c", Text = "Units as per BEP" },
                       Check = new() { Type = CheckTypes.DocumentValue, Property = "LengthUnit", Expected = "$profile.units.length" } },
            new Rule { Id = "T-4", Title = "Cost codes", BimUses = [BimUses.Cost5D], Source = new() { Checklist = "c", Text = "BoQ codes" },
                       Check = new() { Type = CheckTypes.PropertyRequired, Properties = ["$profile.boq.parameters"] } },
        ],
    };

    private static DocumentExtraction Bep() => new()
    {
        Document = "PLN-BM-000001", Revision = "02",
        Values =
        [
            new() { Key = "limits.fileSizeMb", ValueJson = "250", Location = "Standards > Model File Size", Quote = "Models should not exceed 250MB.", Confidence = "high" },
            new() { Key = "units.length", ValueJson = "\"Millimeters\"", Location = "Units", Quote = "Length mm", Confidence = "high" },
            new() { Key = "scope.bimUses", ValueJson = "[\"designAuthoring\",\"3dCoordination\"]", Location = "BIM uses", Quote = "...", Confidence = "high" },
        ],
        NamingSchemes =
        [
            new() { Key = "objects", Name = "Objects", Location = "Table 9", Quote = "Discipline-Descriptor",
                    Fields = [new() { Name = "Discipline", CodeTables = ["Picklists!A1"] }, new() { Name = "Descriptor", Separator = "_", Pattern = "[A-Z][A-Za-z0-9]*" }],
                    Examples = ["AR_Door", "XX_Door"],
                    Targets = [new("naming.family", "naming.familyTemplate")] },
        ],
    };

    private static DocumentExtraction Appendix() => new()
    {
        Document = "STD-BM-000002", Revision = "01",
        Values = [new() { Key = "units.length", ValueJson = "\"Meters\"", Location = "Data!B3", Quote = "m", Confidence = "medium" }],
    };

    [Fact]
    public void Approved_values_and_schemes_reach_the_profile_with_sources_and_conflicts_are_kept()
    {
        var dir = Fixtures.TempDir();
        var docs = new[] { StandardsDocument.Read(StandardsFixtures.Bep(dir)), StandardsDocument.Read(StandardsFixtures.NamingWorkbook(dir)) };
        var needed = StandardsExtractor.NeededKeys(Rules(), null);
        var merge = StandardsMerge.Build([(docs[0], Bep()), (docs[1], Appendix())], needed);

        Assert.True(merge.Keys.Single(k => k.Key == "units.length").IsConflict);
        Assert.Contains(merge.Gaps, g => g.Key == "boq.parameters");
        Assert.DoesNotContain(merge.Gaps, g => g.Key == "naming.family");

        var review = Path.Combine(dir, "review.xlsx");
        ExtractionWorkbook.Write(merge, needed, review);
        using (var wb = new XLWorkbook(review))
        {
            var tested = wb.Worksheet("Naming schemes").Cell(2, 7).GetString();
            Assert.Contains("✓ AR_Door", tested);
            Assert.Contains("✗ XX_Door", tested);
            foreach (var row in wb.Worksheet("Values").RowsUsed().Skip(1))
            {
                var key = row.Cell(2).GetString();
                // Approve the file size and BIM uses; leave the unit conflict undecided; approve the scheme.
                if (key is "limits.fileSizeMb" or "scope.bimUses") row.Cell(1).Value = "Approve";
            }
            wb.Worksheet("Naming schemes").Cell(2, 1).Value = "Approve";
            wb.Save();
        }

        var profilePath = Path.Combine(dir, "profile.json");
        File.WriteAllText(profilePath, "{}");
        var result = ExtractionWorkbook.Apply(review, profilePath);
        Assert.Equal(2, result.ValuesSaved);
        Assert.Equal(1, result.SchemesSaved);
        Assert.Contains("units.length", result.Conflicts);

        var profile = ProjectProfile.Load(profilePath);
        Assert.Equal(250, profile.Get("limits.fileSizeMb")!.GetValue<int>());
        Assert.Equal("Models should not exceed 250MB.", profile.Root["_sources"]!["limits.fileSizeMb"]!["quote"]!.ToString());
        Assert.Matches(profile.ResolveString("$profile.naming.family")!, "ST_Beam");
        Assert.Equal("{Discipline}_{Descriptor}", profile.ResolveString("$profile.naming.familyTemplate"));
        Assert.Equal("Structural", new ProfileStandards(profile).Codes("discipline")["ST"]);

        var rows = RuleCoverage.For(Rules(), profile).ToDictionary(r => r.Rule.Id);
        Assert.Equal(CoverageStatus.Supplied, rows["T-1"].Status);
        Assert.Equal(CoverageStatus.Supplied, rows["T-2"].Status);
        Assert.Equal(CoverageStatus.Conflict, rows["T-3"].Status);
        Assert.Equal(CoverageStatus.NotApplicable, rows["T-4"].Status);   // 5D is not in the approved BIM uses
        Assert.Contains("PLN-BM-000001 rev 02", rows["T-1"].Sources.Single());
        Assert.False(RuleCoverage.Keys(Rules(), profile).Single(k => k.Key == "boq.parameters").InScope);
    }

    [Fact]
    public void Replay_matches_documents_by_number()
    {
        var doc = StandardsDocument.Read(StandardsFixtures.Bep(Fixtures.TempDir()));
        var replay = new ReplayStandardsExtractor(new ExtractionFile { Documents = [Bep()] });
        var result = replay.ExtractAsync(doc, []).Result;
        Assert.Equal(3, result.Values.Count);
    }

    [Fact]
    public void Replay_prefers_the_file_name_over_a_shared_document_number()
    {
        // An appendix shares its parent's number: the main PDF must get its own entry, not the appendix's.
        var appendix = new DocumentExtraction { Document = "P2426-AUH-GAM-PL-00003", File = "P2426-AUH-GAM-PL-00003_-_Appendix_A.xlsx", Notes = ["appendix"] };
        var main = new DocumentExtraction { Document = "P2426-AUH-GAM-PL-00003", File = "P2426-AUH-GAM-PL-00003.pdf", Notes = ["main"] };
        var replay = new ReplayStandardsExtractor(new ExtractionFile { Documents = [appendix, main] });
        StandardsDocument Doc(string name) => new() { Path = name, Name = name, Number = "P2426-AUH-GAM-PL-00003" };
        Assert.Equal("main", replay.ExtractAsync(Doc("P2426-AUH-GAM-PL-00003.pdf"), []).Result.Notes.Single());
        Assert.Equal("appendix", replay.ExtractAsync(Doc("P2426-AUH-GAM-PL-00003_-_Appendix_A.xlsx"), []).Result.Notes.Single());
    }
}

public class TallTitleBlockChecklistTests
{
    [Fact]
    public void Header_below_a_tall_title_block_and_sections_in_the_number_column_are_read()
    {
        var path = Path.Combine(Fixtures.TempDir(), "tall.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("CHECKLIST");
            for (int r = 1; r <= 18; r++) ws.Cell(r, 1).Value = $"Title block line {r}";
            ws.Cell(20, 1).Value = "No"; ws.Cell(20, 3).Value = "Requirement"; ws.Cell(20, 8).Value = "Comments";
            ws.Cell(21, 1).Value = "1.1-Submission"; ws.Cell(21, 8).Value = "CHECK";
            ws.Cell(22, 1).Value = "1.1.1"; ws.Cell(22, 3).Value = "Native files are submitted";
            ws.Cell(23, 1).Value = "1.2 - Units";
            ws.Cell(24, 1).Value = "1.2.1"; ws.Cell(24, 3).Value = "Units as per the plan";
            wb.SaveAs(path);
        }
        var items = ExcelChecklistReader.Read(path);
        Assert.Equal(2, items.Count);
        Assert.Equal(("1.1.1", "Submission"), (items[0].Ref, items[0].Category));
        Assert.Equal(("1.2.1", "Units"), (items[1].Ref, items[1].Category));
    }
}
