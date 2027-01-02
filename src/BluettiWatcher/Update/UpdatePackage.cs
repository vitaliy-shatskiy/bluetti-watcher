using System.Buffers;
using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Security.Cryptography;

namespace BluettiWatcher.Update;

/// <summary>
/// A release on disk: a folder of its version with the zip and its update.json, unpacked into a folder beside them. No byte
/// is unpacked before the size and the hash passed; every file is flushed to disk, so a power cut right after leaves no empty
/// script. A folder left by a killed run proves nothing: it is replaced.
/// </summary>
internal static class UpdatePackage
{
    public const string UpdateJsonName = "update.json";
    /// <summary>Bounds of an unpacked release, far above a real one (some 15 files).</summary>
    internal const long MaxUnpacked = 256L * 1024 * 1024;
    internal const int MaxEntries = 1000;
    private const int BufferSize = 81920;

    private static readonly SearchValues<char> NotInName = SearchValues.Create([.. Path.GetInvalidFileNameChars()]);

    /// <summary>The folder of a release under <paramref name="updateDir"/> (<c>update\</c> of the data directory).</summary>
    public static string FolderOf(string updateDir, Version version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(updateDir);
        ArgumentNullException.ThrowIfNull(version);
        return Path.Combine(updateDir, version.ToString());
    }

    public static string ZipOf(string updateDir, ReleaseManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return Path.Combine(FolderOf(updateDir, manifest.Version), manifest.File);
    }

    /// <summary>
    /// Downloads the release into a fresh <see cref="FolderOf"/>, update.json last. Null when the verified zip is there, else
    /// why not, and nothing is left. Not to be called while the update task may still run from that folder.
    /// </summary>
    public static async Task<PageNote?> DownloadAsync(UpdateFeed feed, FeedAnswer.Found release, string updateDir, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(release);
        string folder = FolderOf(updateDir, release.Manifest.Version);
        bool done = false;
        try
        {
            Remove(folder);
            Directory.CreateDirectory(folder);
            var problem = await feed.DownloadAsync(release.Manifest, ZipOf(updateDir, release.Manifest), ct);
            if (problem is not null) return problem;
            await WriteAsync(Path.Combine(folder, UpdateJsonName), release.UpdateJson, ct);
            done = true;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DiskProblem(e); }
        finally { if (!done) TryRemove(folder); }
    }

    /// <summary>Writes a download to <paramref name="path"/>, never past the signed size, and checks its hash. Null when it is the signed file.</summary>
    internal static async Task<PageNote?> SaveAsync(Stream download, ReleaseManifest manifest, string path, CancellationToken ct)
    {
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var file = Create(path);
            await using (file)
            {
                byte[] buffer = new byte[BufferSize];
                long total = 0;
                while (true)
                {
                    int n;
                    // A failure of the network, not of the disk.
                    try { n = await download.ReadAsync(buffer, ct); }
                    catch (IOException e) { return DownloadFailed(e.Message); }
                    if (n == 0) break;
                    total += n;
                    if (total > manifest.Size) return BadFile("the zip is larger than the signed size");
                    hash.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                if (total != manifest.Size) return BadFile("the zip is smaller than the signed size");
                if (!Matches(hash.GetHashAndReset(), manifest)) return BadFile("the zip's hash is not the signed one");
                ToDisk(file);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DiskProblem(e); }
    }

    /// <summary>
    /// Unpacks <paramref name="zip"/> into <paramref name="folder"/>, a folder beside it, replacing what is there. Null when
    /// every file is on disk, else why not, and the folder is gone. The bytes unpacked are the bytes checked: one handle,
    /// which lets nobody write.
    /// </summary>
    public static async Task<PageNote?> UnpackAsync(string zip, ReleaseManifest manifest, string folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        // The folder is deleted whole: only a sibling of the zip, never one that holds it or lies elsewhere.
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)), Path.GetDirectoryName(Path.GetFullPath(zip)), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("a release is unpacked beside its zip", nameof(folder));
        bool done = false;
        try
        {
            Remove(folder);
            var file = OpenRead(zip);
            await using (file)
            {
                if (await NotSignedAsync(file, manifest, ct) is { } other) return BadFile(other);
                using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
                if (Refusal(archive.Entries) is { } why) return BadFile(why);
                Directory.CreateDirectory(folder);
                foreach (var entry in archive.Entries)
                {
                    if (!await ExtractAsync(entry, folder, ct)) return BadFile("an entry of the zip is larger than it says");
                }
            }
            done = true;
            return null;
        }
        catch (InvalidDataException) { return BadFile("the zip cannot be read"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DiskProblem(e); }
        finally { if (!done) TryRemove(folder); }
    }

    /// <summary>
    /// Compares every file of an unpacked release with its signed zip; null = they are the same and there is no other file (a
    /// library beside the exe would be loaded by it), else the difference. Throws IOException, UnauthorizedAccessException and
    /// <see cref="InvalidDataException"/>.
    /// </summary>
    public static async Task<string?> DifferenceAsync(string zip, ReleaseManifest manifest, string folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var file = OpenRead(zip);
        await using (file)
        {
            if (await NotSignedAsync(file, manifest, ct) is { } other) return other;
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var signed = archive.Entries.Select(e => (Name: e.FullName.Replace('\\', '/'), Entry: e)).Where(e => !e.Name.EndsWith('/'))
                .ToDictionary(e => e.Name, e => e.Entry, StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(folder, path).Replace('\\', '/');
                if (!signed.Remove(name, out var entry) || !await HoldsAsync(path, entry, ct)) return $"{name} of the unpacked release is not the signed one";
            }
            return signed.Count > 0 ? $"the unpacked release has no {signed.Keys.First()}" : null;
        }
    }

    private static async Task<bool> HoldsAsync(string path, ZipArchiveEntry entry, CancellationToken ct)
    {
        var file = OpenRead(path);
        await using (file)
        {
            if (file.Length != entry.Length) return false;
            byte[] hash = await SHA256.HashDataAsync(file, ct);
            var source = await entry.OpenAsync(ct);
            await using (source)
            {
                byte[] signed = await SHA256.HashDataAsync(source, ct);
                return hash.AsSpan().SequenceEqual(signed);
            }
        }
    }

    /// <summary>Why the open zip is not the signed one; null = it is, and it stands at its start.</summary>
    private static async Task<string?> NotSignedAsync(FileStream zip, ReleaseManifest manifest, CancellationToken ct)
    {
        if (zip.Length != manifest.Size) return "the zip has not the signed size";
        if (!Matches(await SHA256.HashDataAsync(zip, ct), manifest)) return "the zip's hash is not the signed one";
        zip.Position = 0;
        return null;
    }

    /// <summary>A handle that lets nobody write.</summary>
    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);

    internal static PageNote DownloadFailed(string why) => new(UpdateCodes.DownloadFailed, $"the download failed: {why}");

    private static PageNote BadFile(string text) => new(UpdateCodes.BadFile, text);

    private static PageNote DiskProblem(Exception e) => new(UpdateCodes.Disk, $"the update's files cannot be written or read ({e.GetType().Name})");

    private static bool Matches(byte[] hash, ReleaseManifest manifest) => string.Equals(Convert.ToHexStringLower(hash), manifest.Sha256, StringComparison.Ordinal);

    /// <summary>Why the zip is not unpacked, judged by every entry before the first is written; null = all are files and folders inside it.</summary>
    private static string? Refusal(ReadOnlyCollection<ZipArchiveEntry> entries)
    {
        if (entries.Count > MaxEntries) return "the zip has too many entries";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long left = MaxUnpacked;
        foreach (var entry in entries)
        {
            // Some packers write "\" between the names.
            string name = entry.FullName.Replace('\\', '/');
            if (!Inside(name) || !seen.Add(name)) return "the zip has an entry whose name is refused";
            if (entry.Length < 0 || entry.Length > left) return "the zip unpacks to too much";
            left -= entry.Length;
        }
        return null;
    }

    /// <summary>A relative path of plain names, "/" between them and at the end of a folder's: no "..", root, drive, stream or device.</summary>
    private static bool Inside(string name) => (name.EndsWith('/') ? name[..^1] : name).Split('/').All(IsPlainName);

    /// <summary>Windows drops a dot or a space at the end of a name (".." is caught by it) and opens a device for a device's name.</summary>
    private static bool IsPlainName(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && !part.AsSpan().ContainsAny(NotInName) && !IsDevice(part.Split('.')[0].TrimEnd());

    private static bool IsDevice(string stem) => stem.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
        or ['C', 'O', 'M', _] or ['L', 'P', 'T', _];

    /// <summary>False when the entry gives more bytes than it declared.</summary>
    private static async Task<bool> ExtractAsync(ZipArchiveEntry entry, string folder, CancellationToken ct)
    {
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar, path = Path.GetFullPath(Path.Combine(root, entry.FullName));
        if (!path.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("an entry outside the folder");   // Refusal has seen to it already
        if (Path.EndsInDirectorySeparator(path))
        {
            Directory.CreateDirectory(path);
            return true;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);   // the folder at least
        var source = await entry.OpenAsync(ct);
        await using (source)
        {
            var file = Create(path);
            await using (file)
            {
                byte[] buffer = new byte[BufferSize];
                long left = entry.Length;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    left -= n;
                    if (left < 0) return false;
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                ToDisk(file);
            }
        }
        return true;
    }

    private static FileStream Create(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

    /// <summary>Past the cache of Windows: there is no asynchronous call for it.</summary>
    private static void ToDisk(FileStream file) => file.Flush(flushToDisk: true);

    private static async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        var file = Create(path);
        await using (file)
        {
            await file.WriteAsync(bytes, ct);
            ToDisk(file);
        }
    }

    private static void Remove(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>What cannot be removed now is replaced by the next run and trusted by none.</summary>
    internal static void TryRemove(string folder)
    {
        try { Remove(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
