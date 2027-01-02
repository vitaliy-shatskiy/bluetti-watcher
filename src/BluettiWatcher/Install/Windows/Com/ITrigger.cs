using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("09941815-ea89-4b5b-89e0-2a773801fac3")]
internal partial interface ITrigger : IComDispatch
{
    [PreserveSig] int GetTriggerType(out int type);
    void GetIdSlot();
    void PutIdSlot();
    void GetRepetitionSlot();
    void PutRepetitionSlot();
    void GetExecutionTimeLimitSlot();
    void PutExecutionTimeLimitSlot();
    void GetStartBoundarySlot();
    [PreserveSig] int SetStartBoundary(string start);
    void GetEndBoundarySlot();
    void PutEndBoundarySlot();
    void GetEnabledSlot();
    [PreserveSig] int SetEnabled([MarshalAs(UnmanagedType.VariantBool)] bool enabled);
}
