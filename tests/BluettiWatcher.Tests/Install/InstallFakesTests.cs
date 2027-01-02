using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The fakes of the install seams answer as the contracts of their interfaces say.</summary>
public sealed class InstallFakesTests
{
    [Fact]
    public void Tasks_RegisteredDisabledEnabledStarted_ReadBackInThatState()
    {
        var tasks = new FakeScheduledTasks();
        tasks.Register("t", "<Task><Triggers><TimeTrigger><Enabled>true</Enabled></TimeTrigger></Triggers><Settings><Enabled>false</Enabled></Settings></Task>", "D:");
        Assert.Equal(ScheduledTaskState.Disabled, tasks.Read("T")?.State);
        tasks.SetEnabled("t", true);
        tasks.Start("t");
        Assert.Equal(ScheduledTaskState.Running, tasks.Read("t")?.State);
        Assert.Equal(2, Assert.Throws<Win32Exception>(() => tasks.Start("other")).NativeErrorCode);
        Assert.Equal(["register t", "enable t", "start t"], tasks.Calls);
    }

    [Fact]
    public void Processes_Killed_OnlyThoseOfTheFolderThatCanEnd()
    {
        var processes = new FakeFolderProcesses { Running = { new(1, @"C:\a\bin\x.exe"), new(2, @"C:\a\bin\y.exe"), new(3, @"C:\a\bin.old\x.exe") }, Immortal = { 2 } };
        processes.Kill(@"C:\a\bin");
        Assert.Equal([2, 3], processes.Running.Select(p => p.Id));
    }

    [Fact]
    public void PortsAndShortcuts_NothingThere_Null()
    {
        Assert.Null(new FakePortOwner().Find(1));
        Assert.Null(new FakeShortcuts().Read(@"C:\none.lnk"));
    }
}
