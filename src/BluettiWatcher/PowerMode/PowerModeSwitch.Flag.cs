using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace BluettiWatcher.PowerMode;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class PowerModeSwitch
{
    private const int WriteTries = 10;

    private const string StationSource = "station";
    private const string UntilKey = "until";

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex SincePattern();

    [GeneratedRegex(@"^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex GuidPattern();

    private static bool Truthy(double? w) => w is { } v && v != 0;

    // ---- the flag folder's ACL ---------------------------------------------------------------------------------------

    private enum Presence { Present, Absent, Unknown }

    private static Presence Probe(string path)
    {
        try { _ = File.GetAttributes(path); return Presence.Present; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { Skip(e); return Presence.Absent; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Skip(e); return Presence.Unknown; }
    }

    /// <summary>
    /// "" = one item of the flag (the folder or power-mode.json) is the user's, else the reason. Never changes anything: not a
    /// reparse point, owned by the user, Administrators or SYSTEM, the folder protected, the user holding Modify (on the
    /// folder: for its files too), every other allow entry SYSTEM, Administrators or an extra reader without write.
    /// </summary>
    private string AclReason(string path, bool isDir)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return $"{path} cannot be read ({e.Message})"; }
        if ((attributes & FileAttributes.ReparsePoint) != FileAttributes.None) return $"{path} is a reparse point (a junction or a link)";
        FileSystemSecurity acl;
        try
        {
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access;
            acl = isDir ? new DirectoryInfo(path).GetAccessControl(sections) : new FileInfo(path).GetAccessControl(sections);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SystemException) { return $"the ACL of {path} cannot be read ({e.Message})"; }
        string me = MeSid();
        string owner = OwnerOf(acl);
        if (!string.Equals(owner, me, StringComparison.Ordinal) && !string.Equals(owner, AdministratorsSid, StringComparison.Ordinal) && !string.Equals(owner, SystemSid, StringComparison.Ordinal)) return $"{path} is owned by {owner} (only the user, Administrators or SYSTEM may own it)";
        if (isDir && !acl.AreAccessRulesProtected) return "it inherits its ACL (inheritance must be off)";
        return AllowEntriesReason(acl, isDir, me);
    }

    /// <summary>"" = the allow entries are the user's Modify plus SYSTEM, Administrators and the extra readers' read, else the reason.</summary>
    private string AllowEntriesReason(FileSystemSecurity acl, bool isDir, string me)
    {
        var readers = ExtraReaderSids();
        bool userOk = false;
        foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (r.AccessControlType != AccessControlType.Allow) continue;
            string sid = r.IdentityReference.Value;
            if (sid is SystemSid or AdministratorsSid) continue;
            if (string.Equals(sid, me, StringComparison.Ordinal))
            {
                if (UserHoldsModify(r, isDir)) userOk = true;
                continue;
            }
            if (OtherAllowReason(r, sid, readers) is { Length: > 0 } why) return why;
        }
        return userOk ? "" : $"the user {me} holds no Modify there";
    }

    /// <summary>The user's entry grants Modify and, on the folder, reaches the files in it.</summary>
    private static bool UserHoldsModify(FileSystemAccessRule r, bool isDir)
    {
        const long modify = (long)FileSystemRights.Modify;
        long rights = (int)r.FileSystemRights;
        bool reaches = !isDir || ((r.InheritanceFlags & InheritanceFlags.ObjectInherit) != InheritanceFlags.None && r.PropagationFlags == PropagationFlags.None);
        return (rights & modify) == modify && reaches;
    }

    /// <summary>An allow entry of anyone but the user, SYSTEM and Administrators: "" = an extra reader without write, else the reason.</summary>
    private static string OtherAllowReason(FileSystemAccessRule r, string sid, List<string> readers)
    {
        // WriteData, AppendData, WriteExtendedAttributes, DeleteSubdirectoriesAndFiles, WriteAttributes, Delete,
        // ChangePermissions, TakeOwnership, GenericAll, GenericWrite
        const long write = 0x2 | 0x4 | 0x10 | 0x40 | 0x100 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000;
        if (!readers.Contains(sid)) return $"{sid} has rights there (only the user, SYSTEM, Administrators and the extra readers' read may)";
        long rights = (int)r.FileSystemRights;
        return (rights & write) != 0 ? $"the extra reader {sid} may write there" : "";
    }

    private static string OwnerOf(FileSystemSecurity acl)
    {
        try { return acl.GetOwner(typeof(SecurityIdentifier))?.Value ?? ""; }
        catch (Exception e) when (e is IdentityNotMappedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { Skip(e); return ""; }
    }

    /// <summary>"" = the flag folder and the flag file in it (when there) are the user's, else the reason.</summary>
    private string FlagDirAclReason(string dir)
    {
        string why = AclReason(dir, true);
        if (why.Length > 0) return why;
        string file = Path.Combine(dir, Path.GetFileName(DefaultFlagPath));
        return Probe(file) == Presence.Present ? AclReason(file, false) : "";   // a dangling link too
    }

    /// <summary>
    /// Before a write: the flag's directory exists, or - the configured flag only - is created by the user with its own ACL
    /// (the user Modify, SYSTEM and Administrators Full control, protected). An existing configured folder is checked, never
    /// changed. Throws 'directory missing' / 'not the user's'.
    /// </summary>
    private void InitFlagDir(string flagPath)
    {
        string full = Path.GetFullPath(flagPath);
        string dir = Path.GetDirectoryName(full) ?? full;
        bool isDefault = string.Equals(full, DefaultFlagPath, StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(dir))
        {
            if (isDefault && FlagDirAclReason(dir) is { Length: > 0 } why && !RepairInheritedFlagDir(dir))
                throw new InvalidOperationException($"the flag folder {dir} is not the user's: {why}; nothing written (fix the ACL by hand)");
            return;
        }
        if (!isDefault) throw new InvalidOperationException($"directory missing: {dir}");
        // Created WITH the ACL, so the folder is never open under the inherited one, not even for a moment.
        new DirectoryInfo(dir).Create(FlagDirSecurity(dir));
    }

    /// <summary>The flag folder's own ACL: the user Modify, SYSTEM and Administrators Full control, nothing inherited.</summary>
    private DirectorySecurity FlagDirSecurity(string dir)
    {
        var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("the user's SID cannot be read");
        if (me.Value is SystemSid or "S-1-5-19" or "S-1-5-20" || ExtraReaderSids().Contains(me.Value))
            throw new InvalidOperationException($"the flag folder {dir} is created by the user only, not by {me.Value}");
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(SystemSid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(AdministratorsSid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
        return sec;
    }

    /// <summary>
    /// The default flag folder left inheriting its ACL (an older install created it before the first flag write) gets the
    /// flag's own ACL when it is the user's to fix: the user owns it, or it is empty. Anything else - a link, a folder
    /// holding someone else's files - stays refused. true = repaired and it now passes the check.
    /// </summary>
    private bool RepairInheritedFlagDir(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if ((info.Attributes & FileAttributes.ReparsePoint) != FileAttributes.None) return false;
            var acl = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            if (acl.AreAccessRulesProtected) return false;
            if (!string.Equals(OwnerOf(acl), MeSid(), StringComparison.Ordinal) && info.EnumerateFileSystemInfos().Any()) return false;
            info.SetAccessControl(FlagDirSecurity(dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
        {
            Skip(e);
            return false;
        }
        return FlagDirAclReason(dir).Length == 0;
    }

    // ---- the writers' lock -----------------------------------------------------------------------------------------------

    /// <summary>The writers' lock, held: released and closed on dispose.</summary>
    private sealed class FlagLock(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    /// <summary>
    /// One writer at a time across processes (the PowerShell scripts, other tools, the watcher): POWER_MODE_MUTEX, held by
    /// this thread · null = not taken, <paramref name="error"/> says why.
    /// </summary>
    private FlagLock? TryEnterLock(out string error, int timeoutMs = 10000)
    {
        error = "";
        Mutex? m = null;
        try
        {
            m = new Mutex(false, MutexName);
            bool owned;
            try { owned = m.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { owned = true; }   // a writer that died: ours now
            if (owned)
            {
                var held = new FlagLock(m);
                m = null;
                return held;
            }
            error = $"another writer holds the power-mode flag lock ({Num(timeoutMs / 1000)} s)";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or WaitHandleCannotBeOpenedException)
        {
            error = e.Message;
            return null;
        }
        finally { m?.Dispose(); }
    }

    // ---- read --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The flag: a missing file = normal · null = the file is there and cannot be trusted. The configured flag is read only
    /// while its folder is the user's.
    /// </summary>
    internal PmFlag? ReadFlag(string path)
    {
        var flag = new PmFlag();
        if (path.Length > 0 && IsDefaultFlag(path))
        {
            if (Probe(path) == Presence.Unknown) return null;
            string flagDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            if ((Directory.Exists(flagDir) || File.Exists(flagDir)) && FlagDirAclReason(flagDir).Length > 0) return null;
        }
        if (!File.Exists(path) && !Directory.Exists(path)) return flag;
        string text;
        try { text = ReadText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Skip(e); return null; }
        return ParseFlag(text, flag, DateTimeOffset.Now);
    }

    private static bool TryTime(object? value, out string text, out DateTimeOffset at)
    {
        text = value as string ?? "";
        at = default;
        return value is string s && RegexTimeout.Matches(SincePattern(), s) && DateTimeOffset.TryParse(s, Inv, System.Globalization.DateTimeStyles.None, out at);
    }

    /// <summary>The flag text as Read-PowerModeFlag reads it into <paramref name="flag"/>; null = not a valid flag.</summary>
    internal static PmFlag? ParseFlag(string text, PmFlag flag, DateTimeOffset now)
    {
        var j = ParseObject(text);
        if (j is null) return null;
        if (Get(j, "mode") is not string mode || Get(j, "since") is not string) return null;
        if (mode is not ("emergency" or "normal" or "eco")) return null;
        if (!TryTime(Get(j, "since"), out var since, out var at)) return null;
        flag.Mode = mode;
        flag.Raw = mode;
        flag.Since = since;
        flag.RawSince = since;
        flag.At = at;
        ParseOptionalFields(j, flag);
        if (!string.Equals(mode, "eco", StringComparison.Ordinal)) return flag;
        return ParseEcoEnd(j, flag, now);
    }

    /// <summary>The fields a valid flag may leave out, each taken only when it is valid itself.</summary>
    private static void ParseOptionalFields(Dictionary<string, object?> j, PmFlag flag)
    {
        if (Get(j, "prevPlan") is string pp && RegexTimeout.Matches(GuidPattern(), pp)) flag.PrevPlan = pp.ToLowerInvariant();
        if (Get(j, "prevGpuLimitW") is double prevW && prevW > 0)
        {
            flag.PrevGpuLimitW = prevW;
            if (Get(j, "gpuCapW") is double capW && capW > 0) flag.GpuCapW = capW;
        }
        if (Get(j, "source") is StationSource) flag.Source = StationSource;
        if (Get(j, "by") is string by && by is "manual" or StationSource) flag.By = by;
        if (ParseBattery(Get(j, "battery")) is { } battery) flag.Battery = battery;
        if (ParseReplaced(Get(j, "replaced")) is { } replaced) flag.Replaced = replaced;
    }

    /// <summary>The flag's <c>battery</c> object · null = absent or not valid (the flag stays valid without it).</summary>
    private static PmBattery? ParseBattery(object? value)
    {
        if (value is Dictionary<string, object?> b && Get(b, "soc") is double soc && soc >= 0 && soc <= 100
            && Get(b, "at") is string batAtText && RegexTimeout.Matches(SincePattern(), batAtText)
            && Get(b, "level") is string level && level is "ok" or "low" or "critical" or "hibernating"
            && TryTime(batAtText, out _, out var batAt))
        {
            return new PmBattery
            {
                Soc = soc, At = batAtText, AtAt = batAt, Level = level,
                Mains = Get(b, "mains") as bool?, HibernateAt = Get(b, "hibernateAt") as double?,
            };
        }
        return null;
    }

    /// <summary>The flag's <c>replaced</c> object (the user's eco under the station's emergency) · null = absent or not valid.</summary>
    private static PmReplaced? ParseReplaced(object? value)
    {
        if (value is Dictionary<string, object?> r && Get(r, "since") is string rSince && RegexTimeout.Matches(SincePattern(), rSince)
            && TryTime(Get(r, UntilKey), out var rUntil, out var rUntilAt))
        {
            return new PmReplaced(rSince, rUntil, rUntilAt);
        }
        return null;
    }

    /// <summary>An eco flag's end: its <c>until</c>, and normal since then once it has passed · null = not a valid flag.</summary>
    private static PmFlag? ParseEcoEnd(Dictionary<string, object?> j, PmFlag flag, DateTimeOffset now)
    {
        // An eco the station set lasts while mains is off: no `until`, nothing to expire.
        if (Get(j, UntilKey) is null && string.Equals(flag.Source, StationSource, StringComparison.Ordinal)) return flag;
        if (Get(j, UntilKey) is not string || !TryTime(Get(j, UntilKey), out var untilText, out var untilAt)) return null;
        flag.Until = untilText;
        flag.UntilAt = untilAt;
        // Past `until` the flag is normal since that instant: no process has to be alive to switch it.
        if (now >= untilAt)
        {
            flag.Mode = "normal";
            flag.Since = untilText;
            flag.At = untilAt;
            flag.Expired = true;
        }
        return flag;
    }

    // ---- write -------------------------------------------------------------------------------------------------------

    private static string FormatBattery(PmBattery b)
    {
        string mains = b.Mains switch
        {
            true => ", \"mains\": true",
            false => ", \"mains\": false",
            null => "",
        };
        string hib = b.HibernateAt is { } h ? $", \"hibernateAt\": {Watts(h)}" : "";
        return $"{{ \"soc\": {Watts(b.Soc)}, \"at\": \"{b.At}\", \"level\": \"{b.Level}\"{mains}{hib} }}";
    }

    /// <summary>The fields of a flag as the text between its braces; an empty field is left out, <c>source</c> only for the station.</summary>
    internal static string FormatFields(string mode, string since, string until, string source, string by, string prevPlan,
        double? prevGpuLimitW, double? gpuCapW, PmReplaced? replaced, PmBattery? battery)
    {
        var parts = new List<string> { $"\"mode\": \"{mode}\"", $"\"since\": \"{since}\"" };
        if (until.Length > 0) parts.Add($"\"until\": \"{until}\"");
        if (string.Equals(source, StationSource, StringComparison.Ordinal)) parts.Add("\"source\": \"station\"");
        if (by.Length > 0) parts.Add($"\"by\": \"{by}\"");
        if (prevPlan.Length > 0) parts.Add($"\"prevPlan\": \"{prevPlan}\"");
        if (Truthy(prevGpuLimitW))
        {
            parts.Add($"\"prevGpuLimitW\": {Watts(prevGpuLimitW!.Value)}");
            if (Truthy(gpuCapW)) parts.Add($"\"gpuCapW\": {Watts(gpuCapW!.Value)}");
        }
        if (replaced is not null) parts.Add($"\"replaced\": {{ \"mode\": \"eco\", \"since\": \"{replaced.Since}\", \"until\": \"{replaced.Until}\" }}");
        if (battery is not null) parts.Add($"\"battery\": {FormatBattery(battery)}");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// Writes the flag: a temp file in its directory moved over it (atomic, LF, no BOM), retried for under a second while a
    /// reader holds it open. The caller holds the lock.
    /// </summary>
    private PmFlag WriteFlag(string path, PmWrite f)
    {
        var now = DateTimeOffset.Now;
        string since = Iso(now);
        if (f.Since.Length > 0)
        {
            since = f.Since;
            now = DateTimeOffset.Parse(f.Since, Inv);
        }
        string untilText = f.Until;
        if (f.UntilAt is { } ua && untilText.Length == 0) untilText = Iso(ua);
        InitFlagDir(path);
        string text = "{ " + FormatFields(f.Mode, since, untilText, f.Source, f.By, f.PrevPlan, f.PrevGpuLimitW, f.GpuCapW, f.Replaced, f.Battery) + " }\n";
        ReplaceFile(path, text, (tmp, target) => File.Move(tmp, target, true), "the flag file could not be replaced in 10 tries (held open by another process?): ");
        return new PmFlag
        {
            Mode = f.Mode, Raw = f.Mode, Since = since, RawSince = since, At = now, Until = untilText, UntilAt = f.UntilAt,
            PrevPlan = f.PrevPlan, Source = string.Equals(f.Source, StationSource, StringComparison.Ordinal) ? StationSource : "manual", By = f.By, Replaced = f.Replaced,
            Battery = f.Battery, PrevGpuLimitW = f.PrevGpuLimitW, GpuCapW = f.GpuCapW,
        };
    }

    private static void ReplaceFile(string path, string text, Action<string, string> move, string failure)
    {
        string tmp = $"{path}.{Num(Environment.ProcessId)}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            string last = "";
            for (int attempt = 1; attempt <= WriteTries; attempt++)
            {
                try
                {
                    move(tmp, path);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    last = e.Message;
                    if (attempt < WriteTries) Thread.Sleep(100);
                }
            }
            throw new IOException(failure + last);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    // ---- the status line ------------------------------------------------------------------------------------------------

    private string StatusLine(PmFlag flag)
    {
        if (string.Equals(flag.Mode, "emergency", StringComparison.Ordinal))
        {
            string over = flag.Replaced is { } r && r.UntilAt > DateTimeOffset.Now ? $" (over the user's eco until {FormatTime(r.UntilAt)})" : "";
            return $"power mode: EMERGENCY since {FormatTime(flag.At!.Value)}{over}";
        }
        if (string.Equals(flag.Mode, "eco", StringComparison.Ordinal) && flag.UntilAt is null) return $"power mode: ECO since {FormatTime(flag.At!.Value)} while mains is off (station; everything else as usual)";
        if (string.Equals(flag.Mode, "eco", StringComparison.Ordinal)) return $"power mode: ECO since {FormatTime(flag.At!.Value)} until {FormatTime(flag.UntilAt!.Value)} (everything else as usual)";
        if (flag.Expired) return $"power mode: normal (eco ended {FormatTime(flag.At!.Value)})";
        return "power mode: normal";
    }

    /// <summary>The status line, or - when the local time cannot be formatted - the raw since plus a warn: line. Never throws.</summary>
    private List<string> StatusLines(PmFlag flag, string suffix = "")
    {
        try { return [StatusLine(flag) + suffix]; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return [RawStatusLine(flag) + suffix, $"warn: local time unavailable ({e.Message})"];
        }
    }

    /// <summary>The status line with the flag's own since and until text, for when the local time cannot be formatted.</summary>
    private static string RawStatusLine(PmFlag flag)
    {
        if (string.Equals(flag.Mode, "emergency", StringComparison.Ordinal)) return $"power mode: EMERGENCY since {flag.Since}";
        if (string.Equals(flag.Mode, "eco", StringComparison.Ordinal)) return $"power mode: ECO since {flag.Since}{(flag.Until.Length > 0 ? $" until {flag.Until}" : "")}";
        if (flag.Expired) return $"power mode: normal (eco ended {flag.Since})";
        return "power mode: normal";
    }
}
