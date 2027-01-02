namespace BluettiWatcher.Install;

internal static class BoundedWait
{
    /// <summary>Asks until the answer is true or the time is up, at least once; false = the time was up.</summary>
    public static async Task<bool> UntilAsync(TimeProvider time, TimeSpan limit, TimeSpan poll, Func<Task<bool>> ask)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ask);
        long start = time.GetTimestamp();
        while (!await ask())
        {
            if (time.GetElapsedTime(start) >= limit) return false;
            await Task.Delay(poll, time);
        }
        return true;
    }
}
