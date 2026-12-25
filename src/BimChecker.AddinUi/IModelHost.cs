using System;
using System.Collections.Generic;
using BimChecker.Core.Engine;

namespace BimChecker.AddinUi
{
    /// <summary>What the window needs from Revit or Civil 3D. Each add-in implements it with its own API.</summary>
    public interface IModelHost
    {
        /// <summary>"Revit 2026", "Civil 3D 2025"...</summary>
        string ProductName { get; }

        /// <summary>"revit" or "civil3D" (picks the rules for this product).</summary>
        string Platform { get; }

        /// <summary>File name of the open model, shown in the title.</summary>
        string ModelName { get; }

        /// <summary>Full path of the open model, or empty when it was never saved.</summary>
        string ModelPath { get; }

        /// <summary>
        /// Reads the open model into a snapshot. Called on the product's main thread.
        /// <paramref name="parameterNames"/> are the parameters / properties the rules ask for; reading only these keeps it fast.
        /// <paramref name="tolerances"/> are the geometry tolerances (see GeometryTolerances), from the profile or the defaults.
        /// </summary>
        ModelSnapshot ReadModel(ICollection<string> parameterNames, IDictionary<string, double> tolerances, Action<string> progress);

        /// <summary>
        /// PNG pictures of the given elements, zoomed in with the element highlighted, for the report.
        /// Elements that cannot be pictured are left out. Must leave the model unchanged.
        /// </summary>
        IDictionary<string, byte[]> Snapshots(IList<string> elementIds, Action<string> progress);
    }

    /// <summary>
    /// A host that can collect the open model's geometry as a reference model ("Collect reference model", Civil 3D).
    /// Must leave the model unchanged. Called on the product's main thread.
    /// </summary>
    public interface IReferenceCollector
    {
        BimChecker.Core.Reference.ReferenceModel CollectReference(Action<string> progress);
    }

    /// <summary>A host that can read the model once for several checks (Civil 3D), and skip the geometry when no check needs it.</summary>
    public interface ISharedReader
    {
        /// <summary>False: the next read leaves out the geometry and connection checks.</summary>
        bool GeometryNeeded { get; set; }

        /// <summary>Set before running several checks and cleared after: the first read is kept and given to all of them.</summary>
        bool KeepRead { get; set; }
    }

    /// <summary>
    /// A host that can read DWG files from disk for the drawing check (Civil 3D), without opening them on screen.
    /// Must never save or change a file. Called on the product's main thread.
    /// </summary>
    public interface IDrawingReader
    {
        BimChecker.Core.Drawings.DrawingFile ReadDwg(string path);
    }

    /// <summary>The last check, kept while the product is open so reopening the window shows it again.</summary>
    public sealed class CheckSession
    {
        public CheckReport? Report { get; set; }
        public string? ModelPath { get; set; }
        public string? RulesPath { get; set; }
        public string? ProfilePath { get; set; }
        public string? RegisterPath { get; set; }
        /// <summary>The MIDP and project profile of the last check, for the ACC summary and the review comments.</summary>
        public BimChecker.Core.Registers.DocumentRegister? Register { get; set; }
        public BimChecker.Core.Profiles.ProjectProfile? Profile { get; set; }
    }
}
