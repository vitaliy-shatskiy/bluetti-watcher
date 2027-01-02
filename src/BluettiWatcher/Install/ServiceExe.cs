using System.Buffers.Binary;

namespace BluettiWatcher.Install;

/// <summary>
/// BluettiWatcherService.exe, which the logon task starts: BluettiWatcher.exe with the Windows (GUI) subsystem in its PE
/// header. A task that starts a console program opens a console window.
/// </summary>
internal static class ServiceExe
{
    private const int DosHeader = 0x40, PeOffsetAt = 0x3C;
    private const int SubsystemAt = 4 + 20 + 68;   // the signature, the file header, then inside the optional header
    private const ushort DosMagic = 0x5A4D, WindowsGui = 2;
    private const uint PeMagic = 0x4550;

    /// <summary>
    /// Writes it beside the exe of the folder when it is not there (one in a live bin is running): true when written.
    /// Throws <see cref="InvalidOperationException"/>, writing nothing, when that exe is no PE image.
    /// </summary>
    public static bool Ensure(string folder, IInstallFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        string service = Path.Combine(folder, InstallPaths.ServiceExeName);
        if (File.Exists(service)) return false;
        string source = Path.Combine(folder, InstallPaths.ExeName);
        byte[] image = File.ReadAllBytes(source);
        if (SubsystemOf(image) is not { } at) throw new InvalidOperationException($"{source} is not a Windows exe; no {InstallPaths.ServiceExeName} was written");
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at), WindowsGui);
        files.WriteFile(service, image);
        return true;
    }

    /// <summary>Where the image keeps its subsystem; null when it is no PE image.</summary>
    internal static int? SubsystemOf(ReadOnlySpan<byte> image)
    {
        if (image.Length < DosHeader || BinaryPrimitives.ReadUInt16LittleEndian(image) != DosMagic) return null;
        int pe = BinaryPrimitives.ReadInt32LittleEndian(image[PeOffsetAt..]);
        if (pe < DosHeader || pe > image.Length - SubsystemAt - sizeof(ushort)) return null;
        return BinaryPrimitives.ReadUInt32LittleEndian(image[pe..]) == PeMagic ? pe + SubsystemAt : null;
    }
}
