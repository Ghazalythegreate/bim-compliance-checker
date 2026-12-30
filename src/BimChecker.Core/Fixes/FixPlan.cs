namespace BimChecker.Core.Fixes;

/// <summary>What the tool needs to know of the open drawing to plan the fixes. Read by the Civil 3D part.</summary>
public sealed class FixModel
{
    public string FileName { get; set; } = "";
    /// <summary>Every object with a name of the convention, and every object a ticked row is about; by handle.</summary>
    public Dictionary<string, FixObject> Objects { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FixLayer> Layers { get; } = [];
}

public sealed class FixObject
{
    public required string Id { get; init; }
    /// <summary>"Alignment", "Profile", "PipeNetwork", "Pipe"...</summary>
    public required string Kind { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Two objects of one kind cannot share a name inside this: the alignment's id for profiles, else empty.</summary>
    public string Scope { get; init; } = "";
    /// <summary>Comes from another drawing through a data shortcut.</summary>
    public bool Reference { get; init; }
    public bool CanRename { get; init; } = true;
    public Dictionary<string, FixField> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public enum FieldState { Ready, /// <summary>Not on the object, but one property set of the drawing has it and can be attached.</summary>
    CanAttach, NotThere, /// <summary>Civil 3D works the value out itself, or the field is locked.</summary>
    ReadOnly }

public sealed class FixField
{
    public string Value { get; init; } = "";
    public FieldState State { get; init; }
    public string Set { get; init; } = "";
}

public sealed class FixLayer
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool FromXref { get; init; }
}

public enum FixAction { RenameObject, RenameLayer, MoveToLayer, SetValue }
public enum FixState { Ready, Skipped, Done, Failed }

public sealed class FixStep
{
    public required FixRow Row { get; init; }
    public FixAction Action { get; set; }
    public FixState State { get; set; }
    /// <summary>Why it is skipped or failed, or what else happens.</summary>
    public string Note { get; set; } = "";
}

/// <summary>
/// Decides, before anything is changed, what happens with each ticked row. Nothing is guessed: when the model is not as
/// the Excel says, the row is skipped with the reason.
/// </summary>
public sealed class FixPlan
{
    /// <summary>In the order they have to be made.</summary>
    public List<FixStep> Steps { get; } = [];
    public int NotTicked { get; private set; }
    /// <summary>Said above the list, e.g. that the Excel is of another model.</summary>
    public string? Stop { get; private set; }
    public List<string> Notes { get; } = [];
    public int Ready => Steps.Count(s => s.State == FixState.Ready);

    public static FixPlan Make(FixWorkbook excel, FixModel model)
    {
        var plan = new FixPlan { NotTicked = excel.Rows.Count(r => !r.Ticked) };
        if (!excel.IsFor(model.FileName))
        {
            plan.Stop = $"This Excel belongs to {excel.Rules.Model}, but the open model is {model.FileName}. Nothing can be applied.";
            return plan;
        }
        if (excel.Unclear is { Count: > 0 } unclear)
            plan.Notes.Add($"{unclear.Count} row{(unclear.Count == 1 ? " has" : "s have")} something else than Yes or No under 'Apply?' (e.g. row {unclear[0].No}: \"{unclear[0].Tick}\"). They count as not ticked.");

        var ticked = excel.Rows.Where(r => r.Ticked).Select(r => new FixStep { Row = r }).ToList();
        foreach (var twice in ticked.GroupBy(s => (s.Row.What == FixKinds.Layer, s.Row.Id.ToUpperInvariant(), s.Row.Field.ToUpperInvariant())).Where(g => g.Select(s => s.Row.New).Distinct().Count() > 1))
            foreach (var s in twice) Skip(s, "The same field is ticked in two rows with different values. Keep one of them.");
        foreach (var twice in ticked.Where(s => s.State == FixState.Ready).GroupBy(s => (s.Row.What == FixKinds.Layer, s.Row.Id.ToUpperInvariant(), s.Row.Field.ToUpperInvariant())))
            foreach (var s in twice.Skip(1)) Skip(s, "The same change is already in another row.");

        var layers = Layers(ticked.Where(s => s.Row.What == FixKinds.Layer).ToList(), model, excel.Rules);
        var names = Names(ticked.Where(s => s.Row.What == FixKinds.Name).ToList(), model, excel.Rules);
        var values = Values(ticked.Where(s => s.Row.What != FixKinds.Layer && s.Row.What != FixKinds.Name).ToList(), model, excel.Rules);
        plan.Steps.AddRange(names);
        plan.Steps.AddRange(layers);
        plan.Steps.AddRange(values);
        if (names.Any(s => s.State == FixState.Ready))
            plan.Notes.Add("Renamed objects that other drawings use through data shortcuts: after saving, right-click Data Shortcuts > Validate Data Shortcuts, then synchronise each drawing that uses them and choose \"Update the reference name\".");
        return plan;
    }

    private static void Skip(FixStep s, string why) { s.State = FixState.Skipped; s.Note = why; }

    /// <summary>What holds for every row. False: skipped.</summary>
    private static bool Common(FixStep s, string? now)
    {
        if (s.State != FixState.Ready) return false;
        if (s.Row.New.Length == 0) { Skip(s, "Ticked, but the new value is empty."); return false; }
        if (now is null) { Skip(s, "Not in the open model any more."); return false; }
        if (now.Trim() == s.Row.New) { Skip(s, "The model already has this value."); return false; }
        if (now.Trim() != s.Row.Now) { Skip(s, $"Changed since the check: it is now {(now.Trim().Length == 0 ? "empty" : $"\"{now.Trim()}\"")}."); return false; }
        return true;
    }

    private static List<FixStep> Names(List<FixStep> steps, FixModel model, FixRules rules)
    {
        foreach (var s in steps)
        {
            s.Action = FixAction.RenameObject;
            var o = model.Objects.TryGetValue(s.Row.Id, out var found) ? found : null;
            if (!Common(s, o?.Name)) continue;
            if (o!.Reference) Skip(s, "Comes from another drawing through a data shortcut: rename it there.");
            else if (!o.CanRename) Skip(s, "This kind of object cannot be renamed by the tool.");
            else if (rules.NameProblem(o.Kind, s.Row.New) is { } p) Skip(s, p);
        }
        // A new name may be free only because its owner is renamed too. A skipped row keeps its old name, which can stop another one: repeat.
        string Key(FixObject o, string name) => (o.Kind + "|" + o.Scope + "|" + name).ToUpperInvariant();
        for (bool again = true; again;)
        {
            again = false;
            var ready = steps.Where(s => s.State == FixState.Ready).ToDictionary(s => s.Row.Id, StringComparer.OrdinalIgnoreCase);
            var after = model.Objects.Values.GroupBy(o => Key(o, ready.TryGetValue(o.Id, out var s) ? s.Row.New : o.Name)).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var s in ready.Values)
            {
                var o = model.Objects[s.Row.Id];
                var same = after[Key(o, s.Row.New)].Where(x => x.Id != o.Id).ToList();
                if (same.Count == 0) continue;
                Skip(s, same.Any(x => ready.ContainsKey(x.Id)) ? "Two ticked objects would get this same name." : "Another object already has this name.");
                again = true;
            }
        }
        return Ordered(steps, s => Key(model.Objects[s.Row.Id], model.Objects[s.Row.Id].Name), s => Key(model.Objects[s.Row.Id], s.Row.New));
    }

    /// <summary>A name is given only after the object that has it now got its new one. Objects that swap names are left to the modeler.</summary>
    private static List<FixStep> Ordered(List<FixStep> steps, Func<FixStep, string> from, Func<FixStep, string> to)
    {
        var done = new List<FixStep>();
        var open = steps.Where(s => s.State == FixState.Ready).ToList();
        while (open.Count > 0)
        {
            var held = open.GroupBy(from).ToDictionary(g => g.Key, g => g.First());
            var free = open.Where(s => !held.TryGetValue(to(s), out var by) || by == s).ToList();
            if (free.Count == 0) { foreach (var s in open) Skip(s, "These names go round in a circle (each new name is the present name of another one): rename one by hand first."); break; }
            done.AddRange(free);
            open = open.Except(free).ToList();
        }
        done.AddRange(steps.Where(s => s.State == FixState.Skipped));
        return done;
    }

    private static List<FixStep> Layers(List<FixStep> steps, FixModel model, FixRules rules)
    {
        var byId = model.Layers.GroupBy(l => l.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var s in steps)
        {
            s.Action = FixAction.RenameLayer;
            var l = byId.TryGetValue(s.Row.Id, out var found) ? found : null;
            if (!Common(s, l?.Name)) continue;
            if (l!.FromXref) Skip(s, "The layer belongs to an attached drawing: correct it there.");
            else if (l.Name is "0" || l.Name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)) Skip(s, "AutoCAD does not let this layer be renamed.");
            else if (rules.LayerProblem(s.Row.New) is { } p) Skip(s, p);
        }
        string Now(FixStep s) => byId[s.Row.Id].Name.ToUpperInvariant();
        var ordered = Ordered(steps, Now, s => s.Row.New.ToUpperInvariant());
        // The layer is there already (or an earlier row makes it): its objects move to it, the old layer stays empty.
        var names = new HashSet<string>(model.Layers.Select(l => l.Name.ToUpperInvariant()));
        foreach (var s in ordered.Where(s => s.State == FixState.Ready))
        {
            var to = s.Row.New.ToUpperInvariant();
            if (to != Now(s) && names.Contains(to))
            {
                s.Action = FixAction.MoveToLayer;
                s.Note = $"{s.Row.New} exists already: the objects move to it. Purge the old layer afterwards.";
            }
            else { names.Remove(Now(s)); names.Add(to); }
        }
        return ordered;
    }

    private static List<FixStep> Values(List<FixStep> steps, FixModel model, FixRules rules)
    {
        foreach (var s in steps)
        {
            s.Action = FixAction.SetValue;
            var o = model.Objects.TryGetValue(s.Row.Id, out var found) ? found : null;
            var f = o is not null && o.Fields.TryGetValue(s.Row.Field, out var ff) ? ff : null;
            if (!Common(s, o is null ? null : f?.Value ?? "")) continue;
            if (o!.Reference) Skip(s, "Comes from another drawing through a data shortcut: fill it in there.");
            else if (f is null || f.State == FieldState.NotThere) Skip(s, "The object has no such field, and no single property set of this drawing has it. Attach the project property set first.");
            else if (f.State == FieldState.ReadOnly) Skip(s, "Civil 3D fills this field in itself, or it is locked.");
            else if (rules.ValueProblem(s.Row.Field, s.Row.New) is { } p) Skip(s, p);
            else if (f.State == FieldState.CanAttach) s.Note = $"The property set '{f.Set}' is attached to the object first.";
        }
        return steps;
    }
}

/// <summary>Makes one change in the drawing. Throws when it cannot; then nothing of that one change stays.</summary>
public interface IFixApplier
{
    void RenameObject(string id, string name);
    void RenameLayer(string id, string name);
    /// <summary>Returns how many objects moved.</summary>
    int MoveToLayer(string id, string layer);
    void SetValue(string id, string field, string value);
}

public static class FixRun
{
    /// <summary>Makes every change of the plan that is ready. One that fails does not stop the others.</summary>
    public static void Apply(FixPlan plan, IFixApplier model, Action<int>? progress = null)
    {
        if (plan.Stop is not null) return;
        int n = 0;
        foreach (var s in plan.Steps.Where(s => s.State == FixState.Ready).ToList())
        {
            try
            {
                switch (s.Action)
                {
                    case FixAction.RenameObject: model.RenameObject(s.Row.Id, s.Row.New); break;
                    case FixAction.RenameLayer: model.RenameLayer(s.Row.Id, s.Row.New); break;
                    case FixAction.MoveToLayer:
                        int moved = model.MoveToLayer(s.Row.Id, s.Row.New);
                        s.Note = $"{moved} object{(moved == 1 ? "" : "s")} moved to the existing layer {s.Row.New}. Purge the old layer.";
                        break;
                    default: model.SetValue(s.Row.Id, s.Row.Field, s.Row.New); break;
                }
                s.State = FixState.Done;
            }
            catch (Exception ex) { s.State = FixState.Failed; s.Note = "Civil 3D refused it: " + ex.Message; }
            progress?.Invoke(++n);
        }
    }

    public static string Word(FixStep s) => s.State switch
    {
        FixState.Ready => s.Action == FixAction.MoveToLayer ? "Will move" : "Will change",
        FixState.Done => "Done", FixState.Failed => "Failed", _ => "Skipped",
    };

    /// <summary>The result of each ticked row, as an Excel.</summary>
    public static void SaveResults(string path, FixPlan plan, string model, string excel, string user, DateTime at, string tool)
    {
        var x = new Registers.XlsxSheet
        {
            Name = "Fixes applied", Title = model + ": fixes applied",
            Columns = [("No", 6), ("What", 14), ("Object", 16), ("Name", 34), ("Field", 26), ("Value before", 40), ("New value", 40), ("Result", 12), ("Note", 70), ("Id in Civil 3D", 14)],
        };
        x.Notes.Add($"{at:yyyy-MM-dd HH:mm}, by {user}, with {tool}, from {excel}.");
        x.Notes.Add($"{plan.Steps.Count(s => s.State == FixState.Done)} done, {plan.Steps.Count(s => s.State == FixState.Failed)} failed, {plan.Steps.Count(s => s.State == FixState.Skipped)} skipped, {plan.NotTicked} not ticked. The tool did not save the model: these changes are in it only if it was saved afterwards.");
        foreach (var n in plan.Notes) x.Notes.Add(n);
        foreach (var s in plan.Steps.OrderBy(s => s.Row.No))
        {
            x.Add(s.Row.No, s.Row.What, s.Row.Object, s.Row.Name, s.Row.Field, s.Row.Now.Length == 0 ? FixWorkbook.Empty : s.Row.Now, s.Row.New, Word(s), s.Note, s.Row.Id);
            if (s.State != FixState.Done) x.Mark(7);
        }
        Registers.XlsxWriter.Write(path, [x]);
    }
}
