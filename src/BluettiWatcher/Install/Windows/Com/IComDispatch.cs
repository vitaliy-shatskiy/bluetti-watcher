using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

/// <summary>
/// IDispatch as the base of a dual interface: source-generated COM knows only IUnknown, so its four slots are declared and
/// never called. In every interface of this folder the order of the methods is the native one (taskschd.h, ShObjIdl_core.h);
/// a method that is not called is a <c>...Slot</c> without its parameters, and those after the last one used are left out.
/// </summary>
[GeneratedComInterface]
[Guid("00020400-0000-0000-C000-000000000046")]
internal partial interface IComDispatch
{
    void GetTypeInfoCountSlot();
    void GetTypeInfoSlot();
    void GetIDsOfNamesSlot();
    void InvokeSlot();
}
