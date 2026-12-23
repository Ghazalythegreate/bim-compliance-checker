using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// Revit and Civil 3D 2024 run on .NET Framework 4.8 and may already hold older copies of System.Text.Json,
    /// System.Memory and friends. When the host cannot match a version that one of OUR files asks for, load ours from the
    /// add-in folder. Requests of the host or of other add-ins are never answered: giving them our copies could upset them.
    /// Not needed on .NET 8 (2025 / 2026), where each add-in loads its own copies.
    /// </summary>
    public static class DependencyResolver
    {
        private static bool _registered;

        public static void Register(string folder)
        {
            if (_registered || folder.Length == 0) return;
            _registered = true;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try
                {
                    var asked = new AssemblyName(e.Name);
                    if (asked.Name is null) return null;
                    var path = Path.Combine(folder, asked.Name + ".dll");
                    if (!File.Exists(path) || !Ours(folder, path, asked, e.RequestingAssembly)) return null;
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                        if (!a.IsDynamic && string.Equals(a.GetName().Name, asked.Name, StringComparison.OrdinalIgnoreCase) && In(folder, a.Location))
                            return a;
                    return Assembly.LoadFrom(path);
                }
                catch (Exception) { return null; }
            };
        }

        /// <summary>The request comes from one of our files. When Windows does not say who asks, only our own names and exact matches count.</summary>
        private static bool Ours(string folder, string path, AssemblyName asked, Assembly? by)
        {
            if (by is not null) return !by.IsDynamic && In(folder, by.Location);
            if (asked.Name!.StartsWith("BimChecker", StringComparison.OrdinalIgnoreCase)) return true;
            var ours = AssemblyName.GetAssemblyName(path);
            return (asked.Version is null || asked.Version == ours.Version)
                && (asked.GetPublicKeyToken() ?? new byte[0]).SequenceEqual(ours.GetPublicKeyToken() ?? new byte[0]);
        }

        private static bool In(string folder, string? file) =>
            !string.IsNullOrEmpty(file) && file!.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
