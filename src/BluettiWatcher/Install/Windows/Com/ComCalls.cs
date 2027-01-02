using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

/// <summary>Creates a COM object and turns a failed HRESULT into the exception the rest of the code catches.</summary>
internal static partial class ComCalls
{
    private const uint InProcessServer = 1;   // CLSCTX_INPROC_SERVER
    private static readonly Guid Unknown = new("00000000-0000-0000-C000-000000000046");

    /// <summary>A new object of the class, as <typeparamref name="T"/>, a <c>[GeneratedComInterface]</c>.</summary>
    public static unsafe T Create<T>(Guid classId) where T : class
    {
        Check(CoCreateInstance(in classId, 0, InProcessServer, in Unknown, out nint created), "create the COM object " + classId);
        try
        {
            return ComInterfaceMarshaller<T>.ConvertToManaged((void*)created)
                ?? throw new InvalidOperationException($"the COM object {classId} is null");
        }
        finally { Marshal.Release(created); }
    }

    /// <summary>
    /// Throws a <see cref="Win32Exception"/> for a failed call. Its NativeErrorCode is the Windows error (2 not found, 5
    /// access denied) when the HRESULT carries one, else the HRESULT.
    /// </summary>
    public static void Check(int hresult, string what)
    {
        if (hresult >= 0) return;
        int code = ErrorCode(hresult);
        throw new Win32Exception(code, $"could not {what}: {Marshal.GetPInvokeErrorMessage(hresult)} (0x{hresult:X8})");
    }

    /// <summary>The Windows error inside an HRESULT of FACILITY_WIN32 (0x8007xxxx); any other HRESULT as it is.</summary>
    public static int ErrorCode(int hresult) => unchecked((uint)hresult) >> 16 == 0x8007 ? hresult & 0xFFFF : hresult;

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint created);
}
