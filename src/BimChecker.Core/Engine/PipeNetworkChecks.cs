namespace BimChecker.Core.Engine;

/// <summary>A gravity pipe as the Civil 3D add-in reads it. Coordinates in drawing units.</summary>
public sealed class NetworkPipe
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double[] Start { get; set; } = new double[3];
    public double[] End { get; set; } = new double[3];
    public double InnerDiameter { get; set; }
    /// <summary>Id of the structure at the start / end; null when the end is open.</summary>
    public string? StartStructure { get; set; }
    public string? EndStructure { get; set; }
    /// <summary>true = flows start to end, false = end to start, null = either way (Civil 3D "bidirectional").</summary>
    public bool? FlowsStartToEnd { get; set; }

    public double InvertAtStart => Start[2] - InnerDiameter / 2;
    public double InvertAtEnd => End[2] - InnerDiameter / 2;
    public double Length2D => Math.Sqrt(Math.Pow(End[0] - Start[0], 2) + Math.Pow(End[1] - Start[1], 2));

    /// <summary>Flow direction; for a bidirectional pipe, downhill.</summary>
    public bool StartIsUpstream => FlowsStartToEnd ?? InvertAtStart >= InvertAtEnd;
}

/// <summary>A structure (manhole, inlet, headwall) as the Civil 3D add-in reads it.</summary>
public sealed class NetworkStructure
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double[] Location { get; set; } = new double[3];
    /// <summary>Half the outer diameter or width, in drawing units.</summary>
    public double Radius { get; set; }
    public double Sump { get; set; }
    public double Rim { get; set; }
}

/// <summary>
/// Gravity network geometry checks, independent of Civil 3D so they can be tested:
/// pipe ends at a structure they are not attached to, invert jumps, backfalls, flat pipes and slope jumps.
/// Tolerances are in millimetres (see <see cref="GeometryTolerances"/>); <c>unitsPerMm</c> converts them to drawing units.
/// </summary>
public static class PipeNetworkChecks
{
    private static string F(double v) => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    private static string P(double v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    public static void Run(IList<NetworkPipe> pipes, IList<NetworkStructure> structures, IDictionary<string, double> tolerances,
                           double unitsPerMm, ModelSnapshot m)
    {
        double T(string key, double fallback) => tolerances.TryGetValue(key, out var v) && v > 0 ? v : fallback;
        var touch = T("touchMm", 50) * unitsPerMm;
        var drop = T("invertDropMm", 10) * unitsPerMm;
        var backfall = T("backfallMm", 5) * unitsPerMm;
        var slopeJump = T("slopeJumpPercent", 2) / 100.0;
        var minSlope = T("minSlopePercent", 0.5) / 100.0;

        var touching = m.Collection("pipesTouchingUnattachedStructures");
        var invertJumps = m.Collection("invertJumps");
        var slopeJumps = m.Collection("slopeJumps");
        var byId = structures.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

        // 1. Pipe ends lying at a structure they are not attached to.
        foreach (var p in pipes)
        {
            foreach (var (end, attached, other, label) in new[] { (p.Start, p.StartStructure, p.EndStructure, "start"), (p.End, p.EndStructure, p.StartStructure, "end") })
            {
                var s = structures.FirstOrDefault(x => x.Id != attached && x.Id != other && Near(x, end, touch));
                if (s is null) continue;
                touching.Add(Item(p, attached is null
                        ? $"The {label} of {p.Name} lies at structure {s.Name} but is not attached to it."
                        : $"The {label} of {p.Name} lies at structure {s.Name} but is attached to {(byId.TryGetValue(attached, out var a) ? a.Name : "another structure")}.",
                    $"Connect the {label} of {p.Name} to {s.Name}"));
            }
        }

        // 2. Backfalls and flat pipes.
        var incoming = new Dictionary<string, List<NetworkPipe>>(StringComparer.OrdinalIgnoreCase);
        var outgoing = new Dictionary<string, List<NetworkPipe>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in pipes)
        {
            var up = p.StartIsUpstream;
            Link(outgoing, up ? p.StartStructure : p.EndStructure, p);
            Link(incoming, up ? p.EndStructure : p.StartStructure, p);
            var upInv = UpInvert(p);
            var downInv = DownInvert(p);
            if (p.Length2D <= 0) continue;
            var slope = (upInv - downInv) / p.Length2D;
            if (downInv - upInv > backfall)
                slopeJumps.Add(Item(p, $"Backfall: {p.Name} rises {F(downInv - upInv)} along the flow (invert {F(upInv)} to {F(downInv)}).",
                    $"Lower the downstream invert of {p.Name} to below {F(upInv)}, or reverse the flow direction if it is drawn the wrong way"));
            else if (slope < minSlope - 1e-9 && p.FlowsStartToEnd is not null)
                slopeJumps.Add(Item(p, $"Flat pipe: {p.Name} slope is {P(slope * 100)}% (below {P(minSlope * 100)}%).",
                    $"Check the design slope of {p.Name}"));
        }

        foreach (var s in structures)
        {
            if (!incoming.TryGetValue(s.Id, out var ins) || !outgoing.TryGetValue(s.Id, out var outs)) continue;
            var lowestIn = ins.Min(DownInvert);
            // 3. Invert jump: a pipe leaves the structure higher than the lowest pipe coming in.
            foreach (var o in outs)
            {
                var outInv = UpInvert(o);
                if (outInv - lowestIn > drop)
                    invertJumps.Add(Item(o, $"At {s.Name}, outgoing {o.Name} invert {F(outInv)} is {F(outInv - lowestIn)} above the lowest incoming invert {F(lowestIn)}.",
                        $"Set the invert of {o.Name} at {s.Name} to {F(lowestIn)} or lower"));
            }
            // 4. Slope jump in a straight run (one pipe in, one pipe out).
            if (ins.Count == 1 && outs.Count == 1 && Slope(ins[0]) is { } a && Slope(outs[0]) is { } b && Math.Abs(a - b) > slopeJump)
                slopeJumps.Add(Item(outs[0], $"Slope changes from {P(a * 100)}% ({ins[0].Name}) to {P(b * 100)}% ({outs[0].Name}) at {s.Name}.",
                    $"Check the slopes either side of {s.Name}"));
        }
    }

    private static double UpInvert(NetworkPipe p) => p.StartIsUpstream ? p.InvertAtStart : p.InvertAtEnd;
    private static double DownInvert(NetworkPipe p) => p.StartIsUpstream ? p.InvertAtEnd : p.InvertAtStart;
    private static double? Slope(NetworkPipe p) => p.Length2D <= 0 ? null : (UpInvert(p) - DownInvert(p)) / p.Length2D;

    private static void Link(Dictionary<string, List<NetworkPipe>> map, string? structure, NetworkPipe p)
    {
        if (structure is null) return;
        if (!map.TryGetValue(structure, out var list)) map[structure] = list = [];
        list.Add(p);
    }

    /// <summary>A point lies at a structure: within its outline plus the tolerance, and between its sump and rim.</summary>
    public static bool Near(NetworkStructure s, double[] p, double tolerance)
    {
        var d = Math.Sqrt(Math.Pow(s.Location[0] - p[0], 2) + Math.Pow(s.Location[1] - p[1], 2));
        return d <= s.Radius + tolerance && p[2] >= s.Sump - tolerance && p[2] <= s.Rim + tolerance;
    }

    private static SnapshotItem Item(NetworkPipe p, string problem, string fix) => new()
    {
        Id = p.Id, ElementName = p.Name, Category = "Pipe", Name = problem, Suggested = fix,
    };
}
