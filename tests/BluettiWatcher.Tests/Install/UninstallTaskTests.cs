using BluettiWatcher.Install;

namespace BluettiWatcher.Tests.Install;

/// <summary>Which registered tasks are the installation's own, and the port of the logon task.</summary>
public sealed class UninstallTaskTests
{
    private const string Data = @"C:\u\bluetti-watcher";

    [Theory]
    [InlineData(@"C:\u\bluetti-watcher\bin\BluettiWatcherService.exe", "--port 18999", true, true)]
    [InlineData(@"""c:\U\bluetti-watcher\bin\x.exe""", "", true, true)]
    [InlineData(@"C:\Windows\System32\conhost.exe", @"--headless pwsh -File ""C:\u\bluetti-watcher\update\run.ps1""", false, true)]
    [InlineData(@"C:\u\bluetti-watcher-copy\x.exe", @"C:\u\bluetti-watcher.zip", false, false)]
    [InlineData(@"C:\u\bluetti-watcher\..\other\x.exe", "", false, false)]
    [InlineData("BluettiWatcher.exe", "", false, false)]
    public void A_task_is_ours_by_what_it_runs(string command, string arguments, bool runsFrom, bool runsFileOf)
    {
        var task = UninstallTask.Parse(UninstallTestWorld.TaskOf(command, arguments).Xml);
        Assert.Equal((runsFrom, runsFileOf), (task.RunsFrom(Data), task.RunsFileOf(Data)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<Task><Actions><ComHandler/></Actions></Task>")]
    public void A_task_without_a_program_is_not_ours(string xml) => Assert.False(UninstallTask.Parse(xml).RunsFileOf(Data));

    [Theory]
    [InlineData("--port 18999", 18999)]
    [InlineData("--no-tray --port  1 --dry-run", 1)]
    [InlineData("", null)]
    [InlineData("--port 0", null)]
    [InlineData("--port 65536", null)]
    [InlineData("--port x", null)]
    [InlineData("--import 5", null)]
    public void The_port_is_read_from_the_command_line(string arguments, int? port) => Assert.Equal(port, new UninstallTask("x", arguments).Port);
}
