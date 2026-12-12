using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.DatabaseServices;
using BimChecker.Core.Engine;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// Hands the gravity network to <see cref="PipeNetworkChecks"/> (touching but unattached pipes, invert jumps,
    /// backfalls, flat pipes, slope jumps). Open pipe ends and duplicates are set on the elements while reading.
    /// </summary>
    internal static class Civil3DGeometry
    {
        public static void Check(Civil3DModelHost.ReadContext ctx)
        {
            var pipes = new List<NetworkPipe>();
            foreach (var p in ctx.Pipes)
                pipes.Add(new NetworkPipe
                {
                    Id = Civil3DModelHost.Id(p.ObjectId),
                    Name = p.Name,
                    Start = new[] { p.StartPoint.X, p.StartPoint.Y, p.StartPoint.Z },
                    End = new[] { p.EndPoint.X, p.EndPoint.Y, p.EndPoint.Z },
                    InnerDiameter = p.InnerDiameterOrWidth,
                    StartStructure = p.StartStructureId.IsNull ? null : Civil3DModelHost.Id(p.StartStructureId),
                    EndStructure = p.EndStructureId.IsNull ? null : Civil3DModelHost.Id(p.EndStructureId),
                    FlowsStartToEnd = p.FlowDirection switch
                    {
                        FlowDirectionType.StartToEnd => true,
                        FlowDirectionType.EndToStart => false,
                        _ => (bool?)null,
                    },
                });

            var structures = new List<NetworkStructure>();
            foreach (var s in ctx.Structures)
            {
                double size = 0;
                try { size = Math.Max(s.DiameterOrWidth, s.Length); } catch (System.Exception) { }
                structures.Add(new NetworkStructure
                {
                    Id = Civil3DModelHost.Id(s.ObjectId),
                    Name = s.Name,
                    Location = new[] { s.Location.X, s.Location.Y, s.Location.Z },
                    Radius = size / 2,
                    Sump = s.SumpElevation,
                    Rim = s.RimElevation,
                });
            }
            PipeNetworkChecks.Run(pipes, structures, ctx.Tolerances, ctx.UnitsPerMm, ctx.Model);
        }
    }
}
