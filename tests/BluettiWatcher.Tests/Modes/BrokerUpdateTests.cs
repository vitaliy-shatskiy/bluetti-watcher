using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using BluettiWatcher.Modes.Broker;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Modes;

/// <summary>
/// The broker's exe replaced from a folder the user can write: only by a signed release that is newer, and whatever goes
/// wrong an exe stays under the task's name.
/// </summary>
public sealed class BrokerUpdateTests : IDisposable
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly byte[] Release = Zip(("install.ps1", "exit 0"), ("bin/BluettiWatcher.exe", "new"));

    private readonly string _dir = Directory.CreateTempSubdirectory("bw-broker-update-").FullName;
    private readonly BrokerPaths _paths;
    private SecuredFile? _policy = new($$"""{ "version": 1, "userSid": "{{Sid}}" }""", "S-1-5-32-544", true, []);
    private Func<Version> _installed = () => V220;

    public BrokerUpdateTests()
    {
        _paths = new BrokerPaths(Path.Combine(_dir, "broker"), "");
        Directory.CreateDirectory(Path.Combine(_paths.Root, "bin"));
        Put(Exe, "old");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Exe => BrokerUpdate.ExeOf(_paths);
    private string Old => BrokerUpdate.OldOf(_paths);
    private string Bin => Path.GetDirectoryName(Exe)!;
    private string Work => Path.Combine(_paths.Root, "update");
    private string Updates => Path.Combine(_dir, "profile", "AppData", "Local", "bluetti-watcher", "update");

    private static void Put(string path, string text) => File.WriteAllText(path, text);
    private static string Text(string path) => File.ReadAllText(path);

    /// <summary>What the service left in the user's folder.</summary>
    private void Downloaded(byte[] updateJson, byte[]? zip = null, string folder = "2.2.1")
    {
        string d = Path.Combine(Updates, folder);
        Directory.CreateDirectory(d);
        File.WriteAllBytes(Path.Combine(d, "update.json"), updateJson);
        File.WriteAllBytes(Path.Combine(d, "bw.zip"), zip ?? Release);
    }

    /// <summary>The working folder's rights stand for this user: an administrator's need an elevated test run.</summary>
    private static string MyRights()
    {
        using var me = WindowsIdentity.GetCurrent();
        return $"D:P(A;OICI;FA;;;{me.User!.Value})";
    }

    private Task<(int Exit, string Text)> Run() =>
        new BrokerUpdate(_paths, () => _policy, sid => sid == Sid ? Path.Combine(_dir, "profile") : null, () => _installed(), Keys, MyRights()).RunAsync(CancellationToken.None);

    /// <summary>The old exe alone in bin\, and no copy left behind.</summary>
    private void NothingChanged()
    {
        Assert.Equal(["BluettiWatcher.exe"], Directory.GetFileSystemEntries(Bin).Select(Path.GetFileName));
        Assert.Equal("old", Text(Exe));
        if (Directory.Exists(Work)) Assert.Empty(Directory.GetFileSystemEntries(Work));
    }

    [WindowsFact]
    public async Task Refresh_NewerSignedRelease_TakesThePlaceWithTheSameRights()
    {
        Downloaded(UpdateJson(TextFor(Release)));
        var before = Rights(Exe);
        Assert.Equal((0, "the broker is 2.2.1 now, it was 2.2.0"), await Run());
        Assert.Equal("new", Text(Exe));
        Assert.Equal("old", Text(Old));
        Assert.Equal(["BluettiWatcher.exe", "BluettiWatcher.exe.old"], Directory.GetFileSystemEntries(Bin).Select(Path.GetFileName).Order());
        Assert.Equal(before, Rights(Exe));
        Assert.Empty(Directory.GetFileSystemEntries(Work));
        // copied, never moved: the page may still need them
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Updates, "2.2.1")).Length);
    }

    private static List<string> Rights(string file)
    {
        var s = new FileInfo(file).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        return [s.GetOwner(typeof(SecurityIdentifier))!.Value, .. s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => $"{r.IdentityReference.Value} {r.AccessControlType} {r.FileSystemRights}").Order(StringComparer.Ordinal)];
    }

    // The exe has rights of its own here: a new file in bin\ would get other ones from the folder.
    [WindowsFact]
    public async Task Refresh_ExeWithRightsOfItsOwn_NewOneHasThemToo()
    {
        var info = new FileInfo(Exe);
        var rights = info.GetAccessControl();
        rights.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        info.SetAccessControl(rights);
        var before = Rights(Exe);
        Downloaded(UpdateJson(TextFor(Release)));
        Assert.Equal(0, (await Run()).Exit);
        Assert.Equal("new", Text(Exe));
        Assert.Equal(before, Rights(Exe));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("foreign key")]
    [InlineData("version changed after signing")]
    [InlineData("lower version")]
    [InlineData("other zip")]
    [InlineData("longer zip")]
    [InlineData("no exe")]
    [InlineData("huge update.json")]
    public async Task Refresh_BadSignatureOrLowerVersion_ChangesNothing(string what)
    {
        string text = TextFor(Release);
        byte[] other = [.. Release], noExe = Zip(("install.ps1", "exit 0"));
        other[^1] ^= 1;
        using var foreign = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        if (what == "lower version") _installed = () => V230;
        Downloaded(what switch
        {
            "signature" => UpdateJson(text, over: "{}"),
            "foreign key" => UpdateJson(text, foreign),
            "version changed after signing" => UpdateJson(TextFor(Release, "2.3.0"), over: text),
            "no exe" => UpdateJson(TextFor(noExe)),
            "huge update.json" => [.. UpdateJson(text), .. Enumerable.Repeat((byte)' ', 64 * 1024)],
            _ => UpdateJson(text),
        }, what switch { "other zip" => other, "longer zip" => [.. Release, 0], "no exe" => noExe, _ => Release });
        Assert.Equal(1, (await Run()).Exit);
        NothingChanged();
    }

    [Fact]
    public async Task Refresh_SameVersion_IsDoneAndChangesNothing()
    {
        _installed = () => new Version(2, 2, 1, 0);   // as an assembly has it
        Downloaded(UpdateJson(TextFor(Release)));
        Assert.Equal((0, "the broker is 2.2.1 already"), await Run());
        NothingChanged();
    }

    [Theory]
    [InlineData("nothing downloaded")]
    [InlineData("no zip")]
    [InlineData("no policy")]
    [InlineData("policy of a user")]
    [InlineData("unknown user")]
    public async Task Refresh_CannotRun_Is2AndChangesNothing(string what)
    {
        if (what != "nothing downloaded") Downloaded(UpdateJson(TextFor(Release)));
        if (what == "no zip") File.Delete(Path.Combine(Updates, "2.2.1", "bw.zip"));
        _policy = what switch
        {
            "no policy" => null,
            "policy of a user" => _policy! with { OwnerSid = Sid },
            "unknown user" => _policy! with { Text = _policy.Text.Replace("1001", "1002", StringComparison.Ordinal) },
            _ => _policy,
        };
        Assert.Equal(2, (await Run()).Exit);
        NothingChanged();
    }

    // 2.10.0 is above 2.9.0, and a folder with no update.json is a download that was cut
    [Fact]
    public async Task Refresh_SeveralVersions_TheHighestWholeOneWins()
    {
        Downloaded(UpdateJson(TextFor(Release, "2.9.0")), folder: "2.9.0");
        Downloaded(UpdateJson(TextFor(Release, "2.10.0")), folder: "2.10.0");
        Directory.CreateDirectory(Path.Combine(Updates, "2.11.0"));
        Directory.CreateDirectory(Path.Combine(Updates, "notes"));
        Assert.Equal((0, "the broker is 2.10.0 now, it was 2.2.0"), await Run());
    }

    [WindowsFact]
    public async Task Refresh_AnotherOneAtWork_SecondIs2AndTheFirstIsDone()
    {
        Downloaded(UpdateJson(TextFor(Release)));
        Task<(int Exit, string Text)>? second = null;
        _installed = () =>
        {
            second ??= Run();   // the first run is in the middle of its work
            return V220;
        };
        Assert.Equal(0, (await Run()).Exit);
        Assert.Equal((2, "another update is at work"), await second!);
        Assert.Equal("new", Text(Exe));
        Assert.Equal("old", Text(Old));
    }

    [Fact]
    public async Task Refresh_LeftoversOfAKilledRun_AreReplaced()
    {
        Directory.CreateDirectory(Path.Combine(Work, "new", "pkg", "bin"));
        Put(Path.Combine(Work, "new", "pkg", "bin", "BluettiWatcher.exe"), "half");
        Put(BrokerUpdate.NextOf(_paths), "half");
        Put(Old, "older");
        Downloaded(UpdateJson(TextFor(Release)));
        Assert.Equal(0, (await Run()).Exit);
        Assert.Equal("new", Text(Exe));
        Assert.Equal("old", Text(Old));
        Assert.Equal(2, Directory.GetFileSystemEntries(Bin).Length);
    }

    [WindowsFact]
    public async Task Refresh_ExeReplacedLastStillRuns_Is2AndChangesNothing()
    {
        Downloaded(UpdateJson(TextFor(Release)));
        Put(Old, "older");
        await using (new FileStream(Old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal((2, "a run of the exe replaced last is not over: try again in 2 minutes"), await Run());
        }
        Assert.Equal("old", Text(Exe));
        Assert.Equal("older", Text(Old));
    }

    [WindowsFact]
    public void Swap_NewExeCannotBeMoved_TheOldOneStays()
    {
        Put(BrokerUpdate.NextOf(_paths), "new");
        using (new FileStream(BrokerUpdate.NextOf(_paths), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => BrokerUpdate.Swap(_paths));
        }
        Assert.Equal("old", Text(Exe));
        Assert.False(File.Exists(Old));
    }

    // Seam: Windows' lock on the image of a running process, which no open file handle has.
    [WindowsFact]
    [Trait("Category", "Integration")]
    public async Task Swap_ExeThatRuns_IsReplacedAndDeletedAfterItsEnd()
    {
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), Exe, overwrite: true);
        Put(BrokerUpdate.NextOf(_paths), "new");
        using var run = Process.Start(new ProcessStartInfo(Exe, "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            // a run cut between the second name and the move: the exe that runs has both, and the next run takes one away
            File.CreateHardLink(Old, Exe);
            BrokerUpdate.RemoveOld(_paths);
            Assert.False(File.Exists(Old));

            BrokerUpdate.Swap(_paths);
            BrokerUpdate.RemoveOld(_paths);
            Assert.Equal("new", Text(Exe));
            Assert.True(File.Exists(Old));
        }
        finally
        {
            run.Kill();
            await run.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
        // Windows lets go of the image a moment after the process is gone.
        for (int i = 0; i < 200 && File.Exists(Old); i++)
        {
            BrokerUpdate.RemoveOld(_paths);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.False(File.Exists(Old), "still there after 2 seconds");
    }

    [Theory]
    [InlineData(@"C:\Program Files\BluettiWatcher\broker\bin\BluettiWatcher.exe", true)]
    [InlineData(@"c:\program files\bluettiwatcher\broker\bin\bluettiwatcher.exe", true)]
    [InlineData(@"C:\Program Files\BluettiWatcher\broker\bin\BluettiWatcher.exe.old", false)]
    [InlineData(@"C:\Users\u\AppData\Local\bluetti-watcher\bin\BluettiWatcher.exe", false)]
    [InlineData(null, false)]
    public void OwnPaths_OnlyTheBrokersOwnExe(string? exe, bool own) =>
        Assert.Equal(own ? @"C:\Program Files\BluettiWatcher\broker" : null, BrokerCommands.OwnPaths(exe, @"C:\Program Files")?.Root);

    [WindowsFact]
    public void ProfileOf_ThisUserAndAnUnknownOne()
    {
        using var me = WindowsIdentity.GetCurrent();
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), BrokerCommands.ProfileOf(me.User!.Value), ignoreCase: true);
        Assert.Null(BrokerCommands.ProfileOf(Sid));
    }
}
