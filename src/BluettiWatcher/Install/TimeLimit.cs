namespace BluettiWatcher.Install;

/// <summary>The overall limit of a setup command.</summary>
internal static class TimeLimit
{
    /// <summary>
    /// The command's own exit code; when it does not end in time, the line of <see cref="InstallProblem.TimedOutCode"/> and 1.
    /// A call to the scheduler cannot be cancelled and may hang for good: the command runs on a thread that does not keep the
    /// process, which the caller ends at once, and its lock with it. What it left is the state of a run cut by a power loss.
    /// </summary>
    public static async Task<int> RunAsync(Func<Task<int>> command, TimeSpan limit, TimeProvider time, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var run = Task.Run(command);
        try { return await run.WaitAsync(limit, time); }
        catch (TimeoutException) when (!run.IsCompleted)
        {
            await error.WriteLineAsync(InstallProblem.TimedOut(limit).ToString());
            return InstallExit.Failed;
        }
    }
}
