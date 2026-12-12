using System.Reflection;

namespace BimAgent;

/// <summary>The agent's standing instructions (Prompts/system.md), plus today's date.</summary>
public static class SystemPrompt
{
    private static readonly string Base = Load();

    public static string Text(Workspace ws) => Base + $"\n\nToday is {DateTime.Now:dddd d MMMM yyyy}.";

    private static string Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith("system.md", StringComparison.Ordinal));
        using var r = new StreamReader(asm.GetManifestResourceStream(name)!);
        return r.ReadToEnd();
    }
}
