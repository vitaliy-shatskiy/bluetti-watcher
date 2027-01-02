namespace BluettiWatcher.Install;

/// <summary>The command <c>--uninstall</c>: 0 removed, or nothing was there; 1 something stayed, or the time was up; 2 nothing was changed.</summary>
internal static class UninstallRun
{
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    public static Task<int> RunAsync(UninstallOptions options, TextWriter output, TextWriter error) =>
        // No token: a removal cut half-way would leave the logon task disabled. Only the limit ends one that hangs.
        TimeLimit.RunAsync(() => new Uninstaller(UninstallWorld.OfUser(), output, error).RunAsync(options, CancellationToken.None), Limit, TimeProvider.System, error);
}
