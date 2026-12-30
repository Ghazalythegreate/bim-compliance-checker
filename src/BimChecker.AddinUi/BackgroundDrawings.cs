using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// Reads the drawings of a run: first the background reader program, several files at once; a file it cannot read is
    /// read here (a PDF) or by the product (a DWG). The programs start when the first drawing is asked for, so the memory
    /// is left to the models before that.
    /// </summary>
    public sealed class BackgroundDrawings : IDisposable
    {
        public static string Program => Path.Combine(AddinSettings.Folder, "Reader", "BimChecker.Reader.exe");

        private readonly Func<IEnumerable<string>> _paths;
        private readonly ProjectProfile _profile;
        private readonly Func<string, DrawingFile> _readDwg;
        private BackgroundReader? _reader;
        private bool _tried;

        /// <param name="paths">Every DWG and PDF of the run still to be read, in the order they will be asked for.</param>
        public BackgroundDrawings(Func<IEnumerable<string>> paths, ProjectProfile profile, Func<string, DrawingFile> readDwg)
        {
            _paths = paths;
            _profile = profile;
            _readDwg = readDwg;
        }

        /// <param name="tell">Progress; throws <see cref="OperationCanceledException"/> when the person pressed Stop.</param>
        public DrawingFile Read(string path, Action<string> tell)
        {
            bool pdf = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            var other = pdf ? "the PDF is read inside the program" : "Civil 3D reads this DWG, which can take some minutes";
            try
            {
                if (!_tried)
                {
                    _tried = true;
                    _reader = new BackgroundReader(Program, _paths().ToList(), _profile.ToJson(), AddinSettings.Log);
                }
                if (_reader?.Read(path, tell, out var problem) is { } read)
                {
                    if (pdf) Geometry(read, path);
                    return read;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AddinSettings.Log("Background reader, " + Path.GetFileName(path) + ": " + ex); }
            tell("Not read in the background: " + other + "...");
            return FolderReviewPickWindow.ReadDrawing(path, _profile, _readDwg);
        }

        // In its own method, so a problem loading the PDF library does not lose what was read.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Geometry(DrawingFile file, string path) => file.ReadGeometry = () => BimChecker.Pdf.PdfSheetReader.Read(path);

        public void Dispose() => _reader?.Dispose();
    }
}
