using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BimChecker.Core.Engine;
using BimChecker.Core.Profiles;
using BimChecker.Core.Rules;

namespace BimChecker.Core.Review;

/// <summary>
/// Check findings turned into review comments for a document review (e.g. an ACC Review):
/// ready-to-paste text, one line per problem, and a findings file a browser agent can act on
/// (which file, which field, what it shows, what it should be, and where it is on the sheet).
/// Nothing is posted anywhere: these are files for a person, or for Claude working with that person's OK.
/// </summary>
public sealed class ReviewComments
{
    public const string Schema = "bimcheck.review-comments/1";

    public string Title { get; set; } = "Review comments";
    public ReviewModel Model { get; set; } = new();
    public List<ReviewItem> Comments { get; set; } = [];
    /// <summary>Picture files written next to this file, by title block element id.</summary>
    public Dictionary<string, ReviewSheet> Sheets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the comments from a check. Only failed and to-review rules are used; when the profile lists
    /// review.categories, only rules in those categories (e.g. "Splash Screen").
    /// </summary>
    public static ReviewComments From(CheckReport report, ProjectProfile? profile, string? documentNumber = null, string? registerName = null)
    {
        var categories = profile?.Get("$profile.review.categories") is System.Text.Json.Nodes.JsonArray a
            ? a.Select(n => n?.ToString() ?? "").Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var title = profile?.HasValue("$profile.review.title") == true ? profile.ResolveString("$profile.review.title")! : "Review comments";
        var rc = new ReviewComments
        {
            Title = title,
            Model = new ReviewModel
            {
                File = report.Model.FileName,
                DocumentNumber = documentNumber ?? report.Model.FileName,
                Platform = report.Model.Platform,
                ReadBy = report.Model.ReadBy,
                CheckedAt = report.RunAt,
                Register = registerName,
            },
        };
        int n = 0;
        foreach (var r in HtmlReport.Order(report.Results))
        {
            if (r.Status is not (ResultStatus.Fail or ResultStatus.Review)) continue;
            if (categories is not null && !categories.Contains(r.Rule.Category ?? "")) continue;
            // What can be ignored or is already justified is not worth a comment.
            if (r.Findings.Count > 0 && r.Findings.All(f => f.Accepted)) continue;
            var findings = r.Findings.Count > 0 ? r.Findings.Where(f => !f.Accepted).ToList() : [new Finding { Problem = r.Message }];
            foreach (var f in findings.Take(50))
            {
                var label = FieldLabel(f.FixProperty);
                var usesRegister = r.Rule.Check?.Type == CheckTypes.FieldMatch && (r.Rule.Check.Expected?.Contains("{") == true) && r.Rule.Check.Expected.Contains("{doc:") == false;
                var item = new ReviewItem
                {
                    Number = ++n,
                    RuleId = r.Rule.Id,
                    Rule = r.Rule.Title,
                    Severity = r.Rule.Severity.ToString().ToLowerInvariant(),
                    Status = r.Status == ResultStatus.Review ? "check by eye" : "fail",
                    Field = f.FixProperty,
                    FieldLabel = label,
                    Found = f.Found,
                    Correct = f.Suggested,
                    ElementId = f.ElementId,
                    Text = Line(r, f, label, usesRegister ? registerName : null),
                    Markup = f.Box is { } b ? new ReviewMarkup
                    {
                        Box = b,
                        Note = f.Suggested is { Length: > 0 } s ? s : (f.Found == "" ? "Fill in" : "Check"),
                    } : null,
                };
                rc.Comments.Add(item);
            }
        }
        return rc;
    }

    /// <summary>"MODEL_NUMBER" → "MODEL NUMBER"; revision table fields in words.</summary>
    public static string? FieldLabel(string? field)
    {
        if (string.IsNullOrEmpty(field)) return null;
        if (string.Equals(field, RevisionTable.LatestRev, StringComparison.OrdinalIgnoreCase)) return "Revision table (latest row) REV";
        if (field!.StartsWith(RevisionTable.LatestRowPrefix, StringComparison.OrdinalIgnoreCase))
            return "Revision table (latest row) " + field.Substring(RevisionTable.LatestRowPrefix.Length).Replace('_', ' ');
        return field.Replace('_', ' ').Trim();
    }

    private static string Line(RuleResult r, Finding f, string? label, string? register)
    {
        var per = register is null ? "" : $" (as per {register})";
        if (label is null) return $"{r.Rule.Title}: {f.Problem}";
        if (f.Found == "" && f.Suggested is { Length: > 0 }) return $"{label} is empty; it should be '{f.Suggested}'{per}.";
        if (f.Found == "") return $"{label} is not filled in.";
        if (f.Suggested is { Length: > 0 }) return $"{label} shows '{f.Found}'; it should be '{f.Suggested}'{per}.";
        return $"{label}: {f.Problem}";
    }

    /// <summary>The comments as text to paste into the review: a heading, then one numbered line per problem.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append(Title).Append(": ").Append(Model.DocumentNumber);
        if (!string.Equals(Model.DocumentNumber, Model.File, StringComparison.OrdinalIgnoreCase)) sb.Append(" (file ").Append(Model.File).Append(')');
        sb.Append(", checked ").Append(Model.CheckedAt.ToString("yyyy-MM-dd")).Append("\r\n");
        if (Comments.Count == 0) sb.Append("No comments: every check passed.\r\n");
        foreach (var c in Comments) sb.Append(c.Number).Append(". ").Append(c.Text).Append("\r\n");
        if (Sheets.Values.Any(s => s.MarkedUpImage is not null) && Comments.Any(c => c.Markup is not null)) sb.Append("The numbers match the circles on the marked-up splash screen.\r\n");
        return sb.ToString();
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The findings file for a browser agent (see <see cref="AgentInstructions"/>).</summary>
    public string ToJson() => JsonSerializer.Serialize(new
    {
        schema = Schema,
        checkerVersion = ToolVersion.Number,
        title = Title,
        model = Model,
        sheets = Sheets,
        coordinates = "Each markup box is x, y, width, height as fractions (0-1) of the sheet / title block, measured from its top-left corner. approximate = typical position from the template, not read from the model.",
        comments = Comments,
    }, JsonOptions);

    /// <summary>
    /// Instructions for Claude in Chrome (or another browser agent) to place these comments and markups in the
    /// document review, with the person approving everything before it is posted.
    /// </summary>
    public string AgentInstructions(string jsonFileName, string textFileName) => $@"# Post these review comments in ACC (for Claude in Chrome)

You are helping the reviewer put the findings of a BIM check into an Autodesk Construction Cloud (ACC) review.
The findings are in `{jsonFileName}` (same folder). `{textFileName}` holds the same comments as plain text.

File under review: **{Model.DocumentNumber}** (model file `{Model.File}`), {Comments.Count} comment(s).

## Rules

- The person must approve before anything is posted. First show them the full list of comments and markups
  you intend to add, and wait for their explicit OK. If they change or drop an item, follow that.
- Only add comments and markups on this file in the review the person opens or links. Do not change the review's
  status, approve, reject, submit a review step, reassign, upload, move or delete anything.
- If the page does not look as described (wrong file, the review is closed, you cannot find the field), stop and ask.
- When done, tell the person exactly what you posted, and anything you could not post.

## Steps

1. Ask the person for the ACC review link (or which review to open), unless they already gave it.
2. Open the review and the file whose name or number is {Model.DocumentNumber}.
3. For model files, open the sheet / view named in `sheets` (the splash screen, e.g. the SPLASH SCREEN layout).
4. Show the person the plan: every comment's number, text and where its markup goes. Wait for their OK.
5. For each comment with a `markup`: draw a cloud or rectangle around the box (x, y, width, height are fractions of the
   sheet from its top-left corner; `approximate: true` means find the field by its label `fieldLabel` near that spot),
   and add a text callout with the number and the `note` (the correct value).
6. Add one review comment on the file with the text from `{textFileName}` (all lines), or one comment per line if
   the person prefers. Attach the marked-up picture (`sheets[].markedUpImage`) if the review allows attachments.
7. Report back what you posted.
";
}

public sealed class ReviewModel
{
    public string File { get; set; } = "";
    public string DocumentNumber { get; set; } = "";
    public string? Platform { get; set; }
    public string? ReadBy { get; set; }
    public DateTime CheckedAt { get; set; }
    public string? Register { get; set; }
}

public sealed class ReviewItem
{
    public int Number { get; set; }
    public string RuleId { get; set; } = "";
    public string Rule { get; set; } = "";
    public string? Severity { get; set; }
    /// <summary>"fail" or "check by eye".</summary>
    public string Status { get; set; } = "fail";
    public string? Field { get; set; }
    public string? FieldLabel { get; set; }
    public string? Found { get; set; }
    public string? Correct { get; set; }
    /// <summary>The title block / element the field is on (key into Sheets).</summary>
    public string? ElementId { get; set; }
    /// <summary>The ready-to-paste comment line.</summary>
    public string Text { get; set; } = "";
    public ReviewMarkup? Markup { get; set; }
}

public sealed class ReviewMarkup
{
    public FieldBox Box { get; set; } = new();
    /// <summary>Text for the markup callout: the correct value, or "Fill in".</summary>
    public string Note { get; set; } = "";
}

public sealed class ReviewSheet
{
    /// <summary>Layout or sheet name, e.g. "SPLASH SCREEN".</summary>
    public string? Name { get; set; }
    public string? Image { get; set; }
    public string? MarkedUpImage { get; set; }
}
