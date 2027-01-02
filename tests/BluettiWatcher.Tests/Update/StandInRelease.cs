using System.Diagnostics;

namespace BluettiWatcher.Tests.Update;

/// <summary>
/// An unpacked release whose bin\BluettiWatcher.exe is a stand-in: it writes its arguments and whether its console has a
/// visible window into said.txt beside it, prints a line and exits with the number in exit.txt (0 without one). Built once by
/// the C# compiler every Windows brings.
/// </summary>
public sealed class StandInRelease : IDisposable
{
    private const string Source = """
        using System;
        using System.IO;
        using System.Runtime.InteropServices;
        static class StandIn
        {
            [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
            [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
            static int Main(string[] args)
            {
                string here = AppDomain.CurrentDomain.BaseDirectory, exit = Path.Combine(here, "exit.txt"), said = Path.Combine(here, "said.txt");
                File.WriteAllText(said + ".tmp", string.Join("|", args) + " window=" + IsWindowVisible(GetConsoleWindow()));
                File.Move(said + ".tmp", said);
                Console.WriteLine("the stand-in's line");
                return File.Exists(exit) ? int.Parse(File.ReadAllText(exit)) : 0;
            }
        }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti watcher stand-in " + Guid.NewGuid().ToString("N"));   // with a space, as a user's name may have

    public StandInRelease()
    {
        Directory.CreateDirectory(Built);
        string source = Path.Combine(Built, "StandIn.cs");
        File.WriteAllText(source, Source);
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        var start = new ProcessStartInfo(compiler, ["/nologo", "/out:" + Path.Combine(Built, "BluettiWatcher.exe"), source]) { CreateNoWindow = true, RedirectStandardOutput = true };
        using var run = Process.Start(start)!;   // without the shell a start gives a process or throws
        string output = run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        Assert.True(run.ExitCode == 0, output);
    }

    private string Built => Path.Combine(_dir, "built");

    /// <summary>A release of its own for one test: the real forwarder and the stand-in; the folder of pkg.</summary>
    public string Unpack(string name, int exit = 0)
    {
        string pkg = Path.Combine(_dir, name, "pkg"), bin = Path.Combine(pkg, "bin"), tools = Path.Combine(pkg, "tools");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(tools);
        File.Copy(Path.Combine(Built, "BluettiWatcher.exe"), Path.Combine(bin, "BluettiWatcher.exe"));
        File.Copy(Path.Combine(HookPowerModeTests.FindRepo(), "tools", "update-run.ps1"), Path.Combine(tools, "update-run.ps1"));
        File.WriteAllText(Path.Combine(bin, "exit.txt"), exit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return pkg;
    }

    public static string SaidIn(string pkg) => Path.Combine(pkg, "bin", "said.txt");

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
