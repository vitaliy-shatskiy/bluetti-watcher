using System.Runtime.InteropServices;

namespace BluettiWatcher.Install.Windows.Com;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PropertyKey(Guid Format, uint Id)
{
    /// <summary>System.AppUserModel.ID (propkey.h PKEY_AppUserModel_ID).</summary>
    public static PropertyKey AppUserModelId => new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
}
