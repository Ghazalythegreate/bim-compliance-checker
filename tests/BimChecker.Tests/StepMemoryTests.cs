using BimChecker.Core;
using BimChecker.Core.Drawings;

namespace BimChecker.Tests;

public class StepMemoryTests
{
    private static string Folder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bimcheck-steps-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void A_step_that_closed_the_program_is_left_out_on_that_file_only()
    {
        var folder = Folder();
        var memory = new StepMemory(folder);
        Assert.Null(memory.When("P2426-1B1-EUT-DD-44001.dwg", "asking which layers can be purged"));
        memory.Remember(Path.Combine(folder, "P2426-1B1-EUT-DD-44001.dwg"), "asking which layers can be purged", new DateTime(2026, 12, 29, 9, 12, 0));
        // Kept on disk: a new start of the program still knows it.
        memory = new StepMemory(folder);
        Assert.Equal(new DateTime(2026, 12, 29, 9, 12, 0), memory.When("p2426-1b1-eut-dd-44001.DWG", "asking which layers can be purged"));
        Assert.Null(memory.When("P2426-1B1-EUT-DD-44001.dwg", "reading pipe networks"));
        Assert.Null(memory.When("P2426-1B1-EUT-DD-44051.dwg", "asking which layers can be purged"));
        Assert.True(memory.Knows("P2426-1B1-EUT-DD-44001.dwg"));
        Assert.False(memory.Knows("P2426-1B1-EUT-DD-44051.dwg"));
        // Said once, however often it happens.
        memory.Remember("P2426-1B1-EUT-DD-44001.dwg", "asking which layers can be purged", DateTime.Now);
        Assert.Single(memory.All());
    }

    [Fact]
    public void Forget_tries_everything_again()
    {
        var memory = new StepMemory(Folder());
        memory.Remember("a.dwg", "reading pipe networks", DateTime.Now);
        memory.Forget();
        Assert.Empty(memory.All());
        Assert.Null(memory.When("a.dwg", "reading pipe networks"));
    }

    [Theory]
    [InlineData("asking which layers can be purged", true)]
    [InlineData("reading the layers of the Civil 3D styles", true)]
    [InlineData("reading pipe networks", true)]
    [InlineData("finding what holds the empty layers", true)]
    [InlineData("counting the objects on each layer", true)]
    [InlineData("opening P2426-1B1-EUT-DD-44001.dwg", true)]
    [InlineData("closing P2426-1B1-EUT-DD-44001.dwg without saving", false)]
    [InlineData("checking what was read", false)]
    [InlineData("making picture 3 of 12 (object 5A1)", false)]
    public void Only_steps_that_can_be_left_out_are_remembered(string step, bool can) => Assert.Equal(can, StepMemory.CanLeaveOut(step));

    [Fact]
    public void The_note_says_what_was_left_out_why_and_how_to_try_again()
    {
        Assert.Equal("Left out on this file: asking which layers can be purged. Civil 3D closed by itself during this step on 29 Dec 2026, so the checker did not try it again on this file. " +
            "Everything else was checked. To try it again, press \"Try left-out steps again\" in the BIM Check window.",
            StepMemory.Note("asking which layers can be purged", new DateTime(2026, 12, 29), "Civil 3D"));
    }

    [Fact]
    public void A_cloud_file_that_is_online_only_is_recognised_and_gets_its_own_advice()
    {
        Assert.False(DwgOpenAdvice.IsCloudOnly(FileAttributes.Archive));
        Assert.True(DwgOpenAdvice.IsCloudOnly(FileAttributes.Archive | FileAttributes.Offline));
        Assert.True(DwgOpenAdvice.IsCloudOnly((FileAttributes)0x400000 | FileAttributes.Archive));
        Assert.True(DwgOpenAdvice.IsCloudOnly((FileAttributes)0x40000));
        var text = DwgOpenAdvice.Message(true, "eFilerError", false);
        Assert.StartsWith("The DWG could not be opened: it is not downloaded to this PC", text);
        Assert.Contains("Always keep on this device", text);
    }
}
