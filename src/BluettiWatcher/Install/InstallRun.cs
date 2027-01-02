namespace BluettiWatcher.Install;

/// <summary>The command <c>--install</c>; its answer is one of <see cref="InstallExit"/>.</summary>
internal static class InstallRun
{
    public static Task<int> RunAsync(InstallOptions options, TextWriter output, TextWriter error) =>
        SetupCommands.NotImplementedAsync("--install", error);
}
