using System.Diagnostics;
using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;
using BimChecker.Dwg;
using BimChecker.Pdf;

// One argument: the request file the add-in wrote. The answer goes to the file named in it. Nothing else is written.
if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine($"{ToolVersion.Name}: background reader. It is started by the checker, not by hand.");
    return 2;
}
var request = ReaderRequest.FromJson(File.ReadAllText(args[0]));
var answer = new ReaderAnswer { Version = ToolVersion.Number };
try
{
    if (request.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
    {
        var clock = Stopwatch.StartNew();
        answer.File = PdfDrawingReader.Read(request.Path, ProjectProfile.Load(request.Profile!));
        answer.Error = answer.File.Error;
        answer.Steps.Add(new ReaderStep { Name = "title block", Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1) });
    }
    else answer.File = DwgDrawingReader.Read(request.Path, answer);
}
catch (Exception ex)
{
    answer.File = null;
    answer.Error = ex.GetType().Name + ": " + ex.Message;
}
using (var me = Process.GetCurrentProcess()) answer.MemoryMb = me.PeakWorkingSet64 >> 20;
// Complete before it gets its name: the add-in never sees half an answer.
File.WriteAllText(request.Answer + ".tmp", answer.ToJson());
File.Move(request.Answer + ".tmp", request.Answer, true);
return 0;
