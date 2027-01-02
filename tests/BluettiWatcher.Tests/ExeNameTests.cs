using System.Text.RegularExpressions;
using BluettiWatcher.Install;

namespace BluettiWatcher.Tests;

/// <summary>The name of the exe stands in the project, the installer and the build scripts: a drift installs a task that starts nothing.</summary>
public sealed partial class ExeNameTests
{
    [GeneratedRegex("<AssemblyName>([^<]+)</AssemblyName>")]
    private static partial Regex AssemblyName();

    [Fact]
    public void Installer_and_build_scripts_name_the_exe_the_project_builds()
    {
        string repo = HookPowerModeTests.FindRepo();
        Assert.Equal(InstallPaths.ExeName, AssemblyName().Match(File.ReadAllText(Path.Combine(repo, "src", "BluettiWatcher", "BluettiWatcher.csproj"))).Groups[1].Value + ".exe");
        string names = File.ReadAllText(Path.Combine(repo, "tools", "service-exe.ps1"));
        Assert.Contains($"WatcherExe = '{InstallPaths.ExeName}'", names, StringComparison.Ordinal);
        Assert.Contains($"WatcherServiceExe = '{InstallPaths.ServiceExeName}'", names, StringComparison.Ordinal);
        Assert.Contains($"Join-Path $Out '{InstallPaths.ExeName}'", File.ReadAllText(Path.Combine(repo, "tools", "publish.ps1")), StringComparison.Ordinal);
    }
}
