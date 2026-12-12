using System;
using System.IO;
using System.Reflection;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// Revit and Civil 3D 2024 run on .NET Framework 4.8 and may already hold older copies of System.Text.Json,
    /// System.Memory and friends. When the host cannot match a version, load ours from the add-in folder.
    /// Harmless on .NET 8 (2025 / 2026), where each add-in loads its own copies.
    /// </summary>
    public static class DependencyResolver
    {
        private static bool _registered;

        public static void Register(string folder)
        {
            if (_registered) return;
            _registered = true;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try
                {
                    var name = new AssemblyName(e.Name).Name;
                    if (name is null) return null;
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                        if (string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase) && a.Location.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                            return a;
                    var path = Path.Combine(folder, name + ".dll");
                    return File.Exists(path) ? Assembly.LoadFrom(path) : null;
                }
                catch (Exception) { return null; }
            };
        }
    }
}
