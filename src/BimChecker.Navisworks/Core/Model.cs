using System;
using System.Collections.Generic;

namespace BimChecker.Navisworks.Core
{
    /// <summary>One item of the Navisworks selection tree, as far as the reader needs it. Tests use a made-up tree.</summary>
    public interface ITreeItem
    {
        string Name { get; }
        /// <summary>The type shown in Navisworks, e.g. "TIN Surface", "Layer", "File".</summary>
        string TypeName { get; }
        bool IsFile { get; }
        bool IsLayer { get; }
        bool IsCollection { get; }
        bool IsInsert { get; }
        bool IsComposite { get; }
        bool HasGeometry { get; }
        bool IsHidden { get; }
        IEnumerable<ITreeItem> Children { get; }
        /// <summary>World box in metres, or null when the item has none.</summary>
        Box? GetBox();
        IEnumerable<PropertyValue> GetProperties();
    }

    public struct Box
    {
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        public Box(double x1, double y1, double z1, double x2, double y2, double z2)
        { MinX = x1; MinY = y1; MinZ = z1; MaxX = x2; MaxY = y2; MaxZ = z2; }

        public static Box Nothing => new Box(double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue);
        public bool IsNothing => MinX > MaxX;

        public void Add(double x, double y, double z)
        {
            if (x < MinX) MinX = x; if (x > MaxX) MaxX = x;
            if (y < MinY) MinY = y; if (y > MaxY) MaxY = y;
            if (z < MinZ) MinZ = z; if (z > MaxZ) MaxZ = z;
        }

        public void Add(Box b) { if (b.IsNothing) return; Add(b.MinX, b.MinY, b.MinZ); Add(b.MaxX, b.MaxY, b.MaxZ); }

        /// <summary>The largest distance between matching sides of two boxes.</summary>
        public double Difference(Box o)
        {
            double d = 0;
            foreach (var v in new[] { MinX - o.MinX, MinY - o.MinY, MinZ - o.MinZ, MaxX - o.MaxX, MaxY - o.MaxY, MaxZ - o.MaxZ }) d = Math.Max(d, Math.Abs(v));
            return d;
        }
    }

    public struct PropertyValue
    {
        public string Tab, Name, Value;
        public PropertyValue(string tab, string name, string value) { Tab = tab; Name = name; Value = value; }
    }

    /// <summary>One thing a person would click on: a pole, a pipe, a surface.</summary>
    public sealed class ModelObject
    {
        public int Id;
        public string Name = "";
        public Box? Box;
        public bool Hidden;
        public ITreeItem Item = null!;
    }

    /// <summary>Objects that sit at the same place in the tree and have the same type.</summary>
    public sealed class ObjectGroup
    {
        public int Id;
        public string File = "";
        /// <summary>Tree levels between the file and the object, joined with " > ".</summary>
        public string Path = "";
        public string TypeName = "";
        public string Kind = Kinds.Other;
        public bool ReadShape;
        public Box Box = Core.Box.Nothing;
        public readonly List<ModelObject> Objects = new List<ModelObject>();
        public readonly List<PropertySample> Properties = new List<PropertySample>();
    }

    public sealed class PropertySample
    {
        public string Tab = "", Name = "";
        public int Count;
        public readonly List<string> Examples = new List<string>();
    }

    public sealed class ReadStopped : Exception { public ReadStopped() : base("Stopped by the user.") { } }
}
