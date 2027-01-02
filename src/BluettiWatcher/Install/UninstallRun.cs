namespace BluettiWatcher.Install;

/// <summary>The command <c>--uninstall</c>: 0 removed, or nothing was there; 1 something stayed; 2 nothing was changed.</summary>
internal static class UninstallRun
{
    public static Task<int> RunAsync(UninstallOptions options, TextWriter output, TextWriter error) =>
        // No token: a removal cut half-way would leave the logon task disabled.
        new Uninstaller(UninstallWorld.OfUser(), output, error).RunAsync(options, CancellationToken.None);
}
