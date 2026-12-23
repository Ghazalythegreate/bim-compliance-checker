namespace BimRevizto;

public enum SetResult { Empty, NotChecked, FindsObjects }

public record SetFinding(string Uuid, string Name, string Folder, SetResult Result, string Note);

public class SearchSetReport
{
    public string Project { get; init; } = "";
    public string Folder { get; init; } = "";
    public int ProjectVersion { get; init; }
    public DateTime RunAt { get; init; }
    public List<SetFinding> Sets { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public int Count(SetResult r) => Sets.Count(s => s.Result == r);
}

/// <summary>The check cannot give a trustworthy answer, so it stops instead of reporting sets as empty.</summary>
public class CheckStoppedException(string message) : Exception(message);

/// <summary>Runs every search set under a folder (subfolders included) and says which ones find nothing.</summary>
public static class SearchSetCheck
{
    public static async Task<SearchSetReport> Run(ReviztoClient revizto, Project project, string? folderUuid,
        Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var before = await revizto.ObjectStatus(project.Uuid, ct);
        var warnings = new List<string>();
        if (before.State == "ERROR")
            warnings.Add("Revizto says its last object update finished with errors, so results may be inaccurate. Sync the project again and re-run.");
        else if (before.State != "SUCCESS")
            throw new CheckStoppedException(NotReady(before));

        // If the object data is hidden from us, every set would look empty.
        if (!await revizto.HasElements(project.Uuid, ct))
            throw new CheckStoppedException("Revizto gives no model objects for this project, so every search set would look empty. "
                + "A project admin must open Project info > Extended API access and select \"Enable API access to object properties\". "
                + "If it is already selected, check that the project contains a synced model.");

        var nodes = await revizto.SearchSets(project.Uuid, ct);
        var sets = Under(nodes, folderUuid);
        var results = new SetFinding[sets.Count];
        int done = 0;
        progress?.Invoke(0, sets.Count);
        await Parallel.ForEachAsync(Enumerable.Range(0, sets.Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, c) =>
        {
            var (node, path) = sets[i];
            try
            {
                results[i] = await revizto.FindsObjects(project.Uuid, node.Uuid, c)
                    ? new(node.Uuid, node.Title, path, SetResult.FindsObjects, "")
                    : new(node.Uuid, node.Title, path, SetResult.Empty, "Finds no objects in the current project version.");
            }
            catch (ReviztoException ex)
            {
                results[i] = new(node.Uuid, node.Title, path, SetResult.NotChecked, ex.Message);
            }
            progress?.Invoke(Interlocked.Increment(ref done), sets.Count);
        });

        var after = await revizto.ObjectStatus(project.Uuid, ct);
        if (after.Revision != before.Revision || after.State != before.State)
            warnings.Add("Someone synced the project while the check was running, so results may mix two versions. Please run it again.");

        return new SearchSetReport
        {
            Project = project.Title,
            Folder = folderUuid is null ? "All folders" : PathOf(nodes, folderUuid),
            ProjectVersion = before.Revision + 1,   // Revizto's screen counts versions from 1, its API from 0
            RunAt = DateTime.Now,
            Sets = results.OrderBy(r => r.Result).ThenBy(r => r.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Warnings = warnings,
        };
    }

    /// <summary>Says whether to wait or to do something: Revizto only starts preparing the data when a project version is synced.</summary>
    static string NotReady(PropertyStatus s)
    {
        var version = $"project version {s.Revision + 1}";
        var details = $" (Revizto's answer: {(s.State.Length > 0 ? s.State : "no status")}, {s.Progress}%)";
        var started = DateTimeOffset.TryParse(s.StartedAt, out var at) ? $", started {at.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
        return s.State switch
        {
            "UPDATING" => $"Revizto is preparing the object data of {version}: {s.Progress}% done{started}. Nothing to do but wait. Press the button again later to see if the percentage has moved.",
            "INTERRUPTED_NEW_REVISION" => $"A newer project version was synced, so Revizto is starting the object data again. Wait a little and try again.{details}",
            _ => $"Revizto has not started preparing the object data of {version}, so waiting may not help. Check that Project info > Extended API access > \"Enable API access to object properties\" is selected, "
                + $"then sync a new version of the project from the Revizto app. Revizto starts the preparation when a version is synced.{details}",
        };
    }

    /// <summary>Search sets inside a folder and all its subfolders, with their folder path. No folder means the whole project.</summary>
    public static List<(SearchNode Set, string Folder)> Under(List<SearchNode> nodes, string? folderUuid)
    {
        if (folderUuid is not null && !nodes.Any(n => n.IsFolder && n.Uuid == folderUuid))
            throw new CheckStoppedException("This folder is no longer in the project. Reload the folder list and pick it again.");
        return nodes.Where(n => !n.IsFolder && (folderUuid is null || Parents(nodes, n).Any(p => p.Uuid == folderUuid)))
            .Select(n => (n, string.Join(" / ", Parents(nodes, n).Reverse().Select(p => p.Title)))).ToList();
    }

    public static string PathOf(List<SearchNode> nodes, string uuid)
    {
        var node = nodes.First(n => n.Uuid == uuid);
        return string.Join(" / ", Parents(nodes, node).Reverse().Append(node).Select(n => n.Title));
    }

    static IEnumerable<SearchNode> Parents(List<SearchNode> nodes, SearchNode node)
    {
        var seen = new HashSet<string> { node.Uuid };
        while (nodes.FirstOrDefault(n => n.IsFolder && n.Uuid == node.ParentUuid) is { } parent && seen.Add(parent.Uuid))
            yield return node = parent;
    }
}
