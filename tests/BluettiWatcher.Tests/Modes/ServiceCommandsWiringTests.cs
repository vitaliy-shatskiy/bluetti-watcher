using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BluettiWatcher.Modes;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Tests.Modes;

/// <summary>
/// The service exe as Program.cs composes it, on the test's own port, data, flag and stand-in tools (POWER_MODE_TEST=1 keeps
/// it from the real ones); its modes have no actions, so it writes nothing on the machine. What a power-mode command finds
/// beside the flag, and the direct eco the service takes over at its start and in its loop.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ServiceCommandsWiringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    /// <summary>No GPU stand-in: the eco owes a plan only, so the service never asks the machine's admin broker.</summary>
    private static ManualEcoWorld NewWorld()
    {
        var w = new ManualEcoWorld(start: DateTimeOffset.UtcNow);
        w.Env.Remove("POWER_MODE_NVIDIASMI");
        return w;
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static Process StartService(ManualEcoWorld w, int port, string engine = ModesConfig.V2)
    {
        var none = BuiltInModes.Defaults(180, 180);
        new ModesStore(w.Config.DataDir).Save(none with { Modes = [.. none.Modes.Select(m => m with { Actions = [] })] });
        string config = Path.Combine(w.Config.DataDir, "config.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new
        {
            cloudEnabled = false,
            tray = false,
            pollSec = 1,
            modes = new { engine },
            powerMode = new { flagPath = w.Config.FlagFile, mutex = w.Config.PowerMode.Mutex, taskPrefix = w.Config.PowerMode.TaskPrefix },
        }));
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BluettiWatcher.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "--config", config, "--data-dir", w.Config.DataDir, "--port", port.ToString(CultureInfo.InvariantCulture) },
        };
        foreach (var (k, v) in w.Env) psi.Environment[k] = v;
        return Process.Start(psi) ?? throw new InvalidOperationException("the exe did not start");
    }

    private static void Stop(Process p)
    {
        if (!p.HasExited) p.Kill(entireProcessTree: true);
        p.WaitForExit();
        p.Dispose();
    }

    /// <summary>Waits for <paramref name="done"/>; false = the process ended or the bound passed first (the caller asserts it).</summary>
    private static async Task<bool> UntilAsync(Func<bool> done, Process p)
    {
        var waited = Stopwatch.StartNew();
        while (!done())
        {
            if (p.HasExited || waited.Elapsed > Bound) return done();
            await Task.Delay(100, Ct);
        }
        return true;
    }

    private static string ServiceFile(ManualEcoWorld w) => Path.Combine(Path.GetDirectoryName(w.Config.FlagFile) ?? "", PowerModeSwitch.ServiceFileName);

    private static string LogText(ManualEcoWorld w)
    {
        try
        {
            using var s = new FileStream(Path.Combine(w.Config.DataDir, "service.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        catch (FileNotFoundException) { return ""; }
    }

    private static bool TakenOver(ManualEcoWorld w) => LogText(w).Contains("is taken over", StringComparison.Ordinal);

    [Fact]
    public async Task Start_ModesEngineOn_CommandsGoThroughIt()
    {
        using var w = NewWorld();
        int port = FreePort();
        var p = StartService(w, port);
        try
        {
            Assert.True(await UntilAsync(() => File.Exists(ServiceFile(w)), p), $"no {PowerModeSwitch.ServiceFileName}; log: {LogText(w)}");

            var (code, output) = w.Switch("eco", "-For", "30");

            Assert.True(code == 0, output);
            Assert.Contains("(by the service)", output, StringComparison.Ordinal);
            Assert.Equal(("station", false), (w.Flag.By, w.EndTask));
        }
        finally { Stop(p); }
    }

    [Fact]
    public async Task Start_LegacyEngine_WithdrawsAStalePort()
    {
        using var w = NewWorld();
        Directory.CreateDirectory(Path.GetDirectoryName(ServiceFile(w)) ?? "");
        await File.WriteAllTextAsync(ServiceFile(w), "{ \"port\": 1 }\n", Ct);
        var p = StartService(w, FreePort(), ModesConfig.Legacy);
        try
        {
            Assert.True(await UntilAsync(() => !File.Exists(ServiceFile(w)), p), $"a stale port is left for the commands; log: {LogText(w)}");
        }
        finally { Stop(p); }
    }

    /// <summary>The port is taken: the service ends there, so nothing but its start took the eco over.</summary>
    [Fact]
    public async Task Start_DirectEcoTypedWhileDown_TakenOverBeforeThePollLoop()
    {
        using var w = NewWorld();
        w.DirectEco();
        using var taken = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        taken.Start();
        var p = StartService(w, ((IPEndPoint)taken.LocalEndpoint).Port);
        try
        {
            Assert.True(await UntilAsync(() => p.HasExited, p), $"did not stop at the taken port; log: {LogText(w)}");
            Assert.True(TakenOver(w), LogText(w));
            Assert.Equal(("station", false), (w.Flag.By, w.Flag.Owes));
        }
        finally { Stop(p); }
    }

    /// <summary>A service with no station to poll: its loop alone meets an eco typed past it (an older command line).</summary>
    [Fact]
    public async Task Loop_DirectEcoTypedPastTheService_TakenOver()
    {
        using var w = NewWorld();
        var p = StartService(w, FreePort());
        try
        {
            Assert.True(await UntilAsync(() => LogText(w).Contains("Bluetti Watcher started", StringComparison.Ordinal), p), $"not started; log: {LogText(w)}");
            File.Delete(ServiceFile(w));
            w.DirectEco();

            Assert.True(await UntilAsync(() => TakenOver(w), p), $"not taken over; log: {LogText(w)}");
        }
        finally { Stop(p); }
    }
}
