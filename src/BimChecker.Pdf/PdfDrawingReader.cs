using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace BimChecker.Pdf;

/// <summary>Reads a drawing PDF: one sheet per page, with its title block and plot stamp. Read-only, on this computer.</summary>
public static class PdfDrawingReader
{
    public static DrawingFile Read(string path, ProjectProfile profile)
    {
        var file = new DrawingFile { Path = path, IsPdf = true, ReadGeometry = () => PdfSheetReader.Read(path) };
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = PdfDocument.Open(stream);
            for (int n = 1; n <= doc.NumberOfPages; n++)
            {
                var name = doc.NumberOfPages == 1 ? "sheet" : "page " + n;
                try
                {
                    var text = Text(doc.GetPage(n));
                    var block = PdfTitleBlock.Read(text, profile, name, out var note);
                    file.Sheets.Add(new DrawingSheet { Name = name, TitleBlock = block, Note = note, StampPaths = PdfTitleBlock.StampPaths(text) });
                }
                catch (Exception ex) { file.Sheets.Add(new DrawingSheet { Name = name, Note = "This PDF page could not be read: " + ex.Message }); }
            }
        }
        catch (Exception ex) { file.Error = "The PDF could not be opened: " + ex.Message; }
        return file;
    }

    /// <summary>Every letter on the page, plus the texts AutoCAD adds as comments for SHX fonts (which are drawn as lines).</summary>
    private static List<PdfText> Text(Page page)
    {
        double w = page.Width, h = page.Height;
        var list = new List<PdfText>();
        // Letters that follow each other without a gap were written as one text. The text's start is exact; the widths of
        // its letters are not (AutoCAD squeezes fonts), so a long value must not spill into the next box letter by letter.
        var run = new System.Text.StringBuilder();
        double x0 = 0, x1 = 0, y = 0;
        void End() { if (run.Length > 0) list.Add(new PdfText(run.ToString(), x0, x1, y)); run.Clear(); }
        foreach (var l in page.Letters)
        {
            double lx = l.StartBaseLine.X / w, ly = 1 - l.StartBaseLine.Y / h;
            if (run.Length > 0 && (Math.Abs(lx - x1) > 0.0001 || Math.Abs(ly - y) > 0.0001)) End();
            if (run.Length == 0) { x0 = lx; y = ly; }
            run.Append(l.Value);
            x1 = l.EndBaseLine.X / w;
        }
        End();
        try
        {
            foreach (var a in page.ExperimentalAccess.GetAnnotations())
                if (!string.IsNullOrWhiteSpace(a.Content) && (a.Name ?? "").IndexOf("SHX", StringComparison.OrdinalIgnoreCase) >= 0
                    || HasShxTitle(a) && !string.IsNullOrWhiteSpace(a.Content))
                    list.Add(new PdfText(a.Content!, a.Rectangle.Left / w, a.Rectangle.Right / w, 1 - a.Rectangle.Bottom / h));
        }
        catch (Exception) { /* damaged comments: the page text is still there */ }
        return list;
    }

    private static bool HasShxTitle(UglyToad.PdfPig.Annotations.Annotation a) =>
        a.AnnotationDictionary.TryGet(UglyToad.PdfPig.Tokens.NameToken.Create("T"), out var t) && t.ToString()!.IndexOf("SHX", StringComparison.OrdinalIgnoreCase) >= 0;
}
