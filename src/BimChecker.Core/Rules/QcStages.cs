using BimChecker.Core;
namespace BimChecker.Core.Rules;

/// <summary>
/// QC stages. The main run (workflow 1) reviews files as they are worked on, without a revision suffix.
/// Pre-submission (workflow 2) runs last, after approval, when the revision has been added for issue.
/// A project turns stages on in its profile: <c>"scope": { "stages": ["main", "preSubmission"] }</c>.
/// Without that list only the main run applies.
/// </summary>
public static class QcStages
{
    public const string Main = "main";
    public const string PreSubmission = "preSubmission";

    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        [Main] = "Main QC (workflow 1): files as worked on, no revision suffix",
        [PreSubmission] = "Pre-submission (workflow 2): after approval, revision added for issue",
    };

    public static readonly IReadOnlyCollection<string> All = Descriptions.Keys.ToHashSet();
}
