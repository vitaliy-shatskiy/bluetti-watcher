using BluettiWatcher.Modes;

namespace BluettiWatcher.PowerMode;

/// <summary>A direct eco (typed while the service was down, or by an older command line) handed to the modes engine.</summary>
internal sealed partial class PowerModeSwitch
{
    /// <summary>
    /// The flag for the modes engine; null = unreadable. One with a direct eco or a debt is read again under the lock: the
    /// command that wrote it changes the plan and the GPU after the flag, all under that lock.
    /// </summary>
    public PmFlag? ReadForEngine(string flagPath)
    {
        try
        {
            LoadNames();
            string path = FlagPathOf(flagPath);
            var flag = ReadFlag(path);
            if (flag is null || (flag.DirectEcoUntil is null && !flag.Owes)) return flag;
            using var flagLock = TryEnterLock(out _);
            return flagLock is null ? null : ReadFlag(path);
        }
        catch (Exception e) when (Fails(e)) { Skip(e); return null; }   // a flag that cannot be read is not taken over; its write says why
    }

    /// <summary>
    /// The debt of <paramref name="seen"/> settled as asked, its eco marked as the service's (<c>by: station</c>, the rest
    /// kept) and the end task removed. Exit 0 = done · 2 = could not, or the flag is no longer <paramref name="seen"/>.
    /// </summary>
    public int SettleDirectEco(string flagPath, PmFlag seen, DebtStep plan, DebtStep gpu)
    {
        var notes = new List<string>();
        try
        {
            LoadNames();
            string path = FlagPathOf(flagPath);
            using var flagLock = TryEnterLock(out string lockError);
            if (flagLock is null) { Say($"power mode: COULD NOT RUN: {lockError}"); return 2; }
            var flag = ReadFlag(path);
            if (flag is null || !SameEco(flag, seen)) { Say("power mode: COULD NOT RUN: the flag changed meanwhile"); return 2; }
            var cfg = ReadConfig(path);
            string planLeft = plan switch
            {
                DebtStep.Drop => "",
                DebtStep.Pay => RestorePlan(flag.PrevPlan, notes, cfg),
                _ => flag.PrevPlan,
            };
            double? gpuLeft = gpu switch
            {
                DebtStep.Drop => null,
                DebtStep.Pay => RestoreGpuLimit(flag, cfg, notes),
                _ => flag.PrevGpuLimitW,
            };
            WriteFlag(path, new PmWrite
            {
                Mode = flag.Raw, Since = flag.RawSince, Until = flag.Until, UntilAt = flag.UntilAt, Source = flag.Source, Replaced = flag.Replaced, Battery = flag.Battery,
                By = string.Equals(flag.Raw, "eco", StringComparison.Ordinal) ? StationSource : flag.By,
                PrevPlan = planLeft, PrevGpuLimitW = gpuLeft, GpuCapW = Truthy(gpuLeft) ? flag.GpuCapW : null,
            });
            RemoveEndTask();
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        SayAll(notes);
        return 0;
    }

    private static bool SameEco(PmFlag a, PmFlag b) =>
        string.Equals(a.Raw, b.Raw, StringComparison.Ordinal) && string.Equals(a.RawSince, b.RawSince, StringComparison.Ordinal)
        && string.Equals(a.Until, b.Until, StringComparison.Ordinal) && string.Equals(a.PrevPlan, b.PrevPlan, StringComparison.Ordinal)
        && Nullable.Equals(a.PrevGpuLimitW, b.PrevGpuLimitW);
}
