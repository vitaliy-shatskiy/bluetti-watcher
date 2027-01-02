using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("9c86f320-dee3-4dd1-b972-a303f26b061e")]
internal partial interface IRegisteredTask : IComDispatch
{
    void GetNameSlot();
    void GetPathSlot();
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetEnabled([MarshalAs(UnmanagedType.VariantBool)] out bool enabled);
    [PreserveSig] int SetEnabled([MarshalAs(UnmanagedType.VariantBool)] bool enabled);
    /// <summary><paramref name="runningTask"/> is an IRunningTask the caller releases.</summary>
    [PreserveSig] int Run(RawVariant arguments, out nint runningTask);
    void RunExSlot();
    void GetInstancesSlot();
    void GetLastRunTimeSlot();
    void GetLastTaskResultSlot();
    void GetNumberOfMissedRunsSlot();
    void GetNextRunTimeSlot();
    [PreserveSig] int GetDefinition(out ITaskDefinition? definition);
    [PreserveSig] int GetXml(out string? xml);
    [PreserveSig] int GetSecurityDescriptor(int securityInformation, out string? sddl);
    [PreserveSig] int SetSecurityDescriptor(string sddl, int flags);
    [PreserveSig] int Stop(int flags);
}
