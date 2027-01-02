using System.Security.Principal;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;

namespace BluettiWatcher.Update;

/// <summary>
/// The commands <c>--update-register</c> (the service's call, once request.json is written: registers and starts the temporary
/// update task) and <c>--update-run</c> (that task's run). Both are the exe of the unpacked release, never the installed one.
/// Exit: 0 the task is registered and started, or the update is over; 1 refused, or the next run goes on; 2 could not run.
/// </summary>
internal static class UpdateRun
{
    private static readonly TimeSpan InstallLimit = TimeSpan.FromMinutes(4);

    public static async Task<int> RegisterAsync(TextWriter output, TextWriter error) =>
        await FindAsync(error) is { } paths ? Supervisor(paths, output).Register() : UpdateSupervisor.CouldNotRun;

    public static async Task<int> RunAsync(TextWriter output, TextWriter error) =>
        await FindAsync(error) is { } paths ? await Supervisor(paths, output).RunAsync() : UpdateSupervisor.CouldNotRun;

    private static async Task<UpdateRunPaths?> FindAsync(TextWriter error)
    {
        var install = InstallPaths.OfUser();
        var paths = UpdateRunPaths.Find(AppContext.BaseDirectory, install);
        if (paths is null) await error.WriteLineAsync($@"{Cli.ErrorPrefix}COULD NOT RUN: {AppContext.BaseDirectory} is not {install.Data}\{UpdateInstaller.FolderName}\<version>\pkg\bin");
        return paths;
    }

    private static UpdateSupervisor Supervisor(UpdateRunPaths paths, TextWriter output)
    {
        using var me = WindowsIdentity.GetCurrent();
        string user = me.User!.Value;   // a process token always names its user
        return new UpdateSupervisor(paths, new UpdateRunPorts(new WindowsScheduledTasks(),
            (arguments, say) => InstallerProcess.RunAsync(paths.Exe, arguments, paths.Install.Data, say, InstallLimit),
            BootClock.SinceBoot, TimeProvider.System, user, () => TaskAccess.FullControl(user)), output);
    }
}
