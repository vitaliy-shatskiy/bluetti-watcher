using BluettiWatcher.Io;

namespace BluettiWatcher.Tests;

/// <summary>A relaunch that cannot start its new process never stops the running one.</summary>
public class RelaunchRestarterTests
{
    [Fact]
    public void Restart_LockWaitUnderFiveSeconds_RefusesAndKeepsRunning()
    {
        int stops = 0;
        string? why = new RelaunchRestarter(Environment.ProcessPath, [], 4, () => stops++).Restart();
        Assert.Contains("lockWaitSec is 4", why, StringComparison.Ordinal);
        Assert.Equal(0, stops);
    }

    [Fact]
    public void Restart_ExePathUnknown_RefusesAndKeepsRunning()
    {
        int stops = 0;
        Assert.Equal("the exe's path is unknown", new RelaunchRestarter(null, [], 30, () => stops++).Restart());
        Assert.Equal(0, stops);
    }

    [Fact]
    public void Restart_NewProcessDoesNotStart_KeepsRunningAndSaysWhy()
    {
        int stops = 0;
        string missing = Path.Combine(Path.GetTempPath(), $"bw-missing-{Guid.NewGuid():N}.exe");
        string? why = new RelaunchRestarter(missing, ["--port", "18940"], 30, () => stops++).Restart();
        Assert.StartsWith("the new process did not start (Win32Exception", why, StringComparison.Ordinal);
        Assert.Equal(0, stops);
    }
}
