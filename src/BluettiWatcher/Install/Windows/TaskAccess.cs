using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Install.Windows;

/// <summary>The access list of the logon task and of the wake task: Administrators, SYSTEM and the user, full control.</summary>
internal static partial class TaskAccess
{
    private const int AccessDenied = 5;   // ERROR_ACCESS_DENIED
    private const string InheritOnly = "IO";

    private const long GenericAll = 0x10000000;
    /// <summary>Full control as Windows writes it back at the least (it writes 0x1f01ff and 0x1f019f).</summary>
    private const long AllRights = 0x1F019F;
    private const long ReadOnly = 0x80120089;

    private static readonly IReadOnlyList<string> Required = ["BA", "SY", "owner"];

    /// <summary>The list to register a task with.</summary>
    public static string FullControl(string userSid) => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{userSid})";

    /// <summary>The one rule for "full control" of a task, over the rights an account has.</summary>
    private static bool IsFull(long mask) => (mask & GenericAll) != 0 || (mask & AllRights) == AllRights;

    /// <summary>
    /// Whether an access list gives these accounts together full control; it is read, never tried. A deny entry for one of
    /// them is no full control, whatever it denies.
    /// </summary>
    public static bool HasFullControl(string sddl, IReadOnlySet<string> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (new RawSecurityDescriptor(sddl).DiscretionaryAcl is not { } list) return false;
        long mask = 0;
        foreach (var entry in list.OfType<CommonAce>())
        {
            if (!accounts.Contains(entry.SecurityIdentifier.Value) || entry.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) continue;
            if (entry.AceQualifier == AceQualifier.AccessDenied) return false;
            if (entry.AceQualifier == AceQualifier.AccessAllowed) mask |= unchecked((uint)entry.AccessMask);
        }
        return IsFull(mask);
    }

    /// <summary>
    /// Whether this process may change a task with that access list. A task registered from an elevated process lets the user
    /// only read and start it; an administrator's elevated process may change it.
    /// </summary>
    public static bool MayChange(string sddl) => HasFullControl(sddl, CurrentUser.Accounts());

    public static bool IsAccessDenied(Win32Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.NativeErrorCode == AccessDenied;
    }

    /// <summary>Null when the list read back gives those three full control and others reading at most; else why not.</summary>
    /// <remarks>
    /// A whitelist over every entry, which names the one it refuses: an allow entry for one of the three, or one that only
    /// grants reading. Any other type is refused, a deny too: one against the three would keep the service from disarming
    /// the wake. An inherit-only entry applies to no task, so it never counts as full control.
    /// </remarks>
    public static string? Problem(string sddl, string userSid)
    {
        var list = ListPattern().Match(sddl.Trim());
        if (!list.Success) return $"not an access list that can be read ({sddl})";
        var full = new HashSet<string>(StringComparer.Ordinal);
        string entries = list.Groups["entries"].Value;
        foreach (string entry in entries.Length == 0 ? [] : entries[1..^1].Split(")("))
        {
            if (EntryProblem(entry, userSid, full) is { } problem) return $"{problem} ({entry})";
        }
        string[] missing = [.. Required.Where(who => !full.Contains(who))];
        return missing.Length == 0 ? null : $"no full control for {string.Join(", ", missing)} in {sddl}";
    }

    /// <summary>Gives the user full control of a registered task and reads it back; null when it has it, else why not. Never throws.</summary>
    public static string? Grant(IScheduledTasks tasks, string name, string userSid)
    {
        try
        {
            if (tasks.Read(name) is not { } task) return $"there is no task '{name}'";
            if (Problem(task.Sddl, userSid) is null) return null;
            tasks.SetSecurity(name, FullControl(userSid));
            return Problem(tasks.Read(name)?.Sddl ?? "", userSid) is { } left ? $"the user has no full control of the task '{name}' ({left})" : null;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return $"the user has no full control of the task '{name}': {Why(e, name)}"; }
    }

    /// <summary>A failed call on a task in words; access denied carries what the user can do about it.</summary>
    public static string Why(Exception e, string name) => e is Win32Exception refused && IsAccessDenied(refused)
        ? $"{e.Message}: the task was created with administrator rights. Delete '{name}' in Windows' Task Scheduler, opened as administrator, then install Bluetti Watcher again"
        : e.Message;

    private static string? EntryProblem(string entry, string userSid, HashSet<string> full)
    {
        if (entry.Split(';') is not [var type, var flagText, var rights, var guid, var inheritedGuid, var account]) return "a malformed entry";
        if (type is not "A") return $"an entry of type {type}";
        if (guid.Length + inheritedGuid.Length > 0) return "an object entry";
        if (Pairs(flagText) is not { } flags || flags.Any(f => f is not ("ID" or InheritOnly or "CI" or "OI" or "NP"))) return $"flags {flagText}";
        if (MaskOf(rights) is not { } mask) return $"rights {rights}";
        if (OwnerOf(account, userSid) is not { } who) return (mask & ~ReadOnly) == 0 ? null : $"{account} may {rights}";
        if (IsFull(mask) && !flags.Contains(InheritOnly)) full.Add(who);
        return null;
    }

    /// <summary>By the SID, as Windows writes some accounts as an alias: the built-in Administrator, who can be the user, is LA.</summary>
    private static string? OwnerOf(string account, string userSid) => SidOf(account) switch
    {
        { } sid when string.Equals(sid, userSid, StringComparison.Ordinal) => "owner",
        "S-1-5-32-544" => "BA",
        "S-1-5-18" => "SY",
        _ => null,
    };

    private static string? SidOf(string account)
    {
        try { return new SecurityIdentifier(account).Value; }
        catch (ArgumentException) { return null; }   // neither a SID nor an alias
    }

    private static long? MaskOf(string rights)
    {
        const string hex = "0x";
        const int hexDigits = 8;   // 32 bits
        if (rights.StartsWith(hex, StringComparison.Ordinal))
            return rights.Length <= hex.Length + hexDigits && long.TryParse(rights.AsSpan(hex.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long value) ? value : null;
        if (Pairs(rights) is not { Count: > 0 } codes) return null;
        long mask = 0;
        foreach (string code in codes)
        {
            if (RightOf(code) is not { } right) return null;
            mask |= right;
        }
        return mask;
    }

    /// <summary>The rights sddl.h names that an access list of a task may hold; case counts.</summary>
    private static long? RightOf(string code) => code switch
    {
        "FA" => 0x1F01FF,
        "FR" => 0x120089,
        "FW" => 0x120116,
        "FX" => 0x1200A0,
        "GA" => GenericAll,
        "GR" => 0x80000000,
        "GW" => 0x40000000,
        "GX" => 0x20000000,
        "RC" => 0x20000,
        "SD" => 0x10000,
        "WD" => 0x40000,
        "WO" => 0x80000,
        _ => null,
    };

    /// <summary>The two-letter codes of a text without separators; null when it does not divide into them.</summary>
    private static List<string>? Pairs(string text) => text.Length % 2 != 0 ? null : [.. text.Chunk(2).Select(pair => new string(pair))];

    // O: and G: (a SID or an alias), D: with its flags and entries, then an S: that is never read.
    [GeneratedRegex(@"^(?:O:(?:S-[0-9-]+|[A-Z]{2}))?(?:G:(?:S-[0-9-]+|[A-Z]{2}))?D:[A-Z]*(?<entries>(?:\([^()]*\))*)(?:S:.*)?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex ListPattern();
}
