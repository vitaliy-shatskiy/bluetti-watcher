using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using BluettiWatcher.Install;
using BluettiWatcher.Io;
using Microsoft.Win32;

namespace BluettiWatcher.Tests.Install;

/// <summary>The parts an installation is made of, each alone.</summary>
public sealed class InstallPartsTests : IDisposable
{
    private readonly string _dir = RealPath.Of(Directory.CreateTempSubdirectory("bluetti-parts-test-").FullName);
    private readonly InstallFiles _files = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string In(params string[] names) => Path.Combine([_dir, .. names]);

    /// <summary>Only mklink makes a junction without rights of an administrator.</summary>
    internal static async Task JunctionAsync(string link, string target)
    {
        using var cmd = Process.Start(new ProcessStartInfo("cmd", ["/d", "/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;   // a started program
        await cmd.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, cmd.ExitCode);
    }

    // ---- files

    [Fact]
    public async Task DeleteFolder_LinksAndReadOnlyFiles_WhatALinkPointsAtStays()
    {
        string kept = In("target", "kept.txt");
        Directory.CreateDirectory(In("target"));
        await File.WriteAllTextAsync(kept, "x", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(In("venv", "lib"));
        await File.WriteAllTextAsync(In("venv", "lib", "a.py"), "x", TestContext.Current.CancellationToken);
        File.SetAttributes(In("venv", "lib", "a.py"), FileAttributes.ReadOnly);
        await JunctionAsync(In("venv", "inner"), In("target"));
        await JunctionAsync(In("link"), In("target"));
        _files.DeleteFolder(In("venv"));
        _files.DeleteFolder(In("link"));
        _files.DeleteFolder(In("none"));
        Assert.Equal([In("target")], Directory.EnumerateFileSystemEntries(_dir));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void CopyFolder_AllFilesWritableAndFlushed_AHeldOneIsNamed()
    {
        Directory.CreateDirectory(In("from", "sub"));
        File.WriteAllText(In("from", "a"), "a");
        File.WriteAllText(In("from", "sub", "b"), "b");
        File.SetAttributes(In("from", "a"), FileAttributes.ReadOnly);
        _files.CopyFolder(In("from"), In("to"));
        Assert.Empty(_files.Flush(In("to")));
        Assert.Equal(("a", "b"), (File.ReadAllText(In("to", "a")), File.ReadAllText(In("to", "sub", "b"))));
        using (new FileStream(In("to", "a"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.StartsWith(In("to", "a"), Assert.Single(_files.Flush(In("to"))), StringComparison.Ordinal);
        File.SetAttributes(In("from", "a"), FileAttributes.Normal);
    }

    [Fact]
    public void WriteFile_TargetHeld_OldContentStaysAndNothingIsLeft()
    {
        File.WriteAllText(In("f"), "old");
        using (new FileStream(In("f"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<SystemException>(() => _files.WriteFile(In("f"), "new"u8.ToArray()));
        Assert.Equal(("old", 1), (File.ReadAllText(In("f")), Directory.GetFiles(_dir).Length));
        _files.WriteFile(In("f"), "new"u8.ToArray());
        Assert.Equal("new", File.ReadAllText(In("f")));
    }

    [Fact]
    public void Lock_SecondTakerGetsNone_FreeOnceLetGo()
    {
        using (InstallLock.Take(In("install.lock")))
            Assert.Null(InstallLock.Take(In("install.lock")));
        using var again = InstallLock.Take(In("install.lock"));
        Assert.NotNull(again);
        Assert.ThrowsAny<IOException>(() => InstallLock.Take(In("none", "install.lock")));   // no folder is not "another run"
    }

    [Fact]
    public async Task RealPath_ThroughAJunction_TheFolderBehind()
    {
        Directory.CreateDirectory(In("behind", "bin"));
        await JunctionAsync(In("link"), In("behind"));
        Assert.Equal(In("behind", "bin"), RealPath.Of(In("link", "bin")));
        Assert.Equal(In("none"), RealPath.Of(In("none")));
    }

    [Fact]
    public void FailureText_WindowsError_InWindowsWordsOnOneLine()
    {
        var e = Assert.Throws<DirectoryNotFoundException>(() => Directory.Move(In("none"), In("other")));
        Assert.Equal(System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(3), FailureText.Of(e));
        Assert.Equal("a b", FailureText.Of(new InvalidOperationException("a\r\nb")));
    }

    // ---- the service exe

    [Fact]
    public void ServiceExe_ConsoleExe_OnlyTheSubsystemDiffers()
    {
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), In(InstallPaths.ExeName));
        Assert.True(ServiceExe.Ensure(_dir, _files));
        byte[] console = File.ReadAllBytes(In(InstallPaths.ExeName)), service = File.ReadAllBytes(In(InstallPaths.ServiceExeName));
        int at = ServiceExe.SubsystemOf(console)!.Value;   // whoami is a PE image
        Assert.Equal((3, 2), (BinaryPrimitives.ReadUInt16LittleEndian(console.AsSpan(at)), BinaryPrimitives.ReadUInt16LittleEndian(service.AsSpan(at))));
        service[at] = console[at];
        Assert.Equal(console, service);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MZ but nothing else")]
    public void ServiceExe_NoPeImage_ThrowsAndWritesNothing(string content)
    {
        File.WriteAllText(In(InstallPaths.ExeName), content);
        Assert.Throws<InvalidOperationException>(() => ServiceExe.Ensure(_dir, _files));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void ServiceExe_PeOffsetOutsideTheFile_NoImage()
    {
        byte[] image = new byte[512];
        "MZ"u8.CopyTo(image);
        foreach (int offset in new[] { int.MaxValue, int.MinValue, 0, 512 - 93 })
        {
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), offset);
            Assert.Null(ServiceExe.SubsystemOf(image));
        }
    }

    [Fact]
    public void ServiceExe_AlreadyThere_LeftAsItIs()
    {
        InstallWorld.Put(_dir, 1);
        Assert.False(ServiceExe.Ensure(_dir, _files));
        Assert.Equal("v1 service", File.ReadAllText(In(InstallPaths.ServiceExeName)));
    }

    // ---- the logon task

    [Fact]
    public void LogonTask_RunsTheServiceAsTheUserNeverElevated()
    {
        string xml = LogonTask.Xml(new InstallPaths(@"C:\a & b"), 18950, "S-1-5-21-9", new DateTimeOffset(2026, 1, 2, 3, 59, 30, TimeSpan.FromHours(2)));
        var task = XDocument.Parse(xml);
        string[] Of(string name) => [.. task.Descendants().Where(e => e.Name.LocalName == name).Select(e => e.Value)];
        Assert.Equal([@"C:\a & b\bin\BluettiWatcherService.exe"], Of("Command"));
        Assert.Equal(["--port 18950"], Of("Arguments"));
        Assert.Equal([@"C:\a & b"], Of("WorkingDirectory"));
        Assert.Equal(["S-1-5-21-9", "S-1-5-21-9"], Of("UserId"));
        Assert.Equal(["LeastPrivilege"], Of("RunLevel"));
        Assert.Equal(["InteractiveToken"], Of("LogonType"));
        Assert.Equal(["PT1M", "PT5M"], Of("Interval").Order(StringComparer.Ordinal));
        Assert.Equal(["2026-01-02T04:00:30"], Of("StartBoundary"));
        Assert.Equal(["IgnoreNew"], Of("MultipleInstancesPolicy"));
        Assert.Equal(["PT0S"], Of("ExecutionTimeLimit"));
        Assert.Equal(["false", "false"], [.. Of("DisallowStartIfOnBatteries"), .. Of("StopIfGoingOnBatteries")]);
        Assert.Equal(18950, LogonTask.PortOf(xml));
    }

    [Theory]
    [InlineData("<Task><Arguments>--data-dir x --PORT 19000 --no-tray</Arguments></Task>", 19000)]
    [InlineData("<Task><Arguments>--port</Arguments></Task>", null)]
    [InlineData("<Task><Arguments>--port 70000</Arguments></Task>", null)]
    [InlineData("<Task/>", null)]
    [InlineData("not xml", null)]
    public void LogonTask_PortOf(string xml, int? port) => Assert.Equal(port, LogonTask.PortOf(xml));

    // ---- config.json

    [Theory]
    [InlineData("{\"mac\":\"AA:BB:CC:DD:EE:01\",\"wakeTaskName\":\"My Wake-task_1.2\"}", "My Wake-task_1.2", null)]
    [InlineData("{\"wakeTaskName\":\"\"}", "BluettiWatcherWake", null)]
    [InlineData("{ // a comment\n}", "BluettiWatcherWake", null)]
    [InlineData("{\"mac\":\"AA:BB:CC:DD:EE:01\",\"MAC\":\"x\"}", "BluettiWatcherWake", null)]
    [InlineData("{\n\"mac\": }", null, "cannot be read as JSON (line 2)")]
    [InlineData("{\"mac\":\"nope\"}", null, "is not a Bluetooth address: nope")]
    [InlineData("{\"MAC\":\"AA:BB:CC:DD:EE:01\"}", null, "must be written exactly \"mac\"")]
    [InlineData("{\"WakeTaskName\":\"x\"}", null, "must be written exactly \"wakeTaskName\"")]
    [InlineData("{\"wakeTaskName\":\"bluettiwatcher\"}", null, "is the service's own task")]
    [InlineData("{\"wakeTaskName\":\"a\\\\b\"}", null, "characters of letters")]
    [InlineData("{\"wakeTaskName\":\"a*\"}", null, "characters of letters")]
    [InlineData("{\"wakeTaskName\":\" a\"}", null, "starts or ends with")]
    [InlineData("{\"pollSec\":0}", null, "pollSec must be at least 1")]
    public void Config_ReadAsTheServiceReadsIt(string json, string? wakeTask, string? problem)
    {
        var paths = new InstallPaths(_dir);
        File.WriteAllText(paths.Config, json);
        var config = InstallConfig.Read(paths);
        if (problem is null) Assert.Empty(config.Problems);
        else Assert.Contains(problem, Assert.Single(config.Problems), StringComparison.Ordinal);
        if (wakeTask is not null) Assert.Equal(wakeTask, config.WakeTask);
    }

    // ---- Windows Settings > Apps, and the version of an exe

    // the seam: the registry itself; the key is this test's own, never the list of programs
    [Fact]
    [Trait("Category", "Integration")]
    public void AppsEntry_OnlyAnEntryThatIsThereIsChanged()
    {
        string path = $@"Software\BluettiWatcherTest-{Guid.NewGuid()}";
        try
        {
            Assert.Null(AppsEntry.Update(path, new Version(2, 3, 0), In("new.exe"), _files));
            using (var none = Registry.CurrentUser.OpenSubKey(path)) Assert.Null(none);
            using var key = Registry.CurrentUser.CreateSubKey(path);
            key.SetValue("DisplayVersion", "2.2.0");
            Assert.Null(AppsEntry.Update(path, new Version(2, 3, 0), In("new.exe"), _files));
            Assert.Equal("2.3.0", key.GetValue("DisplayVersion"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
    }

    // the seam: the registry as Inno Setup writes it
    [Theory]
    [InlineData("InstallLocation", @"{0}\app\", true)]
    [InlineData("UninstallString", @"""{0}\app\unins000.exe""", true)]
    [InlineData("UninstallString", @"""{0}\app\unins000.exe"" /SILENT", true)]
    [InlineData("InstallLocation", @"{0}\other\", false)]   // an entry of a Setup that kept no exe
    [InlineData("InstallLocation", "app", false)]
    [Trait("Category", "Integration")]
    public void AppsEntry_ExeBesideTheUninstaller_ReplacedWhenThere(string value, string content, bool replaced)
    {
        string path = $@"Software\BluettiWatcherTest-{Guid.NewGuid()}", copy = In("app", InstallPaths.ExeName);
        Directory.CreateDirectory(In("app"));
        Directory.CreateDirectory(In("other"));
        File.WriteAllText(copy, "old");
        File.WriteAllText(In("new.exe"), "new");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path)) key.SetValue(value, content?.Replace("{0}", _dir, StringComparison.Ordinal) ?? "");
            Assert.Null(AppsEntry.Update(path, new Version(2, 3, 0), In("new.exe"), _files));
            Assert.Equal(replaced ? "new" : "old", File.ReadAllText(copy));
            Assert.Empty(Directory.GetFiles(In("other")));
            if (!replaced) return;
            using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.NotNull(AppsEntry.Update(path, new Version(2, 3, 0), In("new.exe"), _files));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
    }

    // the seam: whom Windows names; the signed-in user runs his own tests
    [Fact]
    public void SessionUser_OnADesktop_TheUserOfTheTests()
    {
        using var me = Process.GetCurrentProcess();
        Assert.Equal(me.SessionId == 0 ? null : BluettiWatcher.Install.Windows.CurrentUser.Sid(), BluettiWatcher.Install.Windows.SessionUser.Sid());
    }

    [Fact]
    public void ExeVersion_ExeWithAndWithoutAVersion()
    {
        string own = typeof(ExeVersion).Assembly.Location;
        var version = typeof(ExeVersion).Assembly.GetName().Version!;   // the build gives one
        Assert.Equal(new Version(version.Major, version.Minor, version.Build), ExeVersion.Of(own));
        File.WriteAllText(In("x.exe"), "x");
        Assert.Null(ExeVersion.Of(In("x.exe")));
        Assert.Null(ExeVersion.Of(In("none.exe")));
    }

    // ---- the health question

    // the seam: what an HTTP client makes of a real answer, and of one that is no HTTP
    [Theory]
    [InlineData("HTTP/1.1 200 OK", true)]
    [InlineData("HTTP/1.1 503 Service Unavailable", false)]
    [InlineData("HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:1/", false)]
    [InlineData("another program", false)]
    [Trait("Category", "Integration")]
    public async Task Health_Only200IsAnAnswer(string status, bool healthy)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var asked = HealthProbe.AnswersAsync(port);
        using (var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken))
        {
            var stream = client.GetStream();
            int read = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
            Assert.True(read > 0);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), TestContext.Current.CancellationToken);
        }
        Assert.Equal(healthy, await asked);
    }
}
