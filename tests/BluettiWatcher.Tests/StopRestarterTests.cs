using BluettiWatcher.Io;

namespace BluettiWatcher.Tests;

/// <summary>A self-restart is a clean stop with its own exit code; the logon task starts the service again.</summary>
public class StopRestarterTests
{
    [Fact]
    public void Restart_StopsTheServiceAndMarksTheRestartExit()
    {
        int stops = 0;
        var restarter = new StopRestarter(() => stops++);
        Assert.False(restarter.Requested);
        Assert.Null(restarter.Restart());
        Assert.Equal(1, stops);
        Assert.True(restarter.Requested);
        Assert.NotEqual(0, StopRestarter.ExitCode);
    }
}
