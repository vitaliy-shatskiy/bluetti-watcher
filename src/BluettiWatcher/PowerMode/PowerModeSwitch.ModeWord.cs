using BluettiWatcher.Modes;

namespace BluettiWatcher.PowerMode;

internal sealed partial class PowerModeSwitch
{
    /// <summary><see cref="WriteModeWord"/>'s code for a direct eco it found and left as it is.</summary>
    internal const int DirectEcoFound = 3;

    /// <summary>
    /// The modes engine's flag write: the flag says the word (a manual eco carries its end as <c>until</c>) and nothing on
    /// the machine is touched (the modes own the plan and the GPU). Under the flag lock; the battery, and any plan or GPU
    /// limit a direct eco still owes, are carried over unchanged. A flag already saying it keeps its <c>since</c>. Exit 0 =
    /// written or already so · 2 = could not (the line says why) · <see cref="DirectEcoFound"/> = a manual eco typed past the
    /// service is on: nothing written. Runs on the thread that calls it (the lock is a mutex owned by the thread).
    /// </summary>
    public int WriteModeWord(string flagPath, FlagWordWrite write)
    {
        string word = SwitchFlagWordWriter.Word(write.Word);
        try
        {
            LoadNames();
            string path = FlagPathOf(flagPath);
            using var flagLock = TryEnterLock(out string lockError);
            if (flagLock is null) { Say($"power mode: COULD NOT RUN: {lockError}"); return 2; }
            var flag = ReadFlag(path);
            if (flag is { Raw: "eco", Expired: false, DirectEcoUntil: not null }) return DirectEcoFound;
            if (Leaves(write, flag)) return 0;
            if (flag is not null && string.Equals(flag.Raw, word, StringComparison.Ordinal) && !flag.Expired && PmFlag.SameEnd(flag.UntilAt, write.EcoUntil)) return 0;
            // A manual eco keeps the manual form its readers know (an `until`, no `source`); `by` marks it as the service's.
            bool plain = write.EcoUntil is not null || string.Equals(word, ModeNormal, StringComparison.Ordinal);
            WriteFlag(path, new PmWrite
            {
                Mode = word, Source = plain ? "" : StationSource, By = plain ? StationSource : "", UntilAt = write.EcoUntil, Battery = flag?.Battery,
                PrevPlan = flag?.PrevPlan ?? "", PrevGpuLimitW = flag?.PrevGpuLimitW, GpuCapW = flag?.GpuCapW,
            });
            return 0;
        }
        catch (Exception e) when (Fails(e))
        {
            Say($"power mode: COULD NOT RUN: {e.Message}");
            return 2;
        }
    }

    private static bool Leaves(FlagWordWrite write, PmFlag? flag)
    {
        bool emergency = flag is { Raw: "emergency" };
        bool began = emergency && !string.Equals(flag?.RawSince, write.EmergencySeen, StringComparison.Ordinal);
        return write.Guard switch
        {
            FlagGuard.NewEmergency => began,
            FlagGuard.NewOrManualEmergency => began || (emergency && flag is { ByService: false }),
            FlagGuard.OnlyOverTheService => emergency || flag is not { ByService: true },
            _ => false,
        };
    }
}
