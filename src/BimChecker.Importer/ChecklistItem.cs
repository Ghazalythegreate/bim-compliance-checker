namespace BimChecker.Importer;

/// <summary>One line of a client checklist, as read from the file, before any interpretation.</summary>
public sealed record ChecklistItem
{
    public required string Checklist { get; init; }
    public required string Sheet { get; init; }
    public int Row { get; init; }
    public string? Ref { get; init; }
    public string? Category { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Importance { get; init; }
    /// <summary>Text above the table (e.g. "Gravity Network - Storm"), giving context to every item on the sheet.</summary>
    public string? SheetContext { get; init; }

    public string FullText => string.IsNullOrWhiteSpace(Description) ? Title : $"{Title}: {Description}";
}
