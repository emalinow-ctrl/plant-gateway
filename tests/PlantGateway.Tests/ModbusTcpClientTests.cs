using PlantGateway.Modbus;

namespace PlantGateway.Tests;

public class ModbusTcpClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(300);

    private static async Task<ModbusTcpClient> Connect(FakeModbusServer server, byte unit = 1)
    {
        var client = new ModbusTcpClient("127.0.0.1", server.Port, unit, Timeout);
        await client.ConnectAsync(CancellationToken.None);
        return client;
    }

    [Fact]
    public async Task Reads_input_and_holding_registers()
    {
        await using var server = new FakeModbusServer();
        server.SetInput(0, 1925.0, RegisterFormat.Float32);
        server.Update((holding, _) => holding[7] = 42);
        await using var client = await Connect(server);

        var input = await client.ReadAsync(RegisterTable.Input, 0, 2, CancellationToken.None);
        var holding = await client.ReadAsync(RegisterTable.Holding, 7, 1, CancellationToken.None);

        Assert.Equal(1925.0, RegisterDecoding.Decode(input, RegisterFormat.Float32));
        Assert.Equal(42, holding[0]);
    }

    [Fact]
    public async Task Exception_reply_is_thrown_and_the_connection_stays_usable()
    {
        await using var server = new FakeModbusServer { ExceptionCode = 2 };
        await using var client = await Connect(server);

        var e = await Assert.ThrowsAsync<ModbusException>(() => client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
        Assert.Equal(2, e.ExceptionCode);
        Assert.True(client.IsConnected);

        server.ExceptionCode = null;
        Assert.Single(await client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Silent_server_times_out_and_closes_the_socket()
    {
        await using var server = new FakeModbusServer { Silent = true };
        await using var client = await Connect(server);

        await Assert.ThrowsAsync<TimeoutException>(() => client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
        Assert.False(client.IsConnected); // so a late reply can never be taken as the answer to the next read
    }

    [Fact]
    public async Task Reply_with_the_wrong_transaction_id_is_rejected()
    {
        await using var server = new FakeModbusServer { WrongTransactionId = true };
        await using var client = await Connect(server);

        await Assert.ThrowsAsync<ModbusProtocolException>(() => client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Wrong_unit_id_gets_gateway_target_exception()
    {
        await using var server = new FakeModbusServer { UnitId = 1 };
        await using var client = await Connect(server, unit: 9);

        var e = await Assert.ThrowsAsync<ModbusException>(() => client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
        Assert.Equal(11, e.ExceptionCode);
    }

    [Fact]
    public async Task Dropped_connection_fails_the_read_and_a_reconnect_works()
    {
        await using var server = new FakeModbusServer();
        await using var client = await Connect(server);
        await client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None);

        server.DropConnections();
        await Assert.ThrowsAnyAsync<Exception>(() => client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));

        await client.ConnectAsync(CancellationToken.None);
        Assert.Single(await client.ReadAsync(RegisterTable.Input, 0, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Connecting_to_a_closed_port_fails_quickly()
    {
        int port;
        await using (var server = new FakeModbusServer()) port = server.Port;
        await using var client = new ModbusTcpClient("127.0.0.1", port, 1, Timeout);
        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_reads_are_serialized_and_each_gets_its_own_answer()
    {
        await using var server = new FakeModbusServer();
        server.Update((_, input) => { for (var i = 0; i < 100; i++) input[i] = (ushort)i; });
        await using var client = await Connect(server);

        var reads = Enumerable.Range(0, 50).Select(i => client.ReadAsync(RegisterTable.Input, (ushort)i, 1, CancellationToken.None));
        var results = await Task.WhenAll(reads);

        Assert.Equal(Enumerable.Range(0, 50).Select(i => (ushort)i), results.Select(r => r[0]));
    }
}
