using System.Runtime.InteropServices;
using System.Security.Principal;

namespace BluettiWatcher.Install.Windows;

/// <summary>Who is signed in to the desktop session this process runs in, whatever account it runs as itself.</summary>
internal static partial class SessionUser
{
    // wtsapi32.h
    private const int CurrentSession = -1, UserName = 5, DomainName = 7;

    /// <summary>The SID; null when nobody is signed in to the session (a service, a CI runner) or Windows does not tell who.</summary>
    public static string? Sid()
    {
        if (Ask(UserName) is not { Length: > 0 } user) return null;
        try { return ((SecurityIdentifier)new NTAccount(Ask(DomainName) ?? "", user).Translate(typeof(SecurityIdentifier))).Value; }
        catch (Exception e) when (e is IdentityNotMappedException or SystemException) { return null; }   // its domain does not answer
    }

    private static string? Ask(int what)
    {
        if (!QuerySessionInformation(0, CurrentSession, what, out nint text, out _)) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { FreeMemory(text); }
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QuerySessionInformation(nint server, int session, int what, out nint text, out int bytes);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void FreeMemory(nint memory);
}
