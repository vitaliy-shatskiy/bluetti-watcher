using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

/// <summary>
/// The seam: what is on the disk when the power goes. Only a process that ends itself shows it, as no finally block runs. The
/// child is this test program with <see cref="StartupHook"/> in place of its Main.
/// </summary>
[Trait("Category", "Integration")]
public sealed class UpdateCutTests : IDisposable
{
    internal const string DataVariable = "BW_TEST_CUT_DATA", StepVariable = "BW_TEST_CUT_STEP", UptimeVariable = "BW_TEST_CUT_UPTIME";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-cut-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A run in a process of its own that is cut before step <paramref name="step"/>; true when it was.</summary>
    private static async Task<bool> CutAsync(string data, int step, int uptimeSec)
    {
        string tests = typeof(UpdateCutTests).Assembly.Location;
        var start = new ProcessStartInfo(Path.ChangeExtension(tests, ".exe")) { UseShellExecute = false, CreateNoWindow = true };
        start.Environment["DOTNET_STARTUP_HOOKS"] = tests;
        start.Environment[DataVariable] = data;
        start.Environment[StepVariable] = step.ToString(CultureInfo.InvariantCulture);
        start.Environment[UptimeVariable] = uptimeSec.ToString(CultureInfo.InvariantCulture);
        using var child = Process.Start(start)!;   // without the shell a start gives a process or throws
        try { await child.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(Bound, TestContext.Current.CancellationToken); }
        finally { if (!child.HasExited) child.Kill(); }
        Assert.Contains(child.ExitCode, new[] { -1, UpdateSupervisor.Done, UpdateSupervisor.NotYet });
        return child.ExitCode == -1;   // Process.Kill
    }

    [Fact]
    public async Task Run_CutBeforeEveryStep_OnceAndTwice_EndsWithAVersionThatPassed()
    {
        var whole = UpdateRunWorld.Create(Path.Combine(_dir, "whole"));
        Assert.Equal(UpdateSupervisor.Done, await whole.RunAsync());
        int steps = whole.Steps.Count;
        Assert.True(steps >= 12, string.Join(", ", whole.Steps));

        const int repairSteps = 6;
        var ends = new ConcurrentBag<string>();
        int second = 0;
        var cases = Enumerable.Range(1, steps).SelectMany(n => new[] { (First: n, Second: 0), (First: n, Second: n % repairSteps + 1) });
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken }, async (cut, _) =>
        {
            string name = $"{cut.First}-{cut.Second}", data = Path.Combine(_dir, name);
            UpdateRunWorld.Create(data);
            Assert.True(await CutAsync(data, cut.First, uptimeSec: 86400), $"{name}: not cut");
            if (cut.Second > 0 && await CutAsync(data, cut.Second, uptimeSec: 0)) Interlocked.Increment(ref second);
            var after = new UpdateRunWorld(data) { Uptime = TimeSpan.Zero };
            // A run after the last step finds nothing left to do, and the task is gone with it.
            Assert.Equal(UpdateSupervisor.Done, await after.RunAsync());
            string state = $"{name} before '{whole.Steps[cut.First - 1]}': {after.Exe} {after.Result} {after.Log}";
            Assert.True(after.IsOver, state);
            string end = $"{after.Exe} {after.Result}";
            Assert.True(end is """1 {"outcome":"unchanged","from":"2.2.0","to":"2.2.1","reason":"interrupted","warning":null}"""
                or """1 {"outcome":"repaired","from":"2.2.0","to":"2.2.1","reason":"interrupted","warning":null}"""
                or """2 {"outcome":"updated","from":"2.2.0","to":"2.2.1","reason":null,"warning":null}""", state);
            ends.Add(end);
        });
        Assert.Equal(3, ends.Distinct(StringComparer.Ordinal).Count());
        Assert.True(second >= steps / 2, $"the second cut hit {second} times of {steps}");
    }
}
