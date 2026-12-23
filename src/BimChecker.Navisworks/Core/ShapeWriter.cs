using System;
using System.Collections.Generic;
using System.IO;

namespace BimChecker.Navisworks.Core
{
    /// <summary>
    /// Streams triangles to disk: 9 little-endian 32-bit floats each (3 corners x, y, z), in metres from the origin.
    /// The origin keeps the precision: map coordinates of several million metres do not fit in a 32-bit float.
    /// </summary>
    public sealed class ShapeWriter : IDisposable
    {
        public sealed class Entry
        {
            public int ObjectId;
            public long FirstTriangle, Triangles;
            /// <summary>Distance in metres between the box Navisworks gives and the box of the triangles read. Large = the position is wrong.</summary>
            public double? BoxDifference;
            public string Note = "";
        }

        private readonly BinaryWriter _w;
        private readonly double _ox, _oy, _oz;
        private readonly long _limit;
        private Entry? _now;
        private Box _box;
        public readonly List<Entry> Entries = new List<Entry>();
        public long Triangles { get; private set; }
        public bool Full => Triangles >= _limit;

        public ShapeWriter(Stream stream, double ox, double oy, double oz, long limit)
        { _w = new BinaryWriter(stream); _ox = ox; _oy = oy; _oz = oz; _limit = limit; }

        public void Begin(int objectId) { _now = new Entry { ObjectId = objectId, FirstTriangle = Triangles }; _box = Box.Nothing; }

        /// <param name="p">Nine world coordinates in metres.</param>
        public void Triangle(double[] p)
        {
            if (Full) { _now!.Note = "Cut off: the size limit was reached"; return; }
            for (int i = 0; i < 9; i += 3)
            {
                _box.Add(p[i], p[i + 1], p[i + 2]);
                _w.Write((float)(p[i] - _ox)); _w.Write((float)(p[i + 1] - _oy)); _w.Write((float)(p[i + 2] - _oz));
            }
            Triangles++;
            _now!.Triangles++;
        }

        public void End(Box? expected, string note = "")
        {
            var e = _now!;
            if (note.Length > 0) e.Note = e.Note.Length > 0 ? e.Note + "; " + note : note;
            if (e.Triangles == 0 && e.Note.Length == 0) e.Note = "No triangles (lines or points only)";
            if (expected is Box b && e.Triangles > 0) e.BoxDifference = b.Difference(_box);
            Entries.Add(e);
            _now = null;
        }

        public void Dispose() => _w.Dispose();
    }

    /// <summary>Applies the 4 x 4 matrix Navisworks gives with each piece (row vectors: the move is in items 12 to 14).</summary>
    public static class Matrix
    {
        public static void Apply(double[] m, double x, double y, double z, double scale, double[] result, int at)
        {
            var w = x * m[3] + y * m[7] + z * m[11] + m[15];
            if (w == 0) w = 1;
            result[at] = (x * m[0] + y * m[4] + z * m[8] + m[12]) / w * scale;
            result[at + 1] = (x * m[1] + y * m[5] + z * m[9] + m[13]) / w * scale;
            result[at + 2] = (x * m[2] + y * m[6] + z * m[10] + m[14]) / w * scale;
        }
    }
}
