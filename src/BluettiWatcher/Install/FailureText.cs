using System.Runtime.InteropServices;
using BluettiWatcher.Install.Windows.Com;

namespace BluettiWatcher.Install;

/// <summary>
/// An exception as one line for the user. The exe carries no message texts of the framework (UseSystemResourceKeys), so a
/// Windows error is told in Windows' own words.
/// </summary>
internal static class FailureText
{
    private const uint FacilityWin32 = 0x8007;

    public static string Of(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        bool isWindows = e is IOException or UnauthorizedAccessException && unchecked((uint)e.HResult) >> 16 == FacilityWin32;
        string text = isWindows ? Marshal.GetPInvokeErrorMessage(ComCalls.ErrorCode(e.HResult)) : e.Message;
        return text.ReplaceLineEndings(" ").Trim();
    }
}
