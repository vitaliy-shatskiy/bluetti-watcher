using System.ComponentModel;
using System.Diagnostics;
using BluettiWatcher.Modes.Broker;

namespace BluettiWatcher.Update;

/// <summary>
/// The admin broker's copy of the exe, refreshed by a press: its own <c>--broker-update</c> is started behind the Windows
/// elevation prompt. The exe lies in Program Files, where only an administrator writes; the command takes no argument, so
/// nothing of a request reaches it.
/// </summary>
internal sealed class BrokerRefresh(Version running, Func<Version?> installed, Func<string, CancellationToken, Task<int>> elevate, TimeProvider time, Action<string> log)
{
    public const string None = "none";
    public const string Current = "current";
    public const string Offered = "offered";
    public const string Waiting = "waiting";
    public const string Manual = "manual";

    public const string Declined = "broker-declined";
    public const string Refused = "broker-refused";
    public const string Failed = "broker-failed";
    public const string ByHand = "broker-manual";

    /// <summary>The first broker that knows <c>--broker-update</c>.</summary>
    private static readonly Version Knows = new(2, 2, 0);
    /// <summary>After a declined prompt the button does not raise the next one at once.</summary>
    internal static readonly TimeSpan Rest = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(2);
    private const int PromptDeclined = 1223;   // ERROR_CANCELLED

    internal static string Exe => Path.Combine(BrokerPaths.Default.Root, "bin", "BluettiWatcher.exe");

    private readonly Lock _gate = new();
    private bool _waiting;
    private long? _declinedAt;
    private PageNote? _problem;

    /// <summary>The broker's part of GET /api/update.</summary>
    internal sealed record View(string State, string? Version, PageNote? Problem);

    public View Now()
    {
        var status = BrokerVersion.Check(running, installed());
        lock (_gate)
        {
            string state = status switch
            {
                { State: "missing" } => None,
                { State: "current" } => Current,
                _ when _waiting => Waiting,
                _ => Version.Parse(status.Version!) < Knows ? Manual : Offered,   // an older copy always has its version
            };
            return new View(state, status.Version, state switch
            {
                Offered => _problem,
                Manual => new PageNote(ByHand, "this broker has no update command: run install.ps1 -Broker -Apply in an elevated shell"),
                _ => null,
            });
        }
    }

    /// <summary>Takes a press: null and the state is <see cref="Waiting"/>, or why not.</summary>
    public PageNote? Press()
    {
        var now = Now();
        switch (now.State)
        {
            case Offered: break;
            case Waiting: return new PageNote(UpdateCodes.Busy, "the Windows prompt is waiting");
            case Manual: return now.Problem;
            default: return new PageNote(Refused, "there is no older admin broker to update");
        }
        lock (_gate)
        {
            if (_declinedAt is { } at && time.GetElapsedTime(at) < Rest) return new PageNote(Declined, "the Windows prompt was declined a moment ago");
            (_waiting, _problem, _declinedAt) = (true, null, null);
            return null;
        }
    }

    /// <summary>The pressed refresh: <paramref name="zip"/> sees to the signed zip of the running version, then the prompt.</summary>
    public async Task RunAsync(Func<CancellationToken, Task<PageNote?>> zip, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(zip);
        PageNote? problem = new(Failed, "the refresh broke off");
        try
        {
            problem = await zip(ct) ?? await PromptAsync(ct);
            log(problem is null ? $"UPDATE - the admin broker's copy was refreshed to {running}" : $"UPDATE - the admin broker's copy was not refreshed: {problem.Text}");
        }
        finally
        {
            lock (_gate)
            {
                (_waiting, _problem) = (false, problem);
                if (string.Equals(problem?.Code, Declined, StringComparison.Ordinal)) _declinedAt = time.GetTimestamp();
            }
        }
    }

    private async Task<PageNote?> PromptAsync(CancellationToken ct)
    {
        try
        {
            return await elevate(Exe, ct) switch
            {
                0 => null,
                1 => new PageNote(Refused, "the broker refused the update file and changed nothing"),
                var code => new PageNote(Failed, $"the broker's update could not run (exit {code})"),
            };
        }
        catch (Win32Exception e) when (e.NativeErrorCode == PromptDeclined) { return new PageNote(Declined, "the Windows prompt was declined"); }
        catch (Win32Exception e) { return new PageNote(Failed, $"the broker's update did not start: {e.Message}"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new PageNote(Failed, "the broker's update did not end in time"); }
    }

    /// <summary>Starts <paramref name="exe"/> elevated and waits for its exit code. A declined prompt is a <see cref="Win32Exception"/> 1223.</summary>
    public static async Task<int> ElevateAsync(string exe, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe, "--broker-update")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe),
        };
        // The start returns when the prompt is answered: on a thread of its own, and a stopping service does not wait for the user.
        using var process = await Task.Run(() => Process.Start(start), CancellationToken.None).WaitAsync(ct)
            ?? throw new Win32Exception(0, "no process was started");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RunLimit);
        await process.WaitForExitAsync(limit.Token);
        return process.ExitCode;
    }
}
