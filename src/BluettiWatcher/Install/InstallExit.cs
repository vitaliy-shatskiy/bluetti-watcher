namespace BluettiWatcher.Install;

/// <summary>The exit codes of <c>--install</c>; the update run and Setup read them.</summary>
internal static class InstallExit
{
    /// <summary>Done, or the dry run found nothing in the way.</summary>
    public const int Done = 0;
    /// <summary>Not installed: a step failed or the time was up; or the dry run found something in the way.</summary>
    public const int Failed = 1;
    /// <summary>Could not run, nothing was changed: bad arguments, another install run at work, no right to change the task, another account.</summary>
    public const int CouldNotRun = 2;
    /// <summary>Unattended: the new version did not answer the health check.</summary>
    public const int NoHealthAnswer = 3;
    /// <summary>Unattended: another step failed after the swap.</summary>
    public const int FailedAfterSwap = 4;
    /// <summary>The installed version is newer and <c>--allow-downgrade</c> was not given; nothing was changed.</summary>
    public const int DowngradeRefused = 5;
    /// <summary>Installed and running; a step after the health check failed and is named.</summary>
    public const int InstalledWithWarning = 6;
}
