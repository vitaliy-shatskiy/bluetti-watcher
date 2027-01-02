using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("2faba4c7-4da9-4013-9697-20cc3fd40f85")]
internal partial interface ITaskService : IComDispatch
{
    [PreserveSig] int GetFolder(string path, out ITaskFolder? folder);
    void GetRunningTasksSlot();
    void NewTaskSlot();
    [PreserveSig] int Connect(RawVariant server, RawVariant user, RawVariant domain, RawVariant password);
}
