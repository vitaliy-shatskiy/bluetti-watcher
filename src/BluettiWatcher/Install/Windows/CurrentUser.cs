using System.Security.Principal;

namespace BluettiWatcher.Install.Windows;

internal static class CurrentUser
{
    /// <summary>The SID of the user this process runs as.</summary>
    public static string Sid()
    {
        using var me = WindowsIdentity.GetCurrent();
        return me.User!.Value;   // a process token always names its user
    }

    /// <summary>The user and the groups that count in this process: an administrator who is not elevated is judged as a user.</summary>
    public static IReadOnlySet<string> Accounts()
    {
        using var me = WindowsIdentity.GetCurrent();
        return new HashSet<string>(new IdentityReference?[] { me.User }.Concat(me.Groups ?? []).OfType<SecurityIdentifier>().Select(s => s.Value), StringComparer.Ordinal);
    }
}
