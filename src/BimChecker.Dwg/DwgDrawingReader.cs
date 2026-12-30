using System.Diagnostics;
using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using BimChecker.Core.Drawings;
using BimChecker.Core.Engine;

namespace BimChecker.Dwg;

/// <summary>
/// Reads a drawing DWG for the drawing check without AutoCAD: title blocks on every layout, the layers of what is drawn,
/// viewport scales and xrefs. Gives the same values as Civil3DDrawings in the add-in, so keep the two alike. Read-only.
/// </summary>
public static class DwgDrawingReader
{
    /// <param name="path">The file to read.</param>
    /// <param name="answer">Gets the time of each step and the lines for the log.</param>
    public static DrawingFile Read(string path, ReaderAnswer answer)
    {
        var clock = Stopwatch.StartNew();
        void Took(string step) { answer.Steps.Add(new ReaderStep { Name = step, Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1) }); clock.Restart(); }

        var faults = new List<string>();
        CadDocument doc;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            // KeepUnknownEntities: the pipes and labels of a bound Civil 3D drawing are objects this library does not know, and they are on layers too.
            doc = DwgReader.Read(stream, new DwgReaderConfiguration { Failsafe = true, KeepUnknownEntities = true },
                (_, e) => { if (e.NotificationType == NotificationType.Error) faults.Add(e.Message); });
        Took("load");

        var file = new DrawingFile { Path = path, Layers = Layers(doc, out int objects) };
        answer.Objects = objects;
        Took("layers");
        foreach (var layout in doc.Layouts.Where(l => l.IsPaperSpace && l.AssociatedBlock is not null))
        {
            var block = TitleBlockPick.Choose(TitleBlocks(layout, path, answer), layout.Name, file.Name);
            if (block is null || layout.Name.Contains("SPLASH", StringComparison.OrdinalIgnoreCase)) continue;
            file.Sheets.Add(new DrawingSheet { Name = layout.Name, TitleBlock = block, Viewports = Viewports(doc, layout) });
        }
        Took("title blocks");
        foreach (var b in doc.BlockRecords.Where(IsXref))
        {
            // An xref inside an xref is that drawing's own matter.
            if (b.Name.Contains('|') || !Placed(doc, b)) continue;
            var saved = b.BlockEntity.XRefPath ?? "";
            file.Xrefs.Add(new DrawingXref { Name = b.Name, SavedPath = saved, Found = DrawingXref.Exists(path, saved) });
        }
        Took("xrefs");

        // Two entries of the same name (names in another alphabet do that) cost nothing: objects keep their own layer and block.
        var real = faults.Where(f => !f.EndsWith("already exists", StringComparison.Ordinal)).ToList();
        foreach (var f in real.Distinct().Take(5)) answer.Log.Add("read error: " + f);
        // Nothing found while parts could not be read: not proof that there is no title block. Civil 3D must look.
        if (real.Count > 0 && file.Sheets.Count == 0) answer.Error = $"no title block found, and {real.Count} parts of the file could not be read";
        return file;
    }

    private static bool IsXref(BlockRecord b) => (b.BlockEntity.Flags & (BlockTypeFlags.XRef | BlockTypeFlags.XRefOverlay)) != 0;
    private static bool IsFrozen(Layer? l) => l is not null && (l.Flags & LayerFlags.Frozen) != 0;
    private static bool IsOff(Layer? l) => l is not null && !l.IsOn;
    private static bool Placed(CadDocument doc, BlockRecord b) => doc.BlockRecords.Any(r => r.Entities.OfType<Insert>().Any(i => i.Block == b));

    /// <summary>
    /// Every layer of the drawing (xref layers left out) with how many elements of the drawing are on it: model space,
    /// layouts, and the parts of the blocks inserted there. Unused block definitions and the content of xrefs do not count.
    /// </summary>
    private static List<SnapshotElement> Layers(CadDocument doc, out int objects)
    {
        var counts = new Dictionary<Layer, int>();
        var done = new HashSet<BlockRecord>();
        var todo = new Stack<BlockRecord>(doc.BlockRecords.Where(b => b.Layout is not null));
        int seen = 0;
        void Count(Entity e) { seen++; if (e.Layer is { } l) counts[l] = counts.GetValueOrDefault(l) + 1; }
        while (todo.Count > 0)
        {
            var space = todo.Pop();
            if (!done.Add(space) || IsXref(space)) continue;
            foreach (var e in space.Entities)
            {
                if (e.IsInvisible) continue;
                // The definition of an attribute is not drawn; the attributes of the inserted block are.
                if (e is AttributeDefinition d && (d.Flags & AttributeFlags.Constant) == 0 && space.Layout is null) continue;
                Count(e);
                if (e is not Insert i) continue;
                if (i.Block is not null) todo.Push(i.Block);
                foreach (var a in i.Attributes) if (!IsHidden(a)) Count(a);
            }
        }
        objects = seen;
        var list = new List<SnapshotElement>();
        // The table keeps one of two layers of the same name, so the layers of the objects are added to it.
        foreach (var l in doc.Layers.Concat(counts.Keys).Distinct())
        {
            if ((l.Flags & LayerFlags.XrefDependent) != 0 || l.Name.Contains('|')) continue;
            int n = counts.GetValueOrDefault(l);
            var e = new SnapshotElement { Id = l.Handle.ToString("X"), Kind = "Layer", Category = "Layers", Name = l.Name };
            e.Props["IsFrozen"] = IsFrozen(l) ? "true" : "false";
            e.Props["IsOff"] = IsOff(l) ? "true" : "false";
            e.Props["ObjectCount"] = n.ToString(CultureInfo.InvariantCulture);
            e.Props["OnDrawing"] = n > 0 ? "true" : "false";
            list.Add(e);
        }
        return list;
    }

    private static bool IsHidden(AttributeEntity a) => a.IsInvisible || (a.Flags & AttributeFlags.Hidden) != 0;

    // ---------------- title blocks ----------------

    /// <summary>The visible blocks with attributes on a layout; when none is a title block, also the title blocks inside other blocks.</summary>
    private static List<SnapshotElement> TitleBlocks(Layout layout, string path, ReaderAnswer answer)
    {
        var placed = layout.AssociatedBlock.Entities.OfType<Insert>().Where(i => !i.IsInvisible && !IsFrozen(i.Layer)).ToList();
        var found = placed.Where(i => i.Attributes.Any()).Select(i => Element(i, layout.Name, path, answer)).ToList();
        if (found.Any(TitleBlockPick.IsTitleBlock) || layout.Name.Contains("SPLASH", StringComparison.OrdinalIgnoreCase)) return found;
        var done = new HashSet<BlockRecord>();
        var todo = new Queue<BlockRecord>(placed.Where(i => i.Block is not null).Select(i => i.Block));
        while (todo.Count > 0)
        {
            var at = todo.Dequeue();
            if (!done.Add(at) || IsXref(at)) continue;
            foreach (var i in at.Entities.OfType<Insert>())
            {
                if (i.IsInvisible || IsFrozen(i.Layer)) continue;
                if (TitleBlockPick.HasNumber(i.Attributes.Select(a => a.Tag ?? "")))
                {
                    found.Add(Element(i, layout.Name, path, answer));
                    answer.Log.Add($"title block of {layout.Name} found inside another block: {i.Block?.Name}");
                }
                else if (i.Block is not null) todo.Enqueue(i.Block);
            }
        }
        return found;
    }

    private static SnapshotElement Element(Insert i, string layout, string path, ReaderAnswer answer)
    {
        var name = (i.Block?.Source ?? i.Block)?.Name ?? "";
        var e = new SnapshotElement { Id = i.Handle.ToString("X"), Kind = "TitleBlock", Category = "Title Blocks", Name = name };
        e.Props["Container"] = layout;
        e.Props["Layout"] = layout;
        e.Props["BlockName"] = name;
        foreach (var a in i.Attributes)
        {
            // Not seen on the sheet, so not part of it: the template keeps a hidden revision row with "XX" in it.
            if (string.IsNullOrEmpty(a.Tag) || IsHidden(a) || IsFrozen(a.Layer) || IsOff(a.Layer)) continue;
            bool lines = a.MText is { } mt && !string.IsNullOrEmpty(mt.Value);
            var text = (lines ? a.MText!.PlainText : a.Value) ?? "";
            if (Code(a) is { } code)
            {
                var now = FieldText.Resolve(code, text, layout, path);
                if (!now.Sure)
                {
                    e.Unsure ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    e.Unsure[a.Tag] = "it is a field, and the text saved in the file may be older than what the open drawing shows";
                    answer.Log.Add($"{layout}, {a.Tag}: field not updated, saved text '{text}', code {code}");
                }
                else
                {
                    if (lines) now.Text = new MText { Value = now.Text }.PlainText ?? "";
                    if (!string.Equals(now.Text.Trim(), text.Trim(), StringComparison.Ordinal)) answer.Log.Add($"{layout}, {a.Tag}: the file holds the old field text '{text}'; read as '{now.Text}'");
                }
                text = now.Text;
            }
            e.Props[a.Tag] = text.Replace("\r", "").Trim();
        }
        return e;
    }

    /// <summary>The attribute's text with its field codes, or null when it holds no field. "" for a field whose code is not there.</summary>
    private static string? Code(CadObject a)
    {
        if (a.XDictionary is not { } x || !x.TryGetEntry<CadDictionary>("ACAD_FIELD", out var fields) || fields is null) return null;
        if (!fields.TryGetEntry<Field>("TEXT", out var root) || root is null) return "";
        var children = root.Children?.Select(c => c.FieldCode ?? "").ToList() ?? [];
        var code = root.FieldCode ?? "";
        return children.Count > 0 ? FieldText.Expand(code, children) : code.StartsWith(@"\Ac", StringComparison.Ordinal) ? "%<" + code + ">%" : code;
    }

    // ---------------- viewports ----------------

    private static List<DrawingViewport> Viewports(CadDocument doc, Layout layout)
    {
        // Layouts are drawn in millimetres.
        double mm = doc.Header.InsUnits switch
        {
            ACadSharp.Types.Units.UnitsType.Millimeters => 1, ACadSharp.Types.Units.UnitsType.Centimeters => 10,
            ACadSharp.Types.Units.UnitsType.Feet => 304.8, ACadSharp.Types.Units.UnitsType.Inches => 25.4, _ => 1000,
        };
        var list = new List<DrawingViewport>();
        foreach (var v in layout.AssociatedBlock.Entities.OfType<Viewport>())
        {
            if (v.RepresentsPaper || (v.Status & (ViewportStatusFlags.ViewportOff | ViewportStatusFlags.PerspectiveMode)) != 0 || v.ViewHeight <= 0 || v.Height <= 0) continue;
            double scale = v.Height / v.ViewHeight;
            // Drawings with the wrong units setting are common, so metres and millimetres are both accepted.
            list.Add(new DrawingViewport { Area = v.Width * v.Height, Scales = new[] { mm, 1000.0, 1.0 }.Distinct().Select(f => f / scale).ToList() });
        }
        return list;
    }
}
