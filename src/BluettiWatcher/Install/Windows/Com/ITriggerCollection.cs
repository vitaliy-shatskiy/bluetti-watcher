using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface]
[Guid("85df5081-1b24-4f32-878a-d9d14df4cb77")]
internal partial interface ITriggerCollection : IComDispatch
{
    [PreserveSig] int GetCount(out int count);
    /// <summary><paramref name="index"/> counts from 1.</summary>
    [PreserveSig] int GetItem(int index, out ITrigger? trigger);
}
