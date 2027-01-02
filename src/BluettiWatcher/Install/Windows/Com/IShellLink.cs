using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BluettiWatcher.Install.Windows.Com;

/// <summary>IShellLinkW. The <c>Get</c> methods write a null-terminated text into a buffer of the given number of characters.</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal unsafe partial interface IShellLink
{
    [PreserveSig] int GetPath(char* buffer, int size, nint findData, uint flags);
    void GetIDListSlot();
    void SetIDListSlot();
    [PreserveSig] int GetDescription(char* buffer, int size);
    [PreserveSig] int SetDescription(string text);
    void GetWorkingDirectorySlot();
    void SetWorkingDirectorySlot();
    [PreserveSig] int GetArguments(char* buffer, int size);
    [PreserveSig] int SetArguments(string arguments);
    void GetHotkeySlot();
    void SetHotkeySlot();
    void GetShowCmdSlot();
    void SetShowCmdSlot();
    [PreserveSig] int GetIconLocation(char* buffer, int size, out int index);
    [PreserveSig] int SetIconLocation(string path, int index);
    void SetRelativePathSlot();
    void ResolveSlot();
    [PreserveSig] int SetPath(string path);
}
