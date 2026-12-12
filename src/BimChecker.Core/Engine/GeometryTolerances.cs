using System.Globalization;
using System.Text.Json.Nodes;
using BimChecker.Core.Profiles;

namespace BimChecker.Core.Engine;

/// <summary>
/// Tolerances for the geometry checks. Each one comes from the project profile ("geometry.&lt;name&gt;") when the BEP
/// sets it, otherwise from the default below. The add-in records the values it used in the model data and report.
/// </summary>
public static class GeometryTolerances
{
    /// <summary>Name, default, and what it means (shown in the report).</summary>
    public static readonly (string Key, double Default, string Meaning)[] All =
    [
        ("connectorGapMm", 10, "Two connectors closer than this but not connected count as a missed connection (mm)."),
        ("duplicateMm", 10, "Same type within this distance counts as a duplicate (mm)."),
        ("touchMm", 50, "A pipe end this close to a structure it is not attached to counts as touching it (mm)."),
        ("invertDropMm", 10, "Allowed difference between connected pipe inverts at a shared structure before it is a jump (mm)."),
        ("backfallMm", 5, "A pipe whose outlet is higher than its inlet by more than this has a backfall (mm)."),
        ("slopeJumpPercent", 2, "Allowed change in slope between consecutive pipes in a run (percentage points)."),
        ("minSlopePercent", 0.5, "Gravity pipes flatter than this are listed for review (%)."),
    ];

    public static Dictionary<string, double> From(ProjectProfile? profile)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, def, _) in All)
        {
            double value = def;
            var node = profile?.Get(ProjectProfile.RefPrefix + "geometry." + key);
            if (node is JsonValue v && !ProjectProfile.IsTodo(node))
            {
                if (v.TryGetValue<double>(out var d)) value = d;
                else if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) value = ds;
            }
            result[key] = value;
        }
        return result;
    }

    public static string Meaning(string key) => All.FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Meaning ?? key;
}
