using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

namespace BluettiWatcher.Install.Windows;

/// <summary><see cref="IPortOwner"/> over the IP Helper API (GetExtendedTcpTable).</summary>
internal sealed partial class WindowsPortOwner : IPortOwner
{
    private const int Listeners = 3;             // TCP_TABLE_OWNER_PID_LISTENER
    private const int InsufficientBuffer = 122;  // ERROR_INSUFFICIENT_BUFFER
    private const int InterNetwork = 2;          // AF_INET
    private const int InterNetworkV6 = 23;       // AF_INET6
    private const int CountSize = sizeof(int);

    public FolderProcess? Find(int port)
    {
        if (Owner(Table(InterNetwork), Table(InterNetworkV6), port) is not { } id) return null;
        return new FolderProcess(id, WindowsFolderProcesses.ExePath(id) ?? "");
    }

    /// <summary>
    /// The process id from the two tables of listeners (MIB_TCPTABLE_OWNER_PID, MIB_TCP6TABLE_OWNER_PID): the one on
    /// 127.0.0.1 itself gets the connections, then the one on every IPv4 address, then the one on [::], which takes IPv4 too.
    /// </summary>
    internal static int? Owner(ReadOnlySpan<byte> table, ReadOnlySpan<byte> table6, int port)
    {
        // the offsets of a row: its size, the local address and its length, the local port, the process id
        const int row = 24, address = 4, localPort = 8, id = 20;
        const int row6 = 56, address6 = 0, localPort6 = 20, id6 = 52;
        return Find(table, row, address, IPAddress.Loopback, localPort, id, port)
            ?? Find(table, row, address, IPAddress.Any, localPort, id, port)
            ?? Find(table6, row6, address6, IPAddress.IPv6Any, localPort6, id6, port);
    }

    private static int? Find(ReadOnlySpan<byte> table, int size, int addressAt, IPAddress address, int portAt, int idAt, int port)
    {
        ReadOnlySpan<byte> wanted = address.GetAddressBytes();
        for (int left = BinaryPrimitives.ReadInt32LittleEndian(table), at = CountSize; left > 0; left--, at += size)
        {
            var row = table.Slice(at, size);
            if (row.Slice(addressAt, wanted.Length).SequenceEqual(wanted) && BinaryPrimitives.ReadUInt16BigEndian(row[portAt..]) == port)
                return BinaryPrimitives.ReadInt32LittleEndian(row[idAt..]);
        }
        return null;
    }

    private static byte[] Table(int family)
    {
        byte[] table = new byte[4096];
        // The table can grow between two calls; each asks for the size the last one named.
        for (int tries = 0; ; tries++)
        {
            int size = table.Length;
            int error = GetExtendedTcpTable(table, ref size, false, family, Listeners, 0);
            if (error == 0) return table;
            if (error != InsufficientBuffer || tries == 10) throw new Win32Exception(error, $"could not list the listening ports: {Marshal.GetPInvokeErrorMessage(error)}");
            table = new byte[size];
        }
    }

    [LibraryImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetExtendedTcpTable([Out] byte[] table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
}
