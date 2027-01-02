using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface]
[Guid("f5bc8fc5-536d-4f77-b852-fbc1356fdeb6")]
internal partial interface ITaskDefinition : IComDispatch
{
    void GetRegistrationInfoSlot();
    void PutRegistrationInfoSlot();
    [PreserveSig] int GetTriggers(out ITriggerCollection? triggers);
}
