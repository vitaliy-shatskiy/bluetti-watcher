using BluettiWatcher.Decision;

namespace BluettiWatcher.Update;

/// <summary>
/// The rules of the update, pure: judged after every reading from the saved times, never by a long timer, so a sleep or a
/// restart delays nothing. Asking: at most once in 24 hours, and once more in 24 hours right before an automatic
/// installation, so 2 requests in any 24 hours without a press. The caller saves <see cref="Asked"/> or
/// <see cref="Started"/> before it does what they record, and does not do it when the save failed.
/// </summary>
internal static class UpdatePolicy
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);
    /// <summary>After a start the network and the wall clock settle first.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMinutes(5);
    /// <summary>An older release does not install itself: an old one offered again waits for a press.</summary>
    private static readonly TimeSpan TooOld = TimeSpan.FromDays(90);
    private static readonly TimeSpan OutageMargin = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ResultLimit = TimeSpan.FromMinutes(15);
    /// <summary>A temporary task still there this long after its start cannot run: it works in minutes and removes itself.</summary>
    private static readonly TimeSpan StuckLimit = TimeSpan.FromHours(1);

    /// <summary>
    /// The state with every time in the future set to now (the clock stood wrong when it was saved), or the next check would
    /// wait for that date. Not in the first minutes: a PC that starts with a dead clock would throw the good times away.
    /// </summary>
    public static UpdateState Sane(UpdateState s, UpdateWorld w)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(w);
        if (w.Uptime < Settle) return s;
        DateTimeOffset? Past(DateTimeOffset? at) => at > w.Now ? w.Now : at;
        return s with
        {
            TriedAt = Past(s.TriedAt),
            InstallTriedAt = Past(s.InstallTriedAt),
            CheckedAt = Past(s.CheckedAt),
            Attempt = s.Attempt is { } a && a.StartedAt > w.Now ? a with { StartedAt = w.Now } : s.Attempt,
        };
    }

    /// <summary>The daily check. A time in the future counts as now: not due.</summary>
    public static bool CheckDue(UpdateState s, UpdateWorld w)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(w);
        return w.Enabled && w.Uptime >= Settle && Passed(s.TriedAt, w.Now, Day);
    }

    /// <summary>The state to save before a request; <paramref name="step"/> is <see cref="UpdateStep.Ask"/> when the automatic installation asks.</summary>
    public static UpdateState Asked(UpdateState s, DateTimeOffset now, UpdateStep step = UpdateStep.None)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s with { TriedAt = now, InstallTriedAt = step == UpdateStep.Ask ? now : s.InstallTriedAt };
    }

    /// <summary>The state after an answer. No answer leaves it as it was; a missing or refused release is offered no longer.</summary>
    public static UpdateState Answered(UpdateState s, FeedAnswer answer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(s);
        return answer switch
        {
            FeedAnswer.Found { Manifest: var m } => s with
            {
                CheckedAt = now,
                Latest = new OfferedRelease(m.Version, m.SignedAt),
                Highest = m.Version < s.Highest ? s.Highest : m.Version,
            },
            FeedAnswer.NoRelease or FeedAnswer.Refused => s with { CheckedAt = now, Latest = null },
            FeedAnswer.NoAnswer => s,
        };
    }

    /// <summary>The release to offer: higher than the running one, and nothing higher was ever verified here.</summary>
    public static OfferedRelease? Offer(UpdateState s, UpdateWorld w)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(w);
        return w.Enabled && s.Latest is { } latest && latest.Version > ReleaseManifest.Plain(w.Running) && !(latest.Version < s.Highest) ? latest : null;
    }

    /// <summary>Whether a press installs now, and why not; no offer is no problem.</summary>
    public static (bool Acts, PageNote? Problem) Button(UpdateState s, UpdateWorld w)
    {
        if (Offer(s, w) is null) return (false, null);
        if (w.Blocked is not null) return (false, w.Blocked);
        if (s.Attempt is not null) return (false, new PageNote(UpdateCodes.Busy, "an installation is running"));
        return MainsNow(w) == Grid.Off ? (false, new PageNote(UpdateCodes.NeedsMains, "an update needs the mains")) : (true, null);
    }

    /// <summary>Why a pressed installation of <paramref name="wanted"/> does not go on after the answer asked for right before it; null = it does.</summary>
    public static PageNote? Unconfirmed(Version wanted, FeedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return answer switch
        {
            FeedAnswer.Found { Manifest.Version: var v } when v >= wanted => null,   // higher: it came out since, and is the one to install
            FeedAnswer.Found or FeedAnswer.NoRelease => new PageNote(UpdateCodes.Withdrawn, $"{wanted} is not the latest release any more", wanted.ToString()),
            FeedAnswer.Refused { Problem: var p } => p,
            FeedAnswer.NoAnswer => new PageNote(UpdateCodes.DownloadFailed, "GitHub did not answer"),
        };
    }

    /// <summary>
    /// The automatic installation: the switch on, a release signed 24 hours to 90 days ago that did not fail and never ran
    /// its installer so before, the mains confirmed by a fresh reading, no planned outage within 30 minutes. It installs only
    /// what this very pass was told is the latest.
    /// </summary>
    public static UpdateStep Automatic(UpdateState s, UpdateWorld w)
    {
        if (Offer(s, w) is not { } offer || !s.Auto || s.Attempt is not null || w.Blocked is not null) return UpdateStep.None;
        if (offer.Version == s.Failed?.Version || offer.Version <= s.AutoRun) return UpdateStep.None;
        var age = w.Now - offer.SignedAt;
        if (age < Day || age > TooOld) return UpdateStep.None;
        if (!w.SourcesOff && MainsNow(w) != Grid.On) return UpdateStep.None;
        if (w.OutageStart - w.Now <= OutageMargin) return UpdateStep.None;
        if (w.JustAsked) return UpdateStep.Install;
        return w.Uptime >= Settle && Passed(s.InstallTriedAt, w.Now, Day) ? UpdateStep.Ask : UpdateStep.None;
    }

    /// <summary>The state to save before the installer starts; <paramref name="automatic"/> = nobody pressed.</summary>
    public static UpdateState Started(UpdateState s, UpdateWorld w, Version to, bool automatic)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(w);
        return s with { Attempt = new UpdateAttempt(ReleaseManifest.Plain(w.Running), to, w.Now), AutoRun = automatic ? to : s.AutoRun };
    }

    /// <summary>The state after an installer run; <paramref name="failure"/> is the problem code, null when the new version runs.</summary>
    public static UpdateState Ended(UpdateState s, string? failure)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Attempt is not { } attempt) return s;
        // Installed by a press counts too: who goes back by hand does not get it again unasked.
        return failure is null
            ? s with { Attempt = null, Failed = null, AutoRun = attempt.To }
            : s with { Attempt = null, Failed = new UpdateFailure(attempt.To, failure) };
    }

    /// <summary>A run that left no result for 15 minutes and has no temporary task left will leave none, nor one whose task is still there after an hour: it failed.</summary>
    public static bool AttemptLost(UpdateState s, UpdateWorld w, bool taskExists)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(w);
        return s.Attempt is { } attempt && Passed(attempt.StartedAt, w.Now, taskExists ? StuckLimit : ResultLimit);
    }

    private static bool Passed(DateTimeOffset? since, DateTimeOffset now, TimeSpan span) => since is not { } at || now - at >= span;

    /// <summary>The mains as far as a fresh reading tells.</summary>
    private static Grid MainsNow(UpdateWorld w) => !w.SourcesOff && w.ReadingAge is { } age && age >= TimeSpan.Zero && age < w.MaxGap ? w.Mains : Grid.Unknown;
}
