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
}
