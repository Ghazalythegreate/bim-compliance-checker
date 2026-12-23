using System.Text.Json;
using System.Text.Json.Serialization;

namespace BimChecker.Core.Rules;

/// <summary>Which authoring tool a rule applies to.</summary>
public enum Platform { Any, Revit, Civil3D }

public enum Severity { Low, Medium, High }

/// <summary>How much of the checkpoint the tool can verify by itself.</summary>
public enum Automation
{
    /// <summary>The tool decides pass/fail on its own.</summary>
    Automated,
    /// <summary>The tool gathers evidence (lists, snapshots); a person decides.</summary>
    Assisted,
    /// <summary>Only a person can judge it; it appears in the report as a manual tick box.</summary>
    Manual,
}

/// <summary>Human-in-the-loop state of a rule. Only Approved rules are run.</summary>
public enum RuleStatus { Proposed, Approved, Rejected }

/// <summary>
/// One checkable requirement, traced back to the line of the client checklist it came from.
/// </summary>
public sealed record Rule
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public Platform Platform { get; init; } = Platform.Any;
    public string? Category { get; init; }
    public Severity Severity { get; init; } = Severity.Medium;
    public Automation Automation { get; init; } = Automation.Manual;
    public RuleStatus Status { get; init; } = RuleStatus.Proposed;

    /// <summary>
    /// BIM uses this rule belongs to (see <see cref="BimUses"/>). Empty = applies to every project.
    /// A project whose scope has none of them marks the rule "Not applicable".
    /// </summary>
    public List<string>? BimUses { get; init; }

    /// <summary>
    /// QC stage (see <see cref="QcStages"/>). Empty = the main QC run (workflow 1). A pre-submission rule
    /// (workflow 2, e.g. the revision suffix added after approval) runs only when the project turns that stage on.
    /// </summary>
    public string? Stage { get; init; }

    /// <summary>Where the rule came from in the client's checklist.</summary>
    public required RuleSource Source { get; init; }

    /// <summary>What to check. Null for manual rules.</summary>
    public CheckSpec? Check { get; init; }

    /// <summary>What to suggest when the check fails.</summary>
    public FixSpec? Fix { get; init; }

    /// <summary>Why the proposer chose this mapping; shown to the reviewer.</summary>
    public string? Rationale { get; init; }

    public string? ReviewerNote { get; init; }
}

public sealed record RuleSource
{
    public required string Checklist { get; init; }
    public string? Sheet { get; init; }
    public string? Ref { get; init; }
    public required string Text { get; init; }
}

/// <summary>
/// Which elements a check looks at. All given fields must match (AND).
/// </summary>
public sealed record Selector
{
    /// <summary>Element kind, e.g. "Pipe", "Structure", "PressureFitting", "FamilyInstance", "View", "Sheet", "Layer", "Alignment".</summary>
    public string? Kind { get; init; }
    /// <summary>Several kinds: an element of any of them is checked, e.g. ["Surface", "Alignment", "Corridor"].</summary>
    public List<string>? Kinds { get; init; }
    /// <summary>Revit category or Civil 3D object class filter, e.g. "Walls", "Pipe Networks".</summary>
    public string? Category { get; init; }
    /// <summary>Extra property equality filters, e.g. { "NetworkName": "Storm*" }. Values support * wildcards.</summary>
    public Dictionary<string, string>? Where { get; init; }
}

/// <summary>
/// A check the engine knows how to run. <see cref="Type"/> must be one of <see cref="CheckTypes.All"/>.
/// String values that start with "$profile." are read from the project profile at run time.
/// </summary>
public sealed record CheckSpec
{
    public required string Type { get; init; }
    public Selector? Target { get; init; }
    /// <summary>Property or field to test: "Name", "Layer", "TypeName", or a parameter / property-set name.</summary>
    public string? Property { get; init; }
    public List<string>? Properties { get; init; }
    /// <summary>Regex, or "$profile.naming.xxx".</summary>
    public string? Pattern { get; init; }
    /// <summary>Allowed or forbidden values, or a single "$profile.xxx" reference.</summary>
    public List<string>? Values { get; init; }
    /// <summary>
    /// Expected value for document_value checks. May start with a comparison (&lt;=, &gt;=, &lt;, &gt;),
    /// e.g. "&lt;= $profile.limits.fileSizeMb".
    /// </summary>
    public string? Expected { get; init; }

    /// <summary>
    /// Runs the check only on files whose document values match: property → regex (or "$profile.xxx"),
    /// e.g. { "ModelKind": "^3D$" } for 3D models only. Other files report "Not applicable".
    /// ModelKind is set by the add-in from the content: every Revit model is 3D; a Civil 3D drawing is 3D when it
    /// holds 3D Civil 3D objects (surfaces, corridors, pipe/pressure networks, feature lines, 3D solids), otherwise 2D.
    /// </summary>
    public Dictionary<string, string>? DocumentWhere { get; init; }
    public double? Max { get; init; }

    /// <summary>
    /// property_pattern only: names that fail the pattern but match this regex are not failed; they are listed for the
    /// team to accept or reject (status Review). E.g. Civil 3D's default profile names, which add the alignment name.
    /// </summary>
    public string? ReviewPattern { get; init; }
    /// <summary>Suggested name for a ReviewPattern match, built from its named groups: "{pre}_{rest}".</summary>
    public string? ReviewSuggest { get; init; }
    /// <summary>Plain note for a ReviewPattern match, shown as the finding's problem.</summary>
    public string? ReviewNote { get; init; }
    /// <summary>Named collection for collection checks, e.g. "styles.pipe", "views.notOnSheets", "warnings".</summary>
    public string? Collection { get; init; }

    /// <summary>
    /// field_match only: the field (or "$profile.xxx" list of field names) on each target whose value names its register
    /// row, e.g. the drawing number on a sheet's title block. Without it the row is found by the model's file name.
    /// </summary>
    public string? RegisterKey { get; init; }
    /// <summary>
    /// field_match only: how the field is compared with Expected. "equal" (default: same text, case and spaces ignored);
    /// "stage" (as "equal", but the same control point in other words is listed for review, not failed);
    /// "lines" (as "equal", but "_" and line breaks are ignored: a title split over lines at the register's "_");
    /// "folder" (the expected value must appear in the model file's folder path; a miss is listed for review).
    /// </summary>
    public string? Compare { get; init; }
    /// <summary>
    /// property_required only: the design stages the values are required at (DCP2, DCP3...). At any other stage the check is
    /// not applicable and nothing is listed; when the model's stage is not known it is "not checked", with the reason.
    /// </summary>
    public List<string>? Stages { get; init; }
    /// <summary>property_required only: stages where the values are not asked for yet. Unlike Stages, an unknown stage is checked.</summary>
    public List<string>? NotAtStages { get; init; }
    /// <summary>property_required only: texts that count as "not filled in" (PH, TBC...), or a "$profile.xxx" list.</summary>
    public List<string>? Placeholders { get; init; }
    /// <summary>property_required only: only objects whose Uniclass code is one of these, e.g. the maintainable assets of the LOIN Matrix.</summary>
    public List<string>? OnlyCodes { get; init; }
    /// <summary>field_match only: every line of the field must be at most this many characters.</summary>
    public int? MaxLineLength { get; init; }
}

/// <summary>A suggested correction. Never applied without the user's approval.</summary>
public sealed record FixSpec
{
    public required string Type { get; init; }
    /// <summary>For rename: a template such as "{Discipline}-{Kind}-{Size}" or "$profile.naming.xxxTemplate".</summary>
    public string? Template { get; init; }
    public string? Property { get; init; }
    public string? Value { get; init; }
    /// <summary>Plain-language instruction shown to the reviewer.</summary>
    public string? Instruction { get; init; }
    /// <summary>
    /// property_required only: a profile table that suggests the missing values, e.g. "$profile.uniclass.civil3d"
    /// (Uniclass Ss/Pr codes and titles by object kind and function code, from the LOIN Matrix).
    /// </summary>
    public string? SuggestFrom { get; init; }
    /// <summary>Capture a highlighted snapshot of failing elements as evidence.</summary>
    public bool Snapshot { get; init; }
}

/// <summary>What a rule set is for.</summary>
public enum RuleSetPurpose
{
    /// <summary>Client QA/QC checklist: run against design models.</summary>
    ModelQa,
    /// <summary>
    /// Template specification (e.g. a template-creation proposal): describes what a DWT / RTE must contain.
    /// A template-builder agent uses it to create the template; the checker uses it to verify a template file.
    /// Never run against design models.
    /// </summary>
    TemplateSpec,
}

public sealed record RuleSet
{
    public string SchemaVersion { get; init; } = "1.1";
    public required string Name { get; init; }
    public RuleSetPurpose Purpose { get; init; } = RuleSetPurpose.ModelQa;
    public string? Client { get; init; }
    /// <summary>
    /// Which checking tool this rule set belongs to: "splash" (splash screen, models), "titleblocks" (drawing title
    /// blocks), "model" (set-up and naming: units, coordinates, purging, file, layers, object names), "graphical"
    /// (geometry, connections, plus the built-in geometry checks) or "nongraphical" (Uniclass, LOI parameters).
    /// Each tool is run on its own: a tab in Civil 3D, a button in Revit, from the command line and later from the
    /// MCP server. Null: a single rule set that holds everything.
    /// </summary>
    public string? Tool { get; init; }
    public string? Description { get; init; }
    public List<RuleSource>? Checklists { get; init; }
    public required List<Rule> Rules { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
