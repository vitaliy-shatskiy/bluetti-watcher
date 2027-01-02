using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-C000-000000000046")]
internal partial interface IPersistFile
{
    void GetClassIDSlot();
    void IsDirtySlot();
    [PreserveSig] int Load(string path, uint mode);
    [PreserveSig] int Save(string path, [MarshalAs(UnmanagedType.Bool)] bool remember);
}
