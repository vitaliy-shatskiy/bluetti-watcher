using System.Diagnostics;
using System.Text;

namespace BluettiWatcher.Update;

/// <summary>
/// The installer as a windowless child. Unlike <see cref="Io.ProcessRunner"/> it hands over each line as it comes, so a power
/// loss leaves the log up to that moment, keeps none of them, and does not wait for a process the installer left behind with
/// its output open.
/// </summary>
internal static class InstallerProcess
{
    /// <summary>How long the last lines are waited for once the installer has ended.</summary>
    private static readonly TimeSpan LastLines = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan KillLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The exit code; null when it did not end within <paramref name="limit"/> and was ended with every process it started.
    /// <paramref name="say"/> is called from two threads at once.
    /// </summary>
    public static async Task<int?> RunAsync(string exe, IReadOnlyList<string> arguments, string workingDirectory, Action<string> say, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(say);
        var start = new ProcessStartInfo(exe, arguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var over = new CancellationTokenSource(limit);
        using var child = Process.Start(start) ?? throw new InvalidOperationException($"{exe} was not started");
        var lines = Task.WhenAll(ReadAsync(child.StandardOutput, say), ReadAsync(child.StandardError, say));
        try { await child.WaitForExitAsync(over.Token); }
        catch (OperationCanceledException)
        {
            child.Kill(entireProcessTree: true);
            using var gone = new CancellationTokenSource(KillLimit);
            try { await child.WaitForExitAsync(gone.Token); }
            catch (OperationCanceledException) { say($"the installer (process {child.Id}) does not end"); }
            return null;
        }
        await Task.WhenAny(lines, Task.Delay(LastLines, CancellationToken.None));
        return child.ExitCode;
    }

    private static async Task ReadAsync(StreamReader from, Action<string> say)
    {
        try
        {
            while (await from.ReadLineAsync() is { } line) say(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { _ = e; /* the run is over, its pipe closed */ }
    }
}
