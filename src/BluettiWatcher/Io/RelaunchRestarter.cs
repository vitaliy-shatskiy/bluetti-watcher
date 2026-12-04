using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace BluettiWatcher.Io;

/// <summary>
/// Starts a fresh process of this exe with the same arguments, then stops this one; the new one takes the port's lock once
/// this one has let go (<see cref="InstanceLock"/>). A start that fails stops nothing.
/// </summary>
internal sealed class RelaunchRestarter(string? exePath, IReadOnlyList<string> args, int lockWaitSec, Action stop) : IServiceRestarter
{
    /// <summary>The shortest lockWaitSec a relaunch runs under: the new process must outwait this one's exit.</summary>
    public const int MinLockWaitSec = 5;

    public string? Restart()
    {
        if (lockWaitSec < MinLockWaitSec)
            return string.Create(CultureInfo.InvariantCulture, $"lockWaitSec is {lockWaitSec}: a new process could not wait for this one to exit (at least {MinLockWaitSec} s)");
        if (exePath is null) return "the exe's path is unknown";
        var start = new ProcessStartInfo(exePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.CurrentDirectory };
        foreach (var a in args) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start);
            if (p is null) return "Windows started no process";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return $"the new process did not start ({e.GetType().Name}: {e.Message})";
        }
        // Only once the new process runs: a start that failed leaves this one serving.
        stop();
        return null;
    }
}
