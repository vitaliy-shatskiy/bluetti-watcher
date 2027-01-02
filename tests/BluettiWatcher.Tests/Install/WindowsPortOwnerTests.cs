using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

public sealed class WindowsPortOwnerTests
{
    private const int Port = 18941;

    // The seam: the layout of Windows' own tables shows only against a real listener.
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void The_process_that_listens_is_found_with_its_exe(string address)
    {
        using var listener = new TcpListener(IPAddress.Parse(address), 0);
        if (address == "::") listener.Server.DualMode = true;
        listener.Start();
        Assert.Equal(new FolderProcess(Environment.ProcessId, Environment.ProcessPath!), new WindowsPortOwner().Find(((IPEndPoint)listener.LocalEndpoint).Port));
    }

    [Fact]
    public void The_listener_on_the_loopback_itself_wins_and_other_addresses_and_ports_do_not_count()
    {
        byte[] none = Table();
        byte[] table = Table(Row([192, 168, 0, 2], Port, 1), Row([127, 0, 0, 1], Port + 1, 2), Row([0, 0, 0, 0], Port, 3), Row([127, 0, 0, 1], Port, 4));
        Assert.Equal(4, WindowsPortOwner.Owner(table, none, Port));
        Assert.Null(WindowsPortOwner.Owner(table, none, Port + 2));
        Assert.Null(WindowsPortOwner.Owner(Table(Row([192, 168, 0, 2], Port, 1)), none, Port));
        Assert.Null(WindowsPortOwner.Owner(none, none, Port));
    }

    private static byte[] Table(params byte[][] rows)
    {
        byte[] count = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, rows.Length);
        return [.. count, .. rows.SelectMany(r => r)];
    }

    /// <summary>A MIB_TCPROW_OWNER_PID that listens.</summary>
    private static byte[] Row(byte[] address, int port, int process)
    {
        byte[] row = new byte[24];
        row[0] = 2;   // MIB_TCP_STATE_LISTEN
        address.CopyTo(row, 4);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(8), (ushort)port);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(20), process);
        return row;
    }
}
