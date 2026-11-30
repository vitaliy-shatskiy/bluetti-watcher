namespace BluettiWatcher.Decision;

/// <summary>
/// When the battery reading goes into the flag: a pwsh spawn is not free, so only at a change (level, mains, a whole
/// percent) or, on battery, before the hook's 15-minute freshness runs out.
/// </summary>
internal static class BatteryWritePolicy
{
    public static bool ShouldWrite(BatteryWritten? last, BatteryReport now, DateTimeOffset at, StationConfig c)
    {
        if (last is null) return true;
        if (last.Level != now.Level || last.Mains != now.Mains) return true;
        if (Math.Abs(Math.Round(last.Soc) - Math.Round(now.Soc)) >= 1) return true;
        return !now.Mains && (at - last.At).TotalSeconds >= c.BatteryRefreshSec;
    }
}
