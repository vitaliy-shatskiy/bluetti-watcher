using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Install.Windows;

/// <summary>The access list of the logon task and of the wake task: Administrators, SYSTEM and the user, full control.</summary>
internal static partial class TaskAccess
{
    private const int AccessDenied = 5;
    private const string InheritOnly = "IO";

    private const long GenericAll = 0x10000000;
    /// <summary>Full control as Windows writes it back at the least (it writes 0x1f01ff and 0x1f019f).</summary>
    private const long AllRights = 0x1F019F;
    private const long ReadOnly = 0x80120089;

    private static readonly IReadOnlyList<string> Required = ["BA", "SY", "owner"];

    /// <summary>The list to register a task with.</summary>
    public static string FullControl(string userSid) => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{userSid})";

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
    public static string Why(Exception e, string name) => e is Win32Exception { NativeErrorCode: AccessDenied }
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
        bool isFull = (mask & GenericAll) != 0 || (mask & AllRights) == AllRights;
        if (isFull && !flags.Contains(InheritOnly)) full.Add(who);
        return null;
    }

    private static string? OwnerOf(string account, string userSid) => account switch
    {
        _ when string.Equals(account, userSid, StringComparison.Ordinal) => "owner",
        "BA" or "S-1-5-32-544" => "BA",
        "SY" or "S-1-5-18" => "SY",
        _ => null,
    };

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
