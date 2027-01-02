using System.Diagnostics;
using System.Text.Json;
using BluettiWatcher.Io;

namespace BluettiWatcher.Tests;

/// <summary>A task restart starts the new instance while the old one still holds the port's lock.</summary>
public sealed class InstanceLockTests : IDisposable
{
    // The lock's name comes from it; only RunWatcher binds it (so the watcher stops at the port).
    // OS-assigned: a random port can fall in a range Windows reserves (Hyper-V, WinNAT), where Bind is refused.
    private readonly int _port = FreePort();

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
    }
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public InstanceLockTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Another thread holds the lock (a mutex belongs to its thread) for <paramref name="hold"/>, then lets go or dies holding it.</summary>
    private Thread Hold(TimeSpan hold, bool release = true)
    {
        using var held = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            var m = new Mutex(false, InstanceLock.Name(_port), out _);
            m.WaitOne();
            held.Set();
            Thread.Sleep(hold);
            if (release) m.ReleaseMutex();
            m.Dispose();
        }) { IsBackground = true };
        t.Start();
        held.Wait();
        return t;
    }

    [Fact]
    public void Lock_name_is_the_one_the_running_watcher_takes()
    {
        Assert.Equal($"Local\\BluettiWatcher-{_port}", InstanceLock.Name(_port));
    }

    [Fact]
    public void Free_lock_is_taken_at_once()
    {
        using var m = InstanceLock.Take(_port, TimeSpan.FromSeconds(5), _log.Add);
        Assert.NotNull(m);
        Assert.Empty(_log);
    }

    [Fact]
    public void Lock_released_within_the_window_is_taken()
    {
        var holder = Hold(TimeSpan.FromMilliseconds(500));
        var sw = Stopwatch.StartNew();
        using var m = InstanceLock.Take(_port, TimeSpan.FromSeconds(10), _log.Add);
        Assert.NotNull(m);
        Assert.InRange(sw.Elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(9));
        Assert.Contains(_log, l => l.StartsWith("another instance holds this port's lock - waiting up to 10 s", StringComparison.Ordinal));
        Assert.Contains("the port's lock was released - starting", _log);
        holder.Join();
    }

    [Fact]
    public void Lock_abandoned_by_a_killed_holder_is_taken()
    {
        var holder = Hold(TimeSpan.FromMilliseconds(300), release: false);
        using var m = InstanceLock.Take(_port, TimeSpan.FromSeconds(10), _log.Add);
        Assert.NotNull(m);
        holder.Join();
    }

    [Fact]
    public void Lock_held_past_the_window_gives_up()
    {
        var holder = Hold(TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();
        var m = InstanceLock.Take(_port, TimeSpan.FromMilliseconds(500), _log.Add);
        Assert.Null(m);
        Assert.InRange(sw.Elapsed, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(2.5));
        holder.Join();
    }

    /// <summary>
    /// Runs the watcher exe with the lock waiting <paramref name="lockWaitSec"/>, no station address (nothing is polled,
    /// no Bluetooth call) and its port taken by this test: past the lock it stops at the port.
    /// </summary>
    private (int Exit, string Log) RunWatcher(int lockWaitSec)
    {
        string config = Path.Combine(_dir, "config.json");
        // Its own flag: a manual eco in the PC's would be taken over.
        string flag = JsonSerializer.Serialize(Path.Combine(_dir, "flag", "power-mode.json"));
        File.WriteAllText(config, $$"""{"port": {{_port}}, "lockWaitSec": {{lockWaitSec}}, "cloudEnabled": false, "powerMode": {"flagPath": {{flag}}, "mutex": "Local\\BwLockTest{{_port}}", "taskPrefix": "BwLockTest{{_port}}" } }""");
        using var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, _port) { ExclusiveAddressUse = true };
        taken.Start();
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BluettiWatcher.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "--config", config, "--data-dir", _dir, "--port", _port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        };
        // No real tool is started: the switch sees a stand-in that fails.
        string noTool = Path.Combine(_dir, "no-tool.cmd");
        File.WriteAllText(noTool, "@exit /b 1");
        psi.Environment["POWER_MODE_TEST"] = "1";
        psi.Environment["POWER_MODE_SCHTASKS"] = noTool;
        psi.Environment["POWER_MODE_POWERCFG"] = noTool;
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { p.Kill(); Assert.Fail("the watcher did not exit"); }
        return (p.ExitCode, File.ReadAllText(Path.Combine(_dir, "service.log")));
    }

    [WindowsFact]
    public void Watcher_held_past_the_window_exits_non_zero()
    {
        var holder = Hold(TimeSpan.FromSeconds(4));
        var (exit, log) = RunWatcher(lockWaitSec: 1);
        Assert.Equal(2, exit);
        Assert.Contains("another instance holds this port's lock - waiting up to 1 s", log, StringComparison.Ordinal);
        Assert.Contains("DID NOT RUN - another instance still holds this port's lock after 1 s", log, StringComparison.Ordinal);
        holder.Join();
    }

    [WindowsFact]
    public void Watcher_waits_for_the_old_instance_and_goes_on()
    {
        var holder = Hold(TimeSpan.FromSeconds(1));
        var (_, log) = RunWatcher(lockWaitSec: 20);
        Assert.Contains("the port's lock was released - starting", log, StringComparison.Ordinal);
        Assert.DoesNotContain("still holds this port's lock", log, StringComparison.Ordinal);
        // Past the lock it stops at the port this test holds.
        Assert.Contains($"DID NOT RUN - 127.0.0.1:{_port} is taken", log, StringComparison.Ordinal);
        holder.Join();
    }

    [WindowsFact]
    public void Watcher_with_a_negative_wait_gives_up_at_once()
    {
        var holder = Hold(TimeSpan.FromSeconds(3));
        var (exit, log) = RunWatcher(lockWaitSec: -5);
        Assert.Equal(2, exit);
        Assert.Contains("DID NOT RUN - another instance still holds this port's lock after 0 s", log, StringComparison.Ordinal);
        holder.Join();
    }
}
