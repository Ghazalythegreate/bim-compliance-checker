namespace BimChecker.Core;

/// <summary>
/// Writes a file another program may hold for a moment: OneDrive uploads each file in Documents as soon as it changes.
/// The new content is complete before the old file is replaced, so there is always one good file.
/// </summary>
public static class SafeFile
{
    /// <summary>
    /// Writes to <paramref name="path"/>, trying again for about <paramref name="seconds"/>. Null when it worked, else the
    /// reason; the new content is then left beside it as "&lt;path&gt;.tmp".
    /// </summary>
    public static Exception? TryWrite(string path, byte[] content, double seconds = 5)
    {
        var tmp = path + ".tmp";
        var until = DateTime.UtcNow.AddSeconds(seconds);
        Exception? last = null;
        bool written = false;
        for (int wait = 50; ; wait = Math.Min(wait * 2, 800))
        {
            try
            {
                if (!written) { File.WriteAllBytes(tmp, content); written = true; }
                Replace(tmp, path);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (ex is DirectoryNotFoundException or PathTooLongException || DateTime.UtcNow.AddMilliseconds(wait) > until) return last;
                System.Threading.Thread.Sleep(wait);
            }
        }
    }

    private static void Replace(string tmp, string path)
    {
        if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
        else File.Move(tmp, path);
    }

    /// <summary>
    /// Reads a file written with <see cref="TryWrite"/>: the newest of the file and the copy left beside it that
    /// <paramref name="read"/> can use. Null when there is none. Throws when a file is there but none can be used.
    /// </summary>
    public static T? Read<T>(string path, Func<string, T?> read) where T : class
    {
        Exception? problem = null;
        foreach (var f in new[] { path + ".tmp", path }.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try { if (read(File.ReadAllText(f)) is { } found) return found; }
            catch (Exception ex) { problem = ex; }
        }
        if (problem is not null) throw new InvalidDataException(problem.Message, problem);
        return null;
    }
}
