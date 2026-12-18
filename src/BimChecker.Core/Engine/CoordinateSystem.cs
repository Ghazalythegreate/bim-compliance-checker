using System.Text.RegularExpressions;

namespace BimChecker.Core.Engine;

/// <summary>
/// A coordinate system broken into the parts a BEP states: horizontal datum, projection, zone and hemisphere,
/// units and vertical datum. Read from a Civil 3D / Revit code ("UTM84-40N"), a Civil 3D definition
/// ("UTM-WGS 1984 datum, Zone 40 North, Meter; Cent. Meridian 57d E", datum "WGS84", projection "UTM"),
/// an EPSG code (32640) or BEP wording ("UTM-WGS84 Zone 40 North (vertical datum NAAD)").
/// Comparing parts, not text, means any spelling of the same system matches.
/// </summary>
public sealed class CoordinateSystemParts
{
    public string? Datum { get; set; }
    public string? Projection { get; set; }
    public int? Zone { get; set; }
    public char? Hemisphere { get; set; }
    public string? Unit { get; set; }
    public string? VerticalDatum { get; set; }

    public bool IsEmpty => Datum is null && Projection is null && Zone is null && Unit is null && VerticalDatum is null;

    public string ZoneText => Zone is null ? "" : $"{Zone} {(Hemisphere == 'S' ? "South" : "North")}";

    /// <summary>Parts found in the texts; the first text that gives a part wins.</summary>
    public static CoordinateSystemParts Parse(params string?[] texts)
    {
        var p = new CoordinateSystemParts();
        foreach (var raw in texts)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var t = raw!;
            // Vertical datum first, and take it out so its name is not read as the horizontal datum.
            var v = Regex.Match(t, @"vertical(?:ly)?\s*(?:datum)?\s*[:=]?\s*([A-Za-z][A-Za-z0-9\-]*)", RegexOptions.IgnoreCase);
            if (v.Success) { p.VerticalDatum ??= v.Groups[1].Value.ToUpperInvariant(); t = t.Remove(v.Index, v.Length); }

            p.Datum ??= DatumOf(t);
            var epsg = Regex.Match(t, @"(?:EPSG\s*:?\s*)?\b32([67])(\d{2})\b", RegexOptions.IgnoreCase);
            if (epsg.Success)
            {
                p.Datum ??= "WGS84"; p.Projection ??= "UTM";
                p.Zone ??= int.Parse(epsg.Groups[2].Value); p.Hemisphere ??= epsg.Groups[1].Value == "6" ? 'N' : 'S';
            }
            if (Regex.IsMatch(t, @"\bUTM|Universal\s+Transverse\s+Mercator", RegexOptions.IgnoreCase)) p.Projection ??= "UTM";
            else if (Regex.IsMatch(t, @"Transverse\s+Mercator|\bTM\b", RegexOptions.IgnoreCase)) p.Projection ??= "TM";

            var z = Regex.Match(t, @"\bzone\s*(\d{1,2})\s*(N|S)(?:orth|outh)?\b", RegexOptions.IgnoreCase);
            if (!z.Success) z = Regex.Match(t, @"UTM\s*(?:\d{2})?[-\s]*(\d{1,2})\s*(N|S)\b", RegexOptions.IgnoreCase);
            if (z.Success) { p.Zone ??= int.Parse(z.Groups[1].Value); p.Hemisphere ??= char.ToUpperInvariant(z.Groups[2].Value[0]); }

            if (Regex.IsMatch(t, @"\b(meter|metre|meters|metres)\b", RegexOptions.IgnoreCase) || Regex.IsMatch(t.Trim(), @"^m$", RegexOptions.IgnoreCase)) p.Unit ??= "m";
            else if (Regex.IsMatch(t, @"\b(foot|feet|ft|IFoot|USFoot)\b", RegexOptions.IgnoreCase)) p.Unit ??= "ft";
        }
        return p;
    }

    /// <summary>Horizontal datum in a short form (WGS84, NAD83, NAD27...). Autodesk codes: UTM84 = WGS84, UTM83 = NAD83, UTM27 = NAD27.</summary>
    private static string? DatumOf(string t)
    {
        if (Regex.IsMatch(t, @"WGS\s*-?\s*(19)?84|\bUTM84\b|UTM84-", RegexOptions.IgnoreCase)) return "WGS84";
        if (Regex.IsMatch(t, @"NAD\s*-?\s*(19)?83|\bUTM83\b|UTM83-", RegexOptions.IgnoreCase)) return "NAD83";
        if (Regex.IsMatch(t, @"NAD\s*-?\s*(19)?27|\bUTM27\b|UTM27-", RegexOptions.IgnoreCase)) return "NAD27";
        var m = Regex.Match(t, @"\b(ETRS\s*89|GDA\s*94|GDA\s*2020|NZGD\s*2000|ED\s*50|Nahrwan\s*\d*|Ain\s+el\s+Abd)\b", RegexOptions.IgnoreCase);
        return m.Success ? Regex.Replace(m.Value, @"\s+", "").ToUpperInvariant() : null;
    }

    /// <summary>One line per part the expected system states: (part, expected, actual, ok). Vertical datum is not compared.</summary>
    public List<(string Part, string Expected, string Actual, bool Ok)> Compare(CoordinateSystemParts actual)
    {
        var rows = new List<(string, string, string, bool)>();
        void Add(string part, string? e, string? a) { if (e is not null) rows.Add((part, e, a ?? "(not read)", a is not null && string.Equals(e, a, StringComparison.OrdinalIgnoreCase))); }
        Add("datum", Datum, actual.Datum);
        Add("projection", Projection, actual.Projection);
        if (Zone is not null) rows.Add(("zone", ZoneText, actual.Zone is null ? "(not read)" : actual.ZoneText, Zone == actual.Zone && (Hemisphere ?? 'N') == (actual.Hemisphere ?? 'N')));
        Add("units", Unit, actual.Unit);
        return rows;
    }
}
