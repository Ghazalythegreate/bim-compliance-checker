using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using BimChecker.Navisworks.Core;
using ComApi = Autodesk.Navisworks.Api.Interop.ComApi;

namespace BimChecker.Navisworks
{
    internal sealed class NavisItem : ITreeItem
    {
        public readonly ModelItem Item;
        private readonly double _toMetres;
        public NavisItem(ModelItem item, double toMetres) { Item = item; _toMetres = toMetres; }

        public string Name => Item.DisplayName ?? "";
        public string TypeName => Item.ClassDisplayName ?? "";
        /// <summary>HasModel marks appended files; inside a published NWD the nested files are only recognisable by their class.</summary>
        public bool IsFile => Item.HasModel || (Item.ClassName ?? "").IndexOf("Partition", StringComparison.Ordinal) >= 0;
        public bool IsLayer => Item.IsLayer;
        public bool IsCollection => Item.IsCollection;
        public bool IsInsert => Item.IsInsert;
        public bool IsComposite => Item.IsComposite;
        public bool HasGeometry => Item.HasGeometry;
        public bool IsHidden => Item.IsHidden;
        public IEnumerable<ITreeItem> Children => Item.Children.Select(c => (ITreeItem)new NavisItem(c, _toMetres));

        public Box? GetBox()
        {
            var b = Item.BoundingBox(false);
            if (b is null || b.IsEmpty) return null;
            return new Box(b.Min.X * _toMetres, b.Min.Y * _toMetres, b.Min.Z * _toMetres, b.Max.X * _toMetres, b.Max.Y * _toMetres, b.Max.Z * _toMetres);
        }

        public IEnumerable<PropertyValue> GetProperties()
        {
            foreach (PropertyCategory c in Item.PropertyCategories)
                foreach (DataProperty p in c.Properties)
                    yield return new PropertyValue(c.DisplayName ?? "", p.DisplayName ?? "", Text(p.Value));
        }

        private static string Text(VariantData v)
        {
            try
            {
                if (v is null || v.IsNone) return "";
                if (v.IsDisplayString) return v.ToDisplayString();
                if (v.IsNamedConstant) return v.ToNamedConstant().DisplayName ?? "";
                if (v.IsAnyDouble) return v.ToAnyDouble().ToString("0.####", CultureInfo.InvariantCulture);
                var s = v.ToString() ?? "";                 // "Int32:12"
                var colon = s.IndexOf(':');
                return colon >= 0 ? s.Substring(colon + 1) : s;
            }
            catch (Exception) { return ""; }
        }
    }

    /// <summary>Reads the triangles of an object. Navisworks gives them only through its COM interface, piece by piece.</summary>
    internal sealed class NavisShapes
    {
        private readonly double _toMetres;
        public NavisShapes(double toMetres) { _toMetres = toMetres; }

        /// <param name="nextPiece">Called between pieces, never inside a Navisworks callback; may throw <see cref="ReadStopped"/>.</param>
        public void Read(ModelItem item, ShapeWriter to, Action nextPiece)
        {
            foreach (var piece in item.DescendantsAndSelf.Where(i => i.HasGeometry))
            {
                if (to.Full) return;
                nextPiece();
                ComApi.InwOaPath path = ComApiBridge.ToInwOaPath(piece);
                var mine = Ints(path.ArrayData);
                foreach (ComApi.InwOaFragment3 frag in path.Fragments())
                {
                    // Repeated objects share one shape, and Navisworks then lists the pieces of every copy. Keep only this one's.
                    if (!Ints(frag.path.ArrayData).SequenceEqual(mine)) continue;
                    var m = new double[16];
                    Array.Copy((Array)(object)((ComApi.InwLTransform3f3)(object)frag.GetLocalToWorldMatrix()).Matrix, 1, m, 0, 16);
                    frag.GenerateSimplePrimitives(ComApi.nwEVertexProperty.eNORMAL, new Triangles(m, _toMetres, to));
                }
            }
        }

        private static int[] Ints(object data)
        {
            var a = (Array)data;
            var r = new int[a.Length];
            int i = 0;
            foreach (var v in a) r[i++] = Convert.ToInt32(v, CultureInfo.InvariantCulture);
            return r;
        }
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public sealed class Triangles : ComApi.InwSimplePrimitivesCB
    {
        private readonly double[] _m;
        private readonly double _scale;
        private readonly ShapeWriter _to;
        private readonly float[] _c = new float[3];
        private readonly double[] _p = new double[9];

        internal Triangles(double[] m, double scale, ShapeWriter to) { _m = m; _scale = scale; _to = to; }

        public void Triangle(ComApi.InwSimpleVertex a, ComApi.InwSimpleVertex b, ComApi.InwSimpleVertex c)
        {
            if (_to.Full) return;
            Corner(a, 0); Corner(b, 3); Corner(c, 6);
            _to.Triangle(_p);
        }

        private void Corner(ComApi.InwSimpleVertex v, int at)
        {
            var a = (Array)v.coord;                         // counts from 1, so it cannot be cast to float[]
            Array.Copy(a, a.GetLowerBound(0), _c, 0, 3);
            Matrix.Apply(_m, _c[0], _c[1], _c[2], _scale, _p, at);
        }

        public void Line(ComApi.InwSimpleVertex a, ComApi.InwSimpleVertex b) { }
        public void Point(ComApi.InwSimpleVertex a) { }
        public void SnapPoint(ComApi.InwSimpleVertex a) { }
    }
}
