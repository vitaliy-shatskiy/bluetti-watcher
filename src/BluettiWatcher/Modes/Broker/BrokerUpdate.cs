using System.Security.AccessControl;
using BluettiWatcher.Update;

namespace BluettiWatcher.Modes.Broker;

/// <summary>
/// The broker's own copy of the exe replaced by a signed release's (<c>--broker-update</c>, elevated). The release lies in a
/// folder the user can write, so nothing of it is trusted: update.json and the zip are copied into <see cref="Work"/>, which
/// only administrators open, and only those copies are read, checked and unpacked. What a link on the way there led to does
/// not matter: the signature judges the bytes. The user is the policy's, never the one who elevated.
/// </summary>
internal sealed class BrokerUpdate(BrokerPaths paths, Func<SecuredFile?> readPolicy, Func<string, string?> profileOf, Func<Version> installed, IReadOnlyList<string> keys, string workRights = BrokerUpdate.AdminOnly)
{
    /// <summary>
    /// Owner Administrators, full control for them and SYSTEM, nothing for anybody else. An elevated administrator may own what
    /// he creates, and an owner may change the rights from his unelevated programs too: OWNER RIGHTS (OW) takes that away.
    /// </summary>
    internal const string AdminOnly = "O:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;RC;;;OW)";
    private const int Done = 0, Refused = 1, CouldNotRun = 2;
    private const int MaxUpdateJson = 64 * 1024;
    private const int BufferSize = 81920;

    private string Work => Path.Combine(paths.Root, "update");

    /// <summary>The exit code (0 refreshed or current · 1 refused · 2 could not run; the old exe stays after 1 and 2) and its reason.</summary>
    public async Task<(int Exit, string Text)> RunAsync(CancellationToken ct)
    {
        try
        {
            var policy = BrokerCore.LoadPolicy(readPolicy(), out string error);
            if (policy is null) return (CouldNotRun, error);
            if (profileOf(policy.UserSid) is not { } profile) return (CouldNotRun, $"no profile folder of the policy's user {policy.UserSid}");
            var rights = new DirectorySecurity();
            rights.SetSecurityDescriptorSddlForm(workRights);
            var work = new DirectoryInfo(Work);
            work.Create(rights);
            work.SetAccessControl(rights);   // the installer resets the rights of a folder that is there already
            // One update at a time: the open handle decides, and it goes with its process.
            var one = new FileStream(Path.Combine(Work, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            await using (one) return await RefreshAsync(Path.Combine(profile, "AppData", "Local", "bluetti-watcher", "update"), ct);
        }
        // NotSupportedException: the name led to a pipe or a device.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (CouldNotRun, File.Exists(ExeOf(paths))
                ? $"{e.GetType().Name}: {e.Message}"
                : $"the new exe did not take its place and the old one could not be put back ({e.Message}): run install.ps1 -Broker -Apply in an elevated shell");
        }
    }

    private async Task<(int Exit, string Text)> RefreshAsync(string updateDir, CancellationToken ct)
    {
        RemoveOld(paths);
        string copies = Path.Combine(Work, "new");
        try
        {
            if (Directory.Exists(copies)) Directory.Delete(copies, recursive: true);   // of a killed run
            Directory.CreateDirectory(copies);
            if (Newest(updateDir) is not { } source) return (CouldNotRun, $"no downloaded release in {updateDir}");
            string json = Path.Combine(copies, UpdatePackage.UpdateJsonName);
            if (!await CopyJsonAsync(Path.Combine(source, UpdatePackage.UpdateJsonName), json, ct)) return (Refused, "update.json is too large");
            var check = ReleaseSignature.Verify(await File.ReadAllBytesAsync(json, ct), keys);
            if (check.Manifest is not { } manifest) return Problem(check.Problem);
            // Read from the disk, under the lock: another run may have replaced the exe this one was started from.
            var current = ReleaseManifest.Plain(installed());
            if (manifest.Version < current) return (Refused, $"the release {manifest.Version} is older than the broker {current}");
            if (manifest.Version == current) return (Done, $"the broker is {current} already");
            if (File.Exists(OldOf(paths))) return (CouldNotRun, "a run of the exe replaced last is not over: try again in 2 minutes");

            string zip = Path.Combine(copies, manifest.File), pkg = Path.Combine(copies, "pkg");
            var from = OpenSource(Path.Combine(source, manifest.File));
            await using (from)
            {
                if (await UpdatePackage.SaveAsync(from, manifest, zip, ct) is { } bad) return Problem(bad);
            }
            if (await UpdatePackage.UnpackAsync(zip, manifest, pkg, ct) is { } refused) return Problem(refused);
            string exe = Path.Combine(pkg, "bin", "BluettiWatcher.exe");
            if (!File.Exists(exe)) return (Refused, "the release holds no bin\\BluettiWatcher.exe");
            Place(exe);
            return (Done, $"the broker is {manifest.Version} now, it was {current}");
        }
        finally { TryRemove(copies); }
    }

    private static (int Exit, string Text) Problem(PageNote? note) =>
        (note?.Code is UpdateCodes.Disk or UpdateCodes.DownloadFailed ? CouldNotRun : Refused, note?.Text ?? "");

    /// <summary>The folder of the highest version that has an update.json. Its name only orders: the signed text says what the release is.</summary>
    private static string? Newest(string updateDir) => !Directory.Exists(updateDir) ? null : Directory.EnumerateDirectories(updateDir)
        .Where(d => File.Exists(Path.Combine(d, UpdatePackage.UpdateJsonName)))
        .Select(d => (Folder: d, Version: Version.TryParse(Path.GetFileName(d), out var v) ? v : null))
        .Where(r => r.Version is not null)
        .OrderByDescending(r => r.Version)
        .FirstOrDefault().Folder;

    private static FileStream OpenSource(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, useAsync: true);

    /// <summary>False when it is larger than any update.json.</summary>
    private static async Task<bool> CopyJsonAsync(string source, string copy, CancellationToken ct)
    {
        var from = OpenSource(source);
        await using (from)
        {
            byte[] bytes = new byte[MaxUpdateJson + 1];
            int n = await from.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
            if (n > MaxUpdateJson) return false;
            await File.WriteAllBytesAsync(copy, bytes[..n], ct);
            return true;
        }
    }

    /// <summary>The exe on disk beside today's, created with today's owner and rights, then in its place.</summary>
    private void Place(string source)
    {
        string exe = ExeOf(paths), next = NextOf(paths);
        var rights = new FileInfo(exe).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);   // the inherited ones become its own: a new file takes only those
        try
        {
            File.Delete(next);
            using (var from = File.OpenRead(source))
            using (var to = new FileInfo(next).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, BufferSize, FileOptions.None, rights))
            {
                from.CopyTo(to);
                to.Flush(flushToDisk: true);
            }
            Swap(paths);
        }
        finally { File.Delete(next); }
    }

    /// <summary>
    /// A running exe can be renamed, never overwritten. Between the two renames there is no exe under the task's name: a power
    /// cut there needs install.ps1 -Broker -Apply, and /api/health says so (the broker is missing).
    /// </summary>
    internal static void Swap(BrokerPaths paths)
    {
        string exe = ExeOf(paths), old = OldOf(paths);
        File.Move(exe, old);
        try { File.Move(NextOf(paths), exe); }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>The exe replaced last, once nothing runs from it; kept while no exe stands in its place.</summary>
    internal static void RemoveOld(BrokerPaths paths)
    {
        if (!File.Exists(ExeOf(paths))) return;
        try { File.Delete(OldOf(paths)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _ = e; /* it still runs: the next run deletes it */ }
    }

    private static void TryRemove(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _ = e; /* the next run replaces it */ }
    }

    internal static string ExeOf(BrokerPaths paths) => Path.Combine(paths.Root, "bin", "BluettiWatcher.exe");
    internal static string OldOf(BrokerPaths paths) => ExeOf(paths) + ".old";
    /// <summary>Not the installer's <c>.new</c>: an update and an installer at once never write one file.</summary>
    internal static string NextOf(BrokerPaths paths) => ExeOf(paths) + ".update";
}
