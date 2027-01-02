namespace BluettiWatcher.Install;

/// <summary>The exit codes of <c>--install</c>; 0 to 4 are those of install.ps1, which the update run reads.</summary>
internal static class InstallExit
{
    /// <summary>Done, or the dry run found nothing in the way.</summary>
    public const int Done = 0;
    /// <summary>A step failed, or the dry run found something in the way.</summary>
    public const int Failed = 1;
    /// <summary>Could not run: bad arguments, or another install run is at work.</summary>
    public const int CouldNotRun = 2;
    /// <summary>Unattended: the new version did not answer the health check.</summary>
    public const int NoHealthAnswer = 3;
    /// <summary>Unattended: another step failed after the swap.</summary>
    public const int FailedAfterSwap = 4;
    /// <summary>The installed version is newer and <c>--allow-downgrade</c> was not given; nothing was changed.</summary>
    public const int DowngradeRefused = 5;
}
