using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("8cfac062-a080-4c15-9a88-aa7c2af80dfc")]
internal partial interface ITaskFolder : IComDispatch
{
    void GetNameSlot();
    void GetPathSlot();
    void GetFolderSlot();
    void GetFoldersSlot();
    void CreateFolderSlot();
    void DeleteFolderSlot();
    [PreserveSig] int GetTask(string path, out IRegisteredTask? task);
    void GetTasksSlot();
    [PreserveSig] int DeleteTask(string name, int flags);
    [PreserveSig] int RegisterTask(string path, string xml, int flags, RawVariant user, RawVariant password, int logonType, RawVariant sddl, out IRegisteredTask? task);
    [PreserveSig] int RegisterTaskDefinition(string path, ITaskDefinition definition, int flags, RawVariant user, RawVariant password, int logonType, RawVariant sddl, out IRegisteredTask? task);
}
