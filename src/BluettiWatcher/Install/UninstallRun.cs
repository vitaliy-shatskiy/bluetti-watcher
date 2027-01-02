namespace BluettiWatcher.Install;

/// <summary>The command <c>--uninstall</c>.</summary>
internal static class UninstallRun
{
    public static Task<int> RunAsync(UninstallOptions options, TextWriter output, TextWriter error) =>
        SetupCommands.NotImplementedAsync("--uninstall", error);
}
