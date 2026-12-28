using System.Text;

namespace BimChecker.Core.Exports;

/// <summary>
/// Reads which Civil 3D objects an NWC holds, by their handles. The NWC format is not published: the file is a row of
/// packed (zlib) blocks, and each object's properties end with its entity handle. Only that is read here; the shapes
/// are not. A file that does not look as expected is refused, so nothing is concluded from a guess.
/// </summary>
public static class NwcExportReader
{
    // "Entity handle" property: no name (-1), one value, type 0x73, flag, then the handle as 8 bytes (4 zero bytes before it when aligned).
    private static readonly byte[] Mark = { 0xff, 0xff, 0xff, 0xff, 0x01, 0x00, 0x00, 0x00, 0x73, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };

    public static ExportFile Read(string path)
    {
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception ex) { return ExportFile.Failed(path, ExportFile.Nwc, "The NWC could not be opened: " + ex.Message); }
        var file = Read(data);
        file.Path = path;
        return file;
    }

    public static ExportFile Read(byte[] data)
    {
        var file = new ExportFile { Kind = ExportFile.Nwc };
        var all = new MemoryStream();
        int blocks = 0;
        for (int i = 0; i + 6 < data.Length;)
        {
            if (data[i] == 0x78 && Inflate.Zlib(data, i, out int end) is { } block)
            {
                all.Write(block, 0, block.Length);
                blocks++;
                i = end;
            }
            else i++;
        }
        if (blocks == 0) { file.Error = "This NWC could not be read: it is not built the way Civil 3D's NWC export builds it."; return file; }
        var raw = all.ToArray();

        int prev = 0, others = 0;
        var seen = new HashSet<string>();
        for (int i = IndexOf(raw, Mark, 0); i >= 0; i = IndexOf(raw, Mark, i + 1))
        {
            int at = i + Mark.Length;
            if (at + 8 > raw.Length) break;
            if (BitConverter.ToUInt32(raw, at) == 0 && at + 12 <= raw.Length) at += 4;
            ulong handle = BitConverter.ToUInt64(raw, at);
            if (handle == 0 || handle > 0xFFFFFFFFFFFF) continue;
            // The object's class ("AeccDbPipe") is among its properties, before the handle. A layer has a handle too, but no class.
            var type = LastClass(raw, prev, i);
            prev = at + 8;
            if (type is null) { others++; continue; }
            var hex = handle.ToString("X");
            if (!seen.Add(hex)) continue;
            file.Objects.Add(new ExportObject { Handle = hex, Type = type });
        }
        if (file.Objects.Count == 0)
        {
            file.Error = "This NWC could not be read: no Civil 3D object ids were found in it. It may come from another program, or the export option that keeps entity handles was off.";
            return file;
        }
        file.HasHandles = true;
        file.Notes.Add("The NWC is read for which objects it holds. Their position and size in the NWC are not compared.");
        return file;
    }

    /// <summary>The last class name ("AeccDbPipe", "AcDb3dSolid") written between two places.</summary>
    private static string? LastClass(byte[] b, int from, int to)
    {
        for (int i = to - 4; i >= from; i--)
        {
            if (b[i] != (byte)'A') continue;
            bool aec = b[i + 1] == (byte)'e' && b[i + 2] == (byte)'c';
            bool ac = b[i + 1] == (byte)'c' && b[i + 2] == (byte)'D';
            if (!aec && !ac) continue;
            int end = i;
            while (end < to && IsWord(b[end])) end++;
            var s = Encoding.ASCII.GetString(b, i, end - i);
            if (s.Length >= 6 && s.Contains("Db") && (i == 0 || !IsWord(b[i - 1]))) return s;
        }
        return null;
    }

    private static bool IsWord(byte c) => c is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or (byte)'_';

    private static int IndexOf(byte[] hay, byte[] needle, int from)
    {
        for (int i = from; i <= hay.Length - needle.Length; i++)
        {
            if (hay[i] != needle[0]) continue;
            int k = 1;
            while (k < needle.Length && hay[i + k] == needle[k]) k++;
            if (k == needle.Length) return i;
        }
        return -1;
    }
}
