using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using BluettiWatcher.Install.Windows.Com;

namespace BluettiWatcher.Install.Windows;

/// <summary><see cref="IShortcuts"/> over the shell's link object, which holds the app id in its own property store.</summary>
internal sealed class WindowsShortcuts : IShortcuts
{
    private static readonly Guid ShellLink = new("00021401-0000-0000-C000-000000000046");
    private const uint RawPath = 4;      // SLGP_RAWPATH: as written, no lookup of a moved target
    private const int TextSize = 32768;  // the longest command line of Windows

    private unsafe delegate int TextCall(char* buffer, int size);

    public void Write(string path, Shortcut shortcut)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(shortcut);
        string what = $"write the shortcut {path}";
        var link = ComCalls.Create<IShellLink>(ShellLink);
        ComCalls.Check(link.SetPath(shortcut.Target), what);
        ComCalls.Check(link.SetArguments(shortcut.Arguments), what);
        ComCalls.Check(link.SetDescription(shortcut.Description), what);
        if (shortcut.IconPath is { } icon) ComCalls.Check(link.SetIconLocation(icon, shortcut.IconIndex), what);
        if (shortcut.AppId is { } appId)
        {
            var store = (IPropertyStore)link;
            using var value = ComVariant.CreateRaw(VarEnum.VT_LPWSTR, Marshal.StringToCoTaskMemUni(appId));
            ComCalls.Check(store.SetValue(PropertyKey.AppUserModelId, RawVariant.Of(value)), what);
            ComCalls.Check(store.Commit(), what);
        }
        ComCalls.Check(((IPersistFile)link).Save(path, remember: false), what);
    }

    public unsafe Shortcut? Read(string path)
    {
        if (!File.Exists(path)) return null;
        string what = $"read the shortcut {path}";
        var link = ComCalls.Create<IShellLink>(ShellLink);
        ComCalls.Check(((IPersistFile)link).Load(path, 0), what);
        int iconIndex = 0;
        string icon = Text(what, (buffer, size) => link.GetIconLocation(buffer, size, out iconIndex));
        return new Shortcut(
            Text(what, (buffer, size) => link.GetPath(buffer, size, 0, RawPath)),
            Text(what, link.GetArguments),
            Text(what, link.GetDescription),
            icon.Length > 0 ? icon : null,
            iconIndex,
            ReadAppId((IPropertyStore)link, what));
    }

    private static string? ReadAppId(IPropertyStore store, string what)
    {
        ComCalls.Check(store.GetValue(PropertyKey.AppUserModelId, out var answer), what);
        using var value = answer.ToVariant();
        return value.VarType == VarEnum.VT_LPWSTR ? Marshal.PtrToStringUni(value.GetRawDataRef<nint>()) : null;
    }

    private static unsafe string Text(string what, TextCall call)
    {
        char[] buffer = new char[TextSize];
        fixed (char* at = buffer)
        {
            ComCalls.Check(call(at, buffer.Length), what);
            return new string(at);
        }
    }
}
