using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BimChecker.Navisworks.Core
{
    /// <summary>A first guess at what a group is, from the words in its layer, category and type names. The user can correct what matters.</summary>
    public static class Kinds
    {
        public const string Ground = "Ground or road", Cover = "Manhole or cover", Pole = "Pole, sign or cabinet", Buried = "Pipe, duct or cable", Other = "Other";

        private static readonly KeyValuePair<string, string[]>[] Words =
        {
            // Order matters: "road light pole" is a pole, "manhole cover on road" is a cover.
            new KeyValuePair<string, string[]>(Cover, new[] { "manhole", "mh", "chamber", "cover", "gully", "handhole", "pullbox", "catchbasin", "inlet" }),
            new KeyValuePair<string, string[]>(Pole, new[] { "pole", "lamp", "luminaire", "lighting", "sign", "signage", "signal", "mast", "cabinet", "pillar", "bollard", "hydrant" }),
            new KeyValuePair<string, string[]>(Buried, new[] { "pipe", "duct", "ductbank", "cable", "conduit", "culvert" }),
            new KeyValuePair<string, string[]>(Ground, new[] { "surface", "tin", "terrain", "topography", "topo", "toposolid", "corridor", "road", "roadway", "pavement", "kerb", "curb", "sidewalk", "footpath", "footway", "carriageway", "asphalt", "grading", "lane", "median", "verge", "shoulder", "ground" }),
        };

        public static string Guess(string path, string typeName, string? objectName = null)
        {
            // The type is the best evidence: a "TIN Surface" on a manhole layer is still a surface.
            var type = Tokens(typeName);
            if (type.Contains("tin") || type.Contains("corridor") || type.Contains("toposolid") || type.Contains("topography")) return Ground;
            var all = new HashSet<string>(type.Concat(Tokens(path)).Concat(Tokens(objectName)));
            foreach (var k in Words) if (k.Value.Any(all.Contains)) return k.Key;
            return Other;
        }

        internal static List<string> Tokens(string? text)
        {
            var spaced = Regex.Replace(text ?? "", "([a-z])([A-Z])|([A-Z])(?=[A-Z][a-z])", "$1$3 $2");
            return Regex.Split(spaced.ToLowerInvariant(), "[^a-z]+").Where(t => t.Length > 1)
                .Select(t => t.Length > 3 && t.EndsWith("s", StringComparison.Ordinal) && !t.EndsWith("ss", StringComparison.Ordinal) ? t.Substring(0, t.Length - 1) : t).ToList();
        }
    }
}
