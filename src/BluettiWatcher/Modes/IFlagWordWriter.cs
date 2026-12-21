using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Modes;

/// <summary>The power-mode flag as the modes engine writes it (its readers are unchanged), and what a direct eco left in it.</summary>
internal interface IFlagWordWriter
{
    /// <summary><see cref="WriteAsync"/>'s answer when a manual eco was typed past the service: nothing written, it is to be taken over.</summary>
    public const string ManualEcoTyped = "a manual eco was typed meanwhile";

    /// <summary>"" = written (or already so); else why not.</summary>
    Task<string> WriteAsync(FlagWordWrite write, CancellationToken ct);

    /// <summary>The flag, read after any command that is still writing it; null = unreadable, or not read (dry run).</summary>
    Task<PmFlag?> ReadAsync(CancellationToken ct);

    /// <summary>
    /// A direct eco taken over: its debt settled as asked, the flag marked as the service's, its end task removed. "" = done;
    /// else why not (the flag changed since <paramref name="seen"/> among the reasons).
    /// </summary>
    Task<string> SettleAsync(PmFlag seen, DebtStep plan, DebtStep gpu, CancellationToken ct);
}
