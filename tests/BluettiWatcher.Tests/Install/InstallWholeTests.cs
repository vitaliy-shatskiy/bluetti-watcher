using System.Diagnostics;
using System.Security.Principal;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// The seam: whether the scheduler takes the logon task's definition and starts it from the folder that was just renamed,
/// and whether Windows lets that folder go once its process ended. The task is this test's own, the folder a temp one; the
/// service is a stand-in of Windows' own programs and the health answer is given by the test.
/// </summary>
[Trait("Category", "Integration")]
public sealed class InstallWholeTests
{
    [Fact]
    public async Task OverARunningVersion_ReallySwappedRegisteredAndStarted()
    {
        using (var me = Process.GetCurrentProcess()) Assert.SkipWhen(me.SessionId == 0, "an interactive task starts only in a signed-in user's session");
        using var world = InstallWorld.Upgrade();
        using var test = new TestTask();
        using var user = WindowsIdentity.GetCurrent();
        string system = Environment.SystemDirectory;
        // version 1 runs (ping waits); version 2 is a program that ends at once
        foreach (string name in new[] { InstallPaths.ExeName, InstallPaths.ServiceExeName }) File.Copy(Path.Combine(system, "ping.exe"), Path.Combine(world.Paths.Bin, name), overwrite: true);
        File.Copy(Path.Combine(system, "whoami.exe"), Path.Combine(world.ReleaseBin, InstallPaths.ExeName), overwrite: true);
        File.Delete(Path.Combine(world.ReleaseBin, InstallPaths.ServiceExeName));   // a release without it
        using var running = Process.Start(new ProcessStartInfo(world.Paths.ServiceExe, ["-n", "60", "127.0.0.1"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;   // a started program
        try
        {
            world.Seams = world.Seams with
            {
                Tasks = test.Tasks,
                Processes = new RealProcesses(),
                Files = new InstallFiles(),
                Time = TimeProvider.System,
                AccessList = _ => TestTask.Sddl,
                MayChange = TaskAccess.MayChange,
                SessionUser = SessionUser.Sid,
            };
            var target = new InstallTarget(world.Paths, Path.Combine(world.ReleaseBin, InstallPaths.ExeName), test.Name, user.User!.Value);   // a process token always names its user
            int exit = await new Installer(target, world.Seams, new InstallOptions(Port: 18999), world.Output, world.Error).RunAsync();
            Assert.Equal((InstallExit.Done, ""), (exit, world.Error.ToString()));
            Assert.True(running.HasExited);
            Assert.Equal("bin", world.Folders);
            Assert.False(BinarySwap.IsUnverified(world.Paths.Bin));
            Assert.True(File.Exists(world.Paths.ServiceExe));
            Assert.True(world.UserFilesAreAsTheyWere);
            var task = test.Tasks.Read(test.Name)!;   // registered above
            Assert.True(task.Enabled);
            Assert.Equal(18999, LogonTask.PortOf(task.Xml));
            Assert.Contains(world.Paths.ServiceExe, task.Xml, StringComparison.Ordinal);
            Assert.DoesNotContain("HighestAvailable", task.Xml, StringComparison.Ordinal);
        }
        finally
        {
            if (!running.HasExited) running.Kill();
            test.Tasks.Delete(test.Name);
            // the program the task started must be gone before its folder is deleted
            await BoundedWait.UntilAsync(TimeProvider.System, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50), () => Task.FromResult(new WindowsFolderProcesses().List(world.Paths.Bin).Count == 0));
        }
    }

    private sealed class RealProcesses : IFolderProcesses
    {
        private readonly WindowsFolderProcesses _windows = new();

        public IReadOnlyList<FolderProcess> List(string folder) => _windows.List(folder);

        public void Kill(string folder)
        {
            foreach (var found in List(folder))
            {
                using var process = Process.GetProcessById(found.Id);
                process.Kill();
            }
        }
    }
}
