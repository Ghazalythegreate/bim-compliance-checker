using BimChecker.Core.Engine;
using BimChecker.Core.Registers;

namespace BimChecker.Core.Drawings;

/// <summary>Which of the blocks with attributes on a layout is the title block.</summary>
public static class TitleBlockPick
{
    /// <summary>A layout can hold other blocks with attributes (north arrow, key plan): the title block has the drawing number.</summary>
    public static bool IsTitleBlock(SnapshotElement e) => HasNumber(e.Props.Keys);

    public static bool HasNumber(IEnumerable<string> tags) => tags.Any(t => CheckRunner.FieldKey(t) is "DRAWINGNUMBER" or "DRAWINGNO" or "DWGNO");

    private static string Number(SnapshotElement e) => DocumentRegister.Normal(e.Props.First(p => HasNumber([p.Key])).Value);

    /// <summary>
    /// The title block of a layout, or null. With several of them: the one with the number of the layout or the file. When
    /// none has it and their numbers differ, the first one, marked as not sure: we cannot tell which one people see.
    /// </summary>
    public static SnapshotElement? Choose(IEnumerable<SnapshotElement> blocks, string layout, string fileName)
    {
        var all = blocks.Where(IsTitleBlock).ToList();
        if (all.Count < 2) return all.FirstOrDefault();
        foreach (var name in new[] { layout, fileName }.Select(DocumentRegister.Normal).Where(n => n.Length > 5))
            if (all.FirstOrDefault(b => Number(b) is { Length: > 5 } n && (n.StartsWith(name, StringComparison.Ordinal) || name.StartsWith(n, StringComparison.Ordinal))) is { } own) return own;
        var first = all.FirstOrDefault(b => Number(b).Length > 0) ?? all[0];
        if (all.Select(Number).Where(n => n.Length > 0).Distinct().Count() > 1)
        {
            first.Unsure ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in first.Props.Keys) first.Unsure[tag] = $"the layout holds {all.Count} title blocks with different numbers, and the wrong one may have been read";
        }
        return first;
    }
}
