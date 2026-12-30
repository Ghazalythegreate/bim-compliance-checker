namespace BimChecker.Core.Drawings;

/// <summary>Why a DWG could not be opened for the drawing check, and what the person can do about it, in plain words.</summary>
public static class DwgOpenAdvice
{
    // Windows marks a cloud file that is not on the disk: offline, or "recall on open / on data access" (Desktop Connector, OneDrive).
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>The file is a cloud placeholder: its content is not downloaded to this PC.</summary>
    public static bool IsCloudOnly(FileAttributes attributes) => (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;

    /// <param name="cloudOnly">The file is still not downloaded after the check asked Windows for it.</param>
    /// <param name="error">What the program said when it tried to read the file ("eFilerError").</param>
    /// <param name="openedInEditor">It was also tried by opening the file read-only, the way models are opened.</param>
    public static string Message(bool cloudOnly, string? error, bool openedInEditor)
    {
        if (cloudOnly)
            return "The DWG could not be opened: it is not downloaded to this PC (an online-only file of the Desktop Connector). " +
                   "What to do: in Windows Explorer right-click the file or its folder, pick \"Always keep on this device\", wait for the green tick, then check the folder again.";
        string said = string.IsNullOrWhiteSpace(error) ? "" : $" ({error!.Trim().TrimEnd('.')})";
        return $"The DWG could not be opened: the program could not read the file{said}. " +
               (openedInEditor ? "It was tried without opening it on screen and by opening it read-only. " : "") +
               "The file may be damaged, still syncing, or saved by a newer AutoCAD than this one. " +
               "What to do: open it yourself. If it opens, run AUDIT, save it and check the folder again. If it does not open, ask its author for a new copy.";
    }
}
