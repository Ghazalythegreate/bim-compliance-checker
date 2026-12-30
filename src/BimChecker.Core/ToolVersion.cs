namespace BimChecker.Core;

/// <summary>
/// The version of the checker. This is the only place it is set: the windows, the Civil 3D start line, the reports, the
/// Excel, log.txt, and (through tools/build-addins.sh) the installer, its README and the zip name all take it from here.
/// </summary>
public static class ToolVersion
{
    public const string Number = "10.10";

    /// <summary>"BIM compliance checker, version 9.9"</summary>
    public const string Name = "BIM compliance checker, version " + Number;
}
