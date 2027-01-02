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
    public void CheckName_NotAPlainTaskName_Refused(string name)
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
    public void IsUnder_ExePath_BelowTheFolderOnly(string exe, string folder, bool under) =>
        Assert.Equal(under, WindowsFolderProcesses.IsUnder(exe, folder));

    [Theory]
    [InlineData(unchecked((int)0x80070002), 2)]
    [InlineData(unchecked((int)0x80070005), 5)]
    [InlineData(unchecked((int)0x80041326), unchecked((int)0x80041326))]   // SCHED_E_TASK_DISABLED: no Windows error inside
    public void ErrorCode_Hresult_WindowsErrorTakenOut(int hresult, int code) =>
        Assert.Equal(code, ComCalls.ErrorCode(hresult));
}
