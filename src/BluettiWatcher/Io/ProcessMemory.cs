namespace BluettiWatcher.Io;

/// <summary>
/// What the process gives back to Windows after each poll, after the garbage collection: the native heaps' free memory,
/// then (unless <c>trimWorkingSet</c> is false) its working set. A failing call never stops the service: it is logged
/// once and made again at the next poll.
/// </summary>
internal sealed class ProcessMemory(StationConfig config, IMemoryCalls calls, Action<string> log)
{
    private bool _compactLogged, _optimizeLogged, _trimLogged;

    public void AfterPoll()
    {
        Check(calls.HeapCompact(), "HeapCompact", ref _compactLogged);
        Check(calls.HeapOptimizeResources(), "HeapOptimizeResources", ref _optimizeLogged);
        if (config.TrimWorkingSet) Check(calls.TrimWorkingSet(), "the working set trim", ref _trimLogged);
    }

    private void Check(int error, string what, ref bool logged)
    {
        if (error == 0 || logged) return;
        logged = true;
        log($"memory: {what} failed (Win32 error {error}); not logged again");
    }
}
