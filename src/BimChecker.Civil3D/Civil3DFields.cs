using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using BimChecker.AddinUi;
using BimChecker.Core.Drawings;

namespace BimChecker.Civil3D
{
    /// <summary>
    /// The present value of an attribute that holds fields (see <see cref="FieldText"/>). The layout name and file name are
    /// worked out from the field's code. A field on a property of an object is updated by AutoCAD itself, only in a copy
    /// read from the file into memory, which is never saved. Everything else keeps its saved text and is marked as not sure.
    /// </summary>
    internal static class Civil3DFields
    {
        public static FieldText.Result Text(AttributeReference a, string saved, string layout, string path, Database db, bool inMemory, Transaction tr)
        {
            var kept = new FieldText.Result { Text = saved };
            try
            {
                Field? root = null;
                try { if (tr.GetObject(a.GetField(), OpenMode.ForRead) is Field f) root = f; }
                catch (System.Exception) { }
                Field[] children = System.Array.Empty<Field>();
                if (root is not null)
                {
                    var list = new List<Field>();
                    foreach (ObjectId id in root.GetChildrenIds()) if (tr.GetObject(id, OpenMode.ForRead) is Field c) list.Add(c);
                    children = list.ToArray();
                }

                string? code = null;
                try { code = a.getTextWithFieldCodes(); } catch (System.Exception) { }
                if ((code is null || !code.Contains("%<")) && root is not null)
                {
                    code = root.GetFieldCode(FieldCodeFlags.FieldCode);
                    if (children.Length > 0) code = FieldText.Expand(code, children.Select(c => c.GetFieldCode(FieldCodeFlags.FieldCode)).ToList());
                    else if (code.StartsWith("\\Ac")) code = "%<" + code + ">%";
                }

                var now = FieldText.Resolve(code, saved, layout, path, (i, inner) =>
                    inMemory && i < children.Length && inner.TrimStart().StartsWith("\\AcObjProp", System.StringComparison.OrdinalIgnoreCase) ? Updated(children[i], db) : null);
                if (!now.Sure)
                {
                    AddinSettings.Log($"  {layout}, {a.Tag}: field not updated, saved text '{saved}', code {code ?? "not read"}");
                    return now;
                }
                if (a.IsMTextAttribute)
                {
                    // The code of a multi-line attribute carries its formatting: let AutoCAD take it off.
                    using var plain = new MText();
                    plain.SetDatabaseDefaults(db);
                    plain.Contents = now.Text;
                    now.Text = plain.Text;
                }
                return now;
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log($"  {layout}, {a.Tag}: field not read: {ex.Message}");
                return kept;
            }
        }

        private static string? Updated(Field field, Database db)
        {
            const string step = "reading a field of the title block";
            if (StepTrace.LeftOut(step) is not null) return null;
            StepTrace.Step(step, log: false);
            field.UpgradeOpen();
            try
            {
                field.Evaluate((int)FieldEvaluationContext.Demand, db);
                return field.EvaluationStatus.Status == FieldEvaluationStatus.Success ? field.GetStringValue() : null;
            }
            finally { field.DowngradeOpen(); }
        }
    }
}
