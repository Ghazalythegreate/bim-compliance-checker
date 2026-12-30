using System;
using System.Collections.Generic;
using System.Linq;

namespace BimChecker.Navisworks.Core
{
    /// <summary>Walks the selection tree and groups the objects. Shapes are not read here: that is the slow part and only wanted for a few.</summary>
    public sealed class TreeReader
    {
        public const int PropertySampleSize = 5;
        private readonly Dictionary<string, ObjectGroup> _byKey = new Dictionary<string, ObjectGroup>(StringComparer.Ordinal);
        private readonly Action<int> _progress;
        public readonly List<ObjectGroup> Groups = new List<ObjectGroup>();
        public readonly List<string> Files = new List<string>();
        public int ObjectCount { get; private set; }
        public int Unreadable { get; private set; }

        /// <param name="progress">Called with the number of objects found so far; throws <see cref="ReadStopped"/> to stop.</param>
        public TreeReader(Action<int>? progress = null) { _progress = progress ?? (_ => { }); }

        public void Read(ITreeItem root) => Walk(root, "", new List<string>());

        private void Walk(ITreeItem item, string file, List<string> path)
        {
            if (item.IsFile)
            {
                file = item.Name;
                path = new List<string>();
                Files.Add(file);
            }
            else if (IsObject(item)) { AddObject(item, file, path); return; }
            else path = new List<string>(path) { item.Name.Length > 0 ? item.Name : item.TypeName };

            foreach (var c in item.Children) Walk(c, file, path);
        }

        /// <summary>
        /// A composite is one object by definition. An insert is one object (a light pole block) unless it holds layers or
        /// objects of its own, which means it is a whole drawing attached as a reference.
        /// </summary>
        private static bool IsObject(ITreeItem i)
        {
            if (i.IsLayer || i.IsCollection && !i.HasGeometry) return false;
            if (i.IsComposite) return true;
            if (i.IsInsert) return !i.Children.Any(c => c.IsLayer || c.IsFile || c.IsComposite || c.Children.Any(g => g.IsLayer || g.IsComposite));
            return i.HasGeometry;
        }

        private void AddObject(ITreeItem item, string file, List<string> path)
        {
            var o = new ModelObject { Id = ++ObjectCount, Name = item.Name, Item = item, Hidden = item.IsHidden };
            try { o.Box = item.GetBox(); }
            catch (Exception e) when (!(e is ReadStopped)) { Unreadable++; }

            var where = string.Join(" > ", path);
            var key = file + "\n" + where + "\n" + item.TypeName;
            if (!_byKey.TryGetValue(key, out var g))
            {
                g = new ObjectGroup { Id = Groups.Count + 1, File = file, Path = where, TypeName = item.TypeName, Kind = Kinds.Guess(where, item.TypeName, item.Name) };
                g.ReadShape = g.Kind == Kinds.Ground;
                _byKey.Add(key, g);
                Groups.Add(g);
            }
            g.Objects.Add(o);
            if (o.Box is Box b) g.Box.Add(b);
            if (g.Objects.Count <= PropertySampleSize) SampleProperties(g, item);
            if (ObjectCount % 200 == 0) _progress(ObjectCount);
        }

        private void SampleProperties(ObjectGroup g, ITreeItem item)
        {
            try
            {
                foreach (var p in item.GetProperties())
                {
                    var s = g.Properties.FirstOrDefault(x => x.Tab == p.Tab && x.Name == p.Name);
                    if (s is null) g.Properties.Add(s = new PropertySample { Tab = p.Tab, Name = p.Name });
                    s.Count++;
                    if (s.Examples.Count < 3 && p.Value.Length > 0 && !s.Examples.Contains(p.Value)) s.Examples.Add(p.Value);
                }
            }
            catch (Exception e) when (!(e is ReadStopped)) { Unreadable++; }
        }
    }
}
