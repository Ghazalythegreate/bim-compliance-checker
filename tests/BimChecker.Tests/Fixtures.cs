using ClosedXML.Excel;

namespace BimChecker.Tests;

/// <summary>Synthetic checklists that copy the two real layouts we support, without client content.</summary>
internal static class Fixtures
{
    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bimcheck-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Layout A: title rows, two-line header, merged Category column, No./Checkpoint/Description/Importance.</summary>
    public static string QaTable(string dir)
    {
        var path = Path.Combine(dir, "qa-table.xlsx");
        using var wb = new XLWorkbook();
        var cover = wb.AddWorksheet("Document Reference");
        cover.Cell(1, 1).Value = "Document Reference";
        cover.Cell(3, 1).Value = "Client"; cover.Cell(3, 2).Value = "Example Client";

        var ws = wb.AddWorksheet("C3D QA");
        ws.Cell(1, 1).Value = "Model QA/QC Checklist";
        ws.Range(1, 1, 2, 8).Merge();
        string[] h = ["Category", "No.", "Checkpoint", "Description", "Pass/Fail", "Importance", "Self-Assessment", ""];
        for (int i = 0; i < h.Length; i++) ws.Cell(3, i + 1).Value = h[i];
        foreach (var c in new[] { 1, 2, 3, 4, 5, 6 }) ws.Range(3, c, 4, c).Merge();
        ws.Cell(4, 7).Value = "Pass/Fail"; ws.Cell(4, 8).Value = "Comment";

        ws.Cell(5, 1).Value = "1. Project Setup";
        ws.Range(5, 1, 6, 1).Merge();
        Row(ws, 5, "1.1", "Units", "Model has units as per approved BEP", "High");
        Row(ws, 6, "1.2", "Objects layer", "No objects are present on Layers 0 or Defpoints", "Medium");
        ws.Cell(8, 1).Value = "2.Model Checking";
        Row(ws, 8, "2.1", "Pipes Connection", "All pipes connected to manholes", "High");
        wb.SaveAs(path);
        return path;
    }

    private static void Row(IXLWorksheet ws, int r, string no, string cp, string desc, string imp)
    {
        ws.Cell(r, 2).Value = no; ws.Cell(r, 3).Value = cp; ws.Cell(r, 4).Value = desc;
        ws.Cell(r, 5).Value = "<Please Select>"; ws.Cell(r, 6).Value = imp; ws.Cell(r, 7).Value = "<Please Select>";
    }

    /// <summary>Layout B: item text in column A under a sheet title, tracking columns, bold rows as sections.</summary>
    public static string TemplateList(string dir)
    {
        var path = Path.Combine(dir, "template-list.xlsx");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Storm");
        ws.Cell(1, 1).Value = "Template Checklist\nGravity Network - Storm";
        ws.Range(1, 1, 2, 1).Merge();
        string[] h = ["Assignee", "Start Date", "End Date", "Status", "Notes"];
        for (int i = 0; i < h.Length; i++) { ws.Cell(1, i + 2).Value = h[i]; ws.Range(1, i + 2, 2, i + 2).Merge(); }
        ws.Cell(3, 1).Value = "General"; ws.Cell(3, 1).Style.Font.Bold = true;
        ws.Cell(4, 1).Value = "Units set up in Metric";
        ws.Cell(5, 1).Value = "\tModel Coordinate System";
        ws.Cell(6, 1).Value = "Annotation (3D)"; ws.Cell(6, 1).Style.Font.Bold = true;
        ws.Cell(7, 1).Value = "Pipe Styles"; ws.Cell(7, 5).Value = "Completed";
        var dd = wb.AddWorksheet("Dropdown");
        dd.Cell(1, 1).Value = "Completed"; dd.Cell(2, 1).Value = "Pending";
        wb.SaveAs(path);
        return path;
    }
}
