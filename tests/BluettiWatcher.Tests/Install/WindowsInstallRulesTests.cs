using BluettiWatcher.Install.Windows;
using BluettiWatcher.Install.Windows.Com;

namespace BluettiWatcher.Tests.Install;

/// <summary>The rules of the Windows operations that need no Windows call.</summary>
public sealed class WindowsInstallRulesTests
{
    // an empty name would register a task under a name of the scheduler's own, a separator would reach another folder
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(@"\")]
    [InlineData(@"BluettiWatcherTest\Task")]
    [InlineData("BluettiWatcherTest/Task")]
    public void A_name_that_is_not_a_plain_task_name_is_refused(string name)
    {
        var tasks = new WindowsScheduledTasks();
        Assert.ThrowsAny<ArgumentException>(() => tasks.Delete(name));
        Assert.ThrowsAny<ArgumentException>(() => tasks.Register(name, "<Task/>", "D:"));
    }

    [Theory]
    [InlineData(@"C:\app\bin\BluettiWatcher.exe", @"C:\app\bin", true)]
    [InlineData(@"C:\app\bin\BluettiWatcher.exe", @"C:\app\bin\", true)]
    [InlineData(@"c:\APP\Bin\sub\x.exe", @"C:\app\bin", true)]
    [InlineData(@"C:\app\bin.old\BluettiWatcher.exe", @"C:\app\bin", false)]
    [InlineData(@"C:\app\other.exe", @"C:\app\bin", false)]
    public void A_process_runs_from_a_folder_when_its_exe_lies_below_it(string exe, string folder, bool under) =>
        Assert.Equal(under, WindowsFolderProcesses.IsUnder(exe, folder));

    [Theory]
    [InlineData(unchecked((int)0x80070002), 2)]
    [InlineData(unchecked((int)0x80070005), 5)]
    [InlineData(unchecked((int)0x80041326), unchecked((int)0x80041326))]   // SCHED_E_TASK_DISABLED: no Windows error inside
    public void A_windows_error_is_taken_out_of_its_hresult(int hresult, int code) =>
        Assert.Equal(code, ComCalls.ErrorCode(hresult));
}
