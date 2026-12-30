using BimChecker.Core.Rules;

namespace BimChecker.Core.Engine;

public enum ResultStatus
{
    /// <summary>The check ran and everything complies.</summary>
    Pass,
    /// <summary>The check ran and found problems.</summary>
    Fail,
    /// <summary>An assisted check found items a person must look at.</summary>
    Review,
    /// <summary>Could not be checked: the add-in could not read the data, or the project profile has no value yet.</summary>
    NotChecked,
    /// <summary>Out of the project's scope (BIM uses, stage, ticked off, or not this kind of file).</summary>
    NotApplicable,
    /// <summary>Only a person can judge it: a tick box in the report.</summary>
    Manual,
}

/// <summary>One problem on one element (or on the model), with the suggested fix.</summary>
public sealed class Finding
{
    /// <summary>Element id to select / zoom to; null for model-level findings.</summary>
    public string? ElementId { get; set; }
    public string? ElementName { get; set; }
    public string? Category { get; set; }
    /// <summary>What is wrong, in plain words.</summary>
    public string Problem { get; set; } = "";
    /// <summary>Found value, e.g. the current name.</summary>
    public string? Found { get; set; }
    /// <summary>Suggested corrected value (a name, a layer, a value), when one can be built.</summary>
    public string? Suggested { get; set; }
    /// <summary>The suggestion as it is shown: when nothing says the one right value, the team picks from what <see cref="Confirm"/> lists.</summary>
    public string SuggestedShown => Suggested ?? (!ForReview && !string.IsNullOrEmpty(Confirm) ? "The team picks, see Team to confirm" : "");
    /// <summary>The changes in the model that solve this finding, one per field. Null: none that a tool can make, or an object name (see Suggested).</summary>
    public List<ModelFix>? Fixes { get; set; }
    /// <summary>Fix type from the rule (rename, set_property, move_to_layer, remove, highlight, instruction).</summary>
    public string? FixType { get; set; }
    /// <summary>Property the fix writes (for rename: "Name"; for set_property: the parameter).</summary>
    public string? FixProperty { get; set; }
    /// <summary>Snapshot picture of the problem (PNG as a data: URI), added when the report is saved.</summary>
    public string? Image { get; set; }
    /// <summary>Where the wrong field is on the element's picture / sheet (title block checks), for markups.</summary>
    public FieldBox? Box { get; set; }
    /// <summary>Lines explaining this one finding: why it is flagged, what is expected, why this fix. Shown when the finding is selected.</summary>
    public List<string>? Explanation { get; set; }
    /// <summary>What the finding is on, for its text: "splash screen", "title block". Null = the model.</summary>
    public string? On { get; set; }
    /// <summary>What it should be for this file, and where that comes from: "Access Control (MIDP, Discipline Name for P2426-...)".</summary>
    public string? ShouldBe { get; set; }
    /// <summary>What to do about this one finding, with its real values.</summary>
    public string? Action { get; set; }
    /// <summary>The wrong value in words, for the summary: "the Pr title is ... and should be ...".</summary>
    public string? InWords { get; set; }
    /// <summary>Not a failure: listed for the team to accept or reject.</summary>
    public bool ForReview { get; set; }
    /// <summary>What the team has to confirm about the suggested fix (a reading or proposal of ours); null: nothing.</summary>
    public string? Confirm { get; set; }
    /// <summary>"issue", "minor" or "ignore" (geometry checks); null on other checks.</summary>
    public string? Level { get; set; }
    /// <summary>The other elements of the same problem, shown together with this one.</summary>
    public List<string>? OtherIds { get; set; }
    /// <summary>Where the problem is, [x, y, z] in drawing units.</summary>
    public double[]? At { get; set; }
    /// <summary>3D and side view of the problem (geometry checks).</summary>
    public Reference.GeometryPicture? Picture { get; set; }
    /// <summary>Why the team accepts a minor finding, typed in the window and kept for the next check.</summary>
    public string? Justification { get; set; }
    /// <summary>Can be ignored, or minor with a justification.</summary>
    public bool Accepted => Level == Reference.FindingLevels.Ignore || Level == Reference.FindingLevels.Minor && !string.IsNullOrWhiteSpace(Justification);
}

/// <summary>One value to change in the model, for the sheet "Fixes to apply": a layer name, or one parameter of an object.</summary>
public sealed class ModelFix
{
    public required string Field { get; init; }
    public string Now { get; init; } = "";
    /// <summary>The object does not have the parameter at all.</summary>
    public bool Absent { get; init; }
    /// <summary>The suggested value; null when the team has to give it.</summary>
    public string? To { get; init; }
    /// <summary>What the team confirms or picks; null: nothing.</summary>
    public string? Ask { get; init; }
}

public sealed class RuleResult
{
    public required Rule Rule { get; init; }
    public ResultStatus Status { get; set; }
    /// <summary>Short summary: "12 of 340 families do not follow the naming convention".</summary>
    public string Message { get; set; } = "";
    /// <summary>What the rule expects, in words (from the rule describer).</summary>
    public string? Expected { get; set; }
    public string? FixInstruction { get; set; }
    /// <summary>The full name of the document the names were compared with.</summary>
    public string? Document { get; set; }
    public List<Finding> Findings { get; } = [];
    /// <summary>Total failing items, when more were found than are listed.</summary>
    public int FailCount { get; set; }
    public int CheckedCount { get; set; }
}

public sealed class CheckReport
{
    public required string RuleSetName { get; init; }
    public string? ProfileName { get; init; }
    public required ModelSnapshot Model { get; init; }
    public DateTime RunAt { get; init; } = DateTime.Now;
    public bool IncludesProposedRules { get; init; }
    public List<RuleResult> Results { get; } = [];
    /// <summary>The model's design stage and where it comes from: "DCP3 (from the splash screen; the MIDP says DCP1)".</summary>
    public string? Stage { get; set; }
    /// <summary>"Splash screen says DCP3, MIDP says DCP1. ..." when the two differ: shown at the top of the results.</summary>
    public string? StageWarning { get; set; }
    /// <summary>Said when the register lists the model more than once with different stages.</summary>
    public string? StageNote { get; set; }
    /// <summary>What a corrected value has to follow, written in the Excel for the tool that applies the ticked fixes.</summary>
    public Fixes.FixRules? FixRules { get; set; }
    /// <summary>Rules for the other platform (e.g. Revit-only rules on a Civil 3D drawing): not run, not listed, not scored.</summary>
    public int SkippedOtherPlatform { get; set; }
    /// <summary>"Revit" or "Civil 3D": the platform of the skipped rules.</summary>
    public string? OtherPlatformName { get; set; }
    /// <summary>One line for the report, e.g. "12 Revit-only checks skipped"; null when none were skipped.</summary>
    public string? SkippedNote => SkippedOtherPlatform == 0 ? null
        : $"{SkippedOtherPlatform} {OtherPlatformName}-only check{(SkippedOtherPlatform == 1 ? "" : "s")} skipped (this model is checked by the {(OtherPlatformName == "Revit" ? "Civil 3D" : "Revit")} versions).";

    public int Count(ResultStatus s) => Results.Count(r => r.Status == s);

    /// <summary>Pass rate over the rules that ran (pass + fail + review), as a percentage; null when none ran.</summary>
    public double? Score
    {
        get
        {
            int ran = Count(ResultStatus.Pass) + Count(ResultStatus.Fail) + Count(ResultStatus.Review);
            // Findings that can be ignored, and minor ones with a justification, do not lower the score.
            int fine = Count(ResultStatus.Pass) + Results.Count(r => r.Status == ResultStatus.Review && r.Findings.Count > 0 && r.Findings.All(f => f.Accepted));
            return ran == 0 ? null : Math.Round(100.0 * fine / ran, 1);
        }
    }
}
