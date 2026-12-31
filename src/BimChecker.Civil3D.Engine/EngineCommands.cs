using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using BimChecker.AddinUi;
using BimChecker.Core;
using BimChecker.Core.Engine;
using CoreApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(BimChecker.Civil3D.EnginePlugin))]
[assembly: CommandClass(typeof(BimChecker.Civil3D.EngineCommands))]

namespace BimChecker.Civil3D
{
    /// <summary>
    /// The engine: loaded by the app into Civil 3D's Core Console, which has no window. Nothing here may use AcMgd.dll,
    /// a window, or a question to the person. See BimChecker.Core.Engine.ModelEngine for the other side.
    /// </summary>
    public sealed class EnginePlugin : IExtensionApplication
    {
        public void Initialize()
        {
            var here = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
            // Civil 3D keeps its .NET parts in subfolders the console does not always search.
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try
                {
                    var name = new AssemblyName(e.Name).Name;
                    if (name is null || !name.StartsWith("Aec", StringComparison.OrdinalIgnoreCase)) return null;
                    string root;
                    using (var p = Process.GetCurrentProcess()) root = Path.GetDirectoryName(p.MainModule?.FileName ?? "") ?? "";
                    foreach (var folder in new[] { root, Path.Combine(root, "C3D"), Path.Combine(root, "ACA") })
                    {
                        var file = Path.Combine(folder, name + ".dll");
                        if (File.Exists(file)) return Assembly.LoadFrom(file);
                    }
                }
                catch (System.Exception) { }
                return null;
            };
            try { Ours(here); } catch (System.Exception) { }
        }

        // In its own method: the DLLs beside this one are only looked for when it runs.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Ours(string here) => DependencyResolver.Register(here);

        public void Terminate() { }
    }

    public sealed class EngineCommands
    {
        /// <summary>Not a command to type: the app's script starts it. The job is named by an environment variable of the console.</summary>
        [CommandMethod("BIMCHECKENGINE")]
        public void Run()
        {
            var jobFile = Environment.GetEnvironmentVariable(EngineJob.Variable);
            if (string.IsNullOrEmpty(jobFile) || !File.Exists(jobFile)) return;
            string? answerFile = null;
            try { Work(jobFile!, ref answerFile); }
            catch (System.Exception ex)
            {
                // Also a DLL of ours or of Civil 3D that could not be loaded ends here, with its name.
                try { if (answerFile is not null) Write(answerFile, "{\"version\":\"" + Version() + "\",\"error\":" + System.Text.Json.JsonSerializer.Serialize("The engine stopped: " + ex.Message) + "}"); }
                catch (System.Exception) { }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Version() => ToolVersion.Number;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Work(string jobFile, ref string? answerFile)
        {
            var job = EngineJob.FromJson(File.ReadAllText(jobFile));
            answerFile = job.Answer;
            void Tell(string text) { try { File.WriteAllText(job.Progress, text); } catch (System.Exception) { } }
            Tell("starting");
            var answer = new EngineAnswer { Version = ToolVersion.Number };
            var clock = Stopwatch.StartNew();
            // A console that closed during a step the last time: that step is remembered and left out on that file.
            try { StepTrace.Unfinished(); } catch (System.Exception) { }
            try
            {
                var doc = CoreApp.DocumentManager.MdiActiveDocument ?? throw new InvalidOperationException("the console has no drawing open");
                var host = new Civil3DModelHost(doc);
                answer.Product = host.ProductName;
                switch (job.Kind)
                {
                    case EngineJob.Probe:
                        // Throws when the console was started without Civil 3D's objects.
                        Probe(doc);
                        break;
                    case EngineJob.Drawing:
                        answer.Drawing = Civil3DDrawings.Read(job.Path);
                        break;
                    default:
                        host.ListObjects = true;
                        var model = host.ReadModel(job.Parameters, job.Tolerances, Tell);
                        Tell("writing what was read");
                        answer.Model = model;
                        answer.Reference = model.Reference?.ToJson();
                        break;
                }
            }
            catch (System.Exception ex)
            {
                AddinSettings.Log("Engine, " + job.Kind + " " + Path.GetFileName(job.Path) + ": " + ex);
                answer.Error = (job.Kind == EngineJob.Probe ? "Civil 3D's objects are not available in the console: " : "Civil 3D could not read it: ") + ex.Message;
            }
            answer.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
            answer.Save(job.Answer);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Probe(Autodesk.AutoCAD.ApplicationServices.Document doc)
        {
            var civil = CivilDocument.GetCivilDocument(doc.Database);
            _ = civil.GetAlignmentIds().Count;
        }

        /// <summary>Complete before it gets its name: the app never sees half an answer.</summary>
        private static void Write(string path, string json)
        {
            File.WriteAllText(path + ".tmp", json);
            if (File.Exists(path)) File.Delete(path);
            File.Move(path + ".tmp", path);
        }
    }
}
