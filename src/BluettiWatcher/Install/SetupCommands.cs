namespace BluettiWatcher.Install;

/// <summary>
/// What the setup commands of the command line run. <see cref="Cli.ExecuteAsync"/> takes it from its caller: a test of the
/// command line passes its own and never changes the installation of the PC it runs on.
/// </summary>
internal sealed record SetupCommands(
    Func<InstallOptions, TextWriter, TextWriter, Task<int>> Install,
    Func<UninstallOptions, TextWriter, TextWriter, Task<int>> Uninstall,
    Func<TextWriter, TextWriter, Task<int>> UpdateRegister,
    Func<TextWriter, TextWriter, Task<int>> UpdateRun)
{
    public static SetupCommands Real { get; } = new(InstallRun.RunAsync, UninstallRun.RunAsync, Update.UpdateRun.RegisterAsync, Update.UpdateRun.RunAsync);
}
