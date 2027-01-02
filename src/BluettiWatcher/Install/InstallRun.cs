namespace BluettiWatcher.Install;

/// <summary>The command <c>--install</c>; its answer is one of <see cref="InstallExit"/>.</summary>
internal static class InstallRun
{
    /// <summary>Installs the release the running exe lies in for the user it runs as, elevated or not.</summary>
    public static Task<int> RunAsync(InstallOptions options, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TimeLimit.RunAsync(() => new Installer(InstallTarget.OfUser(), InstallSeams.OfUser(), options, output, error).RunAsync(), options.Limit, TimeProvider.System, error);
    }
}
