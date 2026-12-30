using System.Buffers.Binary;
using System.Net;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdatePackageTests : IDisposable
{
    private static readonly byte[] Release = Zip(("install.ps1", "exit 0"), ("bin/BluettiWatcher.exe", "MZ"), ("docs/", ""));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-pkg-" + Guid.NewGuid().ToString("N"));

    public UpdatePackageTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void Put(string path, string text) => File.WriteAllText(path, text);
    private static void Put(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);
    private static string Text(string path) => File.ReadAllText(path);
    private static byte[] Content(string path) => File.ReadAllBytes(path);

    /// <summary>A body that breaks off in the middle.</summary>
    private sealed class Broken(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position > 0 ? throw new HttpIOException(HttpRequestError.ResponseEnded, "cut") : base.ReadAsync(buffer[..10], cancellationToken);
    }

    /// <summary>The way of the service: the signed file first, then the zip it names.</summary>
    private async Task<(string? Problem, string LastAsked)> Fetch(byte[] updateJson, Func<HttpResponseMessage> zip, CancellationToken ct)
    {
        using var gitHub = new FakeGitHub(uri => uri.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? Bytes(updateJson) : zip());
        using var feed = new UpdateFeed(TimeProvider.System, Keys, gitHub);
        return await feed.CheckAsync(CancellationToken.None) switch
        {
            FeedAnswer.Found found => ((await UpdatePackage.DownloadAsync(feed, found, _dir, ct))?.Code, gitHub.Addresses.Last()),
            FeedAnswer.Refused refused => (refused.Problem.Code, gitHub.Addresses.Last()),
            var other => throw new InvalidOperationException(other.ToString()),
        };
    }

    [Fact]
    public async Task Download_SignedRelease_IsKeptWithItsUpdateJson()
    {
        string folder = Path.Combine(_dir, "2.2.1");
        Directory.CreateDirectory(Path.Combine(folder, "pkg"));   // of a killed run
        Put(Path.Combine(folder, "pkg", "install.ps1"), "half");
        Put(Path.Combine(folder, "bw.zip"), "half");
        byte[] updateJson = UpdateJson(TextFor(Release));
        var (problem, asked) = await Fetch(updateJson, () => Bytes(Release), CancellationToken.None);
        Assert.Null(problem);
        Assert.Equal("https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/download/v2.2.1/bw.zip", asked);
        Assert.Equal(["bw.zip", "update.json"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order());
        Assert.Equal(Release, Content(Path.Combine(folder, "bw.zip")));
        Assert.Equal(updateJson, Content(Path.Combine(folder, "update.json")));
    }

    public static TheoryData<string, string> Mismatches => new()
    {
        { "signature", "bad-signature" }, { "version", "bad-signature" }, { "shorter", "bad-file" }, { "longer", "bad-file" }, { "hash", "bad-file" },
        { "no zip", "download-failed" }, { "cut", "download-failed" }, { "elsewhere", "download-failed" },
    };

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task Download_AnyMismatch_IsDeletedWithItsReason(string what, string reason)
    {
        string text = TextFor(Release);
        byte[] other = [.. Release];
        other[^1] ^= 1;
        byte[] updateJson = what switch
        {
            "signature" => UpdateJson(text, over: "{}"),
            "version" => UpdateJson(TextFor(Release, "2.3.0"), over: text),
            _ => UpdateJson(text),
        };
        var (problem, _) = await Fetch(updateJson, () => what switch
        {
            "shorter" => Bytes(Release[..^1]),
            "longer" => Bytes([.. Release, 0]),
            "hash" => Bytes(other),
            "no zip" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "cut" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Broken(Release)) },
            "elsewhere" => Redirect("https://evil.example/bw.zip"),
            _ => Bytes(Release),
        }, CancellationToken.None);
        Assert.Equal(reason, problem);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    // the switch turned off, or the service stopped, half-way
    [Fact]
    public async Task Download_Cancelled_LeavesNothing()
    {
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetch(UpdateJson(TextFor(Release)), () =>
        {
            stop.Cancel();
            return Bytes(Release);
        }, stop.Token));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_FolderThatCannotBeWritten_IsADiskProblem()
    {
        string file = Path.Combine(_dir, "2.2.1");
        Put(file, "in the way");
        Assert.Equal("disk", (await Fetch(UpdateJson(TextFor(Release)), () => Bytes(Release), CancellationToken.None)).Problem);
        Assert.True(File.Exists(file));
        Assert.Throws<ArgumentException>(() => UpdatePackage.FolderOf(" ", V221));
    }

    private async Task<string?> Unpack(byte[] zip, ReleaseManifest? manifest = null)
    {
        string path = Path.Combine(_dir, "bw.zip");
        Put(path, zip);
        return (await UpdatePackage.UnpackAsync(path, manifest ?? Manifest(zip), Pkg, CancellationToken.None))?.Code;
    }

    private string Pkg => Path.Combine(_dir, "pkg");

    [Fact]
    public async Task Unpack_VerifiedZip_ReplacesWhatAKilledRunLeft()
    {
        Directory.CreateDirectory(Pkg);
        Put(Path.Combine(Pkg, "install.ps1"), "half");
        Put(Path.Combine(Pkg, "left.ps1"), "");
        Assert.Null(await Unpack(Release));
        Assert.Equal(["bin", @"bin\BluettiWatcher.exe", "docs", "install.ps1"],
            Directory.GetFileSystemEntries(Pkg, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(Pkg, p)).Order(StringComparer.Ordinal));
        Assert.Equal("exit 0", Text(Path.Combine(Pkg, "install.ps1")));
    }

    [Theory]
    [InlineData("../evil.ps1")]
    [InlineData(@"..\evil.ps1")]
    [InlineData("a/../../evil.ps1")]
    [InlineData("a/.. /evil.ps1")]
    [InlineData("/evil.ps1")]
    [InlineData(@"\\server\share\evil.ps1")]
    [InlineData("C:/evil.ps1")]
    [InlineData("C:evil.ps1")]
    [InlineData("install.ps1:stream")]
    [InlineData("a//evil.ps1")]
    [InlineData("evil.ps1.")]
    [InlineData("a/NUL.txt")]
    [InlineData("com1")]
    [InlineData("INSTALL.ps1")]   // the name of the entry before it
    public async Task Unpack_EntryNameOutsideTheFolder_WritesNothingAtAll(string name)
    {
        Assert.Equal("bad-file", await Unpack(Zip(("install.ps1", "exit 0"), (name, "evil"))));
        Assert.Equal(["bw.zip"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Unpack_ZipThatIsNotTheSignedOne_IsRefused()
    {
        // a good zip of the same size: only the hash tells them apart
        byte[] other = Zip(("install.ps1", "exit 1"), ("bin/BluettiWatcher.exe", "MZ"), ("docs/", ""));
        Assert.Equal(Release.Length, other.Length);
        Assert.Equal("bad-file", await Unpack(other, Manifest(Release)));
        Assert.Equal("bad-file", await Unpack([.. Release, 0], Manifest(Release)));
        Assert.Equal("bad-file", await Unpack("signed, and no zip"u8.ToArray()));
        Assert.False(Directory.Exists(Pkg));
    }

    [Fact]
    public async Task Unpack_TooManyEntriesOrBytes_IsRefused()
    {
        Assert.Equal("bad-file", await Unpack(Zip([.. Enumerable.Range(0, UpdatePackage.MaxEntries + 1).Select(i => ($"{i}", ""))])));
        // an entry that says it is 256 MB and a byte, and one that says it is shorter than it is
        byte[] zip = Zip(("install.ps1", new string('x', 77777)));
        Assert.Equal("bad-file", await Unpack(Declaring(zip, 77777, (uint)UpdatePackage.MaxUnpacked + 1)));
        Assert.Equal("bad-file", await Unpack(Declaring(zip, 77777, 7)));
        Assert.False(Directory.Exists(Pkg));
    }

    private static byte[] Declaring(byte[] zip, uint size, uint declared)
    {
        byte[] z = [.. zip];
        int changed = 0;
        for (int i = 0; i + 4 <= z.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(z.AsSpan(i)) != size) continue;
            BinaryPrimitives.WriteUInt32LittleEndian(z.AsSpan(i), declared);
            changed++;
        }
        Assert.True(changed > 0);
        return z;
    }

    [Fact]
    public async Task Unpack_FolderThatIsNotBesideTheZip_IsNeverDeleted()
    {
        string zip = Path.Combine(_dir, "2.2.1", "bw.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        Put(zip, Release);
        foreach (string folder in new[] { _dir, Path.Combine(_dir, "2.2.1"), Path.Combine(_dir, "other"), Path.GetPathRoot(_dir)!, "pkg" })
            await Assert.ThrowsAsync<ArgumentException>(() => UpdatePackage.UnpackAsync(zip, Manifest(Release), folder, CancellationToken.None));
        Assert.True(File.Exists(zip));
    }
}
