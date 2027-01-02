using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
internal partial interface IPropertyStore
{
    void GetCountSlot();
    void GetAtSlot();
    [PreserveSig] int GetValue(in PropertyKey key, out RawVariant value);
    [PreserveSig] int SetValue(in PropertyKey key, in RawVariant value);
    [PreserveSig] int Commit();
}
