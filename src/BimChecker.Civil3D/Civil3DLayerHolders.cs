using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.Settings;
using BimChecker.AddinUi;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Why an empty layer cannot be purged: the current layer, an attribute of a block, a layout viewport, the drawing's object
    /// layer settings, or a Civil 3D style. Gives words such as "surface style 'Contours'". Read-only.
    /// </summary>
    internal static class Civil3DLayerHolders
    {
        /// <summary>Styles are looked through for this long at most; a layer with no holder found then says so.</summary>
        private const int MaxSeconds = 10;

        /// <param name="wanted">The empty layers purge keeps (id and name).</param>
        /// <param name="known">Holders already seen while the objects were counted.</param>
        public static Dictionary<ObjectId, string> Find(Database db, Transaction tr, IReadOnlyDictionary<ObjectId, string> wanted, IReadOnlyDictionary<ObjectId, string> known)
        {
            var found = new Dictionary<ObjectId, string>();
            var byName = wanted.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
            void Hold(ObjectId id, string by) { if (wanted.ContainsKey(id) && !found.ContainsKey(id)) found[id] = by; }
            void HoldName(string? name, string by) { if (!string.IsNullOrEmpty(name) && byName.TryGetValue(name!, out var id)) Hold(id, by); }

            Hold(db.Clayer, "the current layer setting");
            foreach (var kv in known) Hold(kv.Key, kv.Value);
            if (found.Count == wanted.Count) return found;

            CivilDocument civil;
            try { civil = CivilDocument.GetCivilDocument(db); } catch (Exception) { return found; }
            if (StepTrace.LeftOut("reading the object layer settings") is not null) return found;
            StepTrace.Step("reading the object layer settings");
            try
            {
                var settings = civil.Settings.DrawingSettings.ObjectLayerSettings;
                foreach (SettingsObjectLayerType type in Enum.GetValues(typeof(SettingsObjectLayerType)))
                {
                    try { HoldName(settings.GetObjectLayerSetting(type).LayerName, $"the drawing settings (Object Layers, {Words(type.ToString())})"); }
                    catch (Exception) { }
                }
            }
            catch (Exception ex) { AddinSettings.Log("Layer holders, object layers: " + ex.Message); }
            if (found.Count == wanted.Count) return found;

            if (!AddinSettings.Load().StyleLayers || StepTrace.LeftOut("reading the layers of the Civil 3D styles") is not null) return found;
            StepTrace.Step("reading the layers of the Civil 3D styles");
            var clock = Stopwatch.StartNew();
            try { Styles(civil.Styles, 0); }
            catch (Exception ex) { AddinSettings.Log("Layer holders, styles: " + ex.Message); }
            return found;

            void Styles(object root, int depth)
            {
                foreach (var p in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (found.Count == wanted.Count || clock.Elapsed.TotalSeconds > MaxSeconds) return;
                    if (p.GetIndexParameters().Length > 0) continue;
                    bool collection = typeof(StyleCollectionBase).IsAssignableFrom(p.PropertyType);
                    bool nested = !collection && depth < 3 && p.PropertyType.Namespace == typeof(StylesRoot).Namespace && p.PropertyType.Name.EndsWith("Root", StringComparison.Ordinal);
                    if (!collection && !nested) continue;
                    object? value;
                    try { value = p.GetValue(root, null); } catch (Exception) { continue; }
                    if (value is null) continue;
                    if (nested) { Styles(value, depth + 1); continue; }
                    try
                    {
                        foreach (var item in (IEnumerable)value)
                        {
                            if (found.Count == wanted.Count || clock.Elapsed.TotalSeconds > MaxSeconds) return;
                            if (item is ObjectId id && !id.IsNull && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is StyleBase style) OneStyle(style);
                        }
                    }
                    catch (Exception) { }
                }
            }

            void OneStyle(StyleBase style)
            {
                string? by = null;
                string By() => by ??= Kind(style.GetType().Name) + " '" + style.Name + "'";
                if (style is LabelStyle label)
                {
                    try { HoldName(label.Properties.Label.Layer.Value, By()); } catch (Exception) { }
                    return;
                }
                foreach (var get in Readers(style.GetType()))
                {
                    var arguments = get.GetParameters();
                    IEnumerable<object?[]> calls = arguments.Length == 0
                        ? new[] { new object?[0] }
                        : Enum.GetValues(arguments[0].ParameterType).Cast<object>().Select(v => new object?[] { v });
                    foreach (var call in calls)
                        try { if (get.Invoke(style, call) is DisplayStyle d) HoldName(d.Layer, By()); }
                        catch (Exception) { } // this kind of style has no such component
                }
            }
        }

        private static readonly Dictionary<Type, MethodInfo[]> Cache = new Dictionary<Type, MethodInfo[]>();

        private static MethodInfo[] Readers(Type type)
        {
            if (Cache.TryGetValue(type, out var known)) return known;
            return Cache[type] = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name.StartsWith("GetDisplayStyle", StringComparison.Ordinal) && typeof(DisplayStyle).IsAssignableFrom(m.ReturnType))
                .Where(m => m.GetParameters() is var p && (p.Length == 0 || (p.Length == 1 && p[0].ParameterType.IsEnum)))
                .ToArray();
        }

        /// <summary>"SurfaceStyle" -> "surface style".</summary>
        private static string Kind(string type) => Words(type);

        private static string Words(string pascal) =>
            string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) && !char.IsUpper(pascal[i - 1]) ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
    }
}
