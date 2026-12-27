using PlantGateway.Modbus;

namespace PlantGateway.Tests;

public class PlantPollerTests
{
    private static GatewayOptions Options() => new()
    {
        Table = RegisterTable.Input,
        HeartbeatAddress = 160,
        StaleAfterPolls = 2,
        Tags =
        [
            new() { Name = "main_steam_pressure", Address = 0, Unit = "kPa", AlarmLow = 1700, AlarmHigh = 2050 },
            new() { Name = "main_drum_level", Address = 2, Unit = "mm", AlarmLow = -60, AlarmHigh = 70, Deadband = 5 },
            new() { Name = "scaled_int", Address = 50, Format = RegisterFormat.Int16, Scale = 0.1, Offset = -10 },
        ],
    };

    private static async Task<(FakeModbusServer Server, ModbusTcpClient Client, PlantPoller Poller)> Setup()
    {
        var server = new FakeModbusServer();
        var client = new ModbusTcpClient("127.0.0.1", server.Port, 1, TimeSpan.FromSeconds(1));
        await client.ConnectAsync(CancellationToken.None);
        return (server, client, new PlantPoller(Options(), client));
    }

    [Fact]
    public async Task Maps_registers_to_named_values_with_scaling()
    {
        var (server, client, poller) = await Setup();
        await using var _ = server;
        await using var __ = client;
        server.SetInput(0, 1890, RegisterFormat.Float32);
        server.SetInput(2, -12.5, RegisterFormat.Float32);
        server.SetInput(50, 255, RegisterFormat.Int16);
        server.SetInput(160, 1, RegisterFormat.Float32);

        var snap = await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Equal(1890, snap["main_steam_pressure"]!.Value);
        Assert.Equal(-12.5, snap["main_drum_level"]!.Value);
        Assert.Equal(15.5, snap["scaled_int"]!.Value, 6);
        Assert.Equal(1, snap.SimulatorSeconds);
        Assert.All(snap.Readings, r => Assert.Equal(AlarmState.Normal, r.State));
    }

    [Fact]
    public async Task Reports_each_alarm_change_once()
    {
        var (server, client, poller) = await Setup();
        await using var _ = server;
        await using var __ = client;
        server.SetInput(0, 1890, RegisterFormat.Float32);

        server.SetInput(2, -75, RegisterFormat.Float32);
        await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None);
        var change = Assert.Single(poller.Changes);
        Assert.Equal(("main_drum_level", AlarmState.Normal, AlarmState.Low), (change.Tag.Name, change.From, change.To));

        server.SetInput(2, -80, RegisterFormat.Float32);
        await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None);
        Assert.Empty(poller.Changes); // still low: no new alarm

        server.SetInput(2, 0, RegisterFormat.Float32);
        await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None);
        Assert.Equal(AlarmState.Normal, Assert.Single(poller.Changes).To);
    }

    [Fact]
    public async Task Frozen_heartbeat_marks_the_data_stale_and_movement_clears_it()
    {
        var (server, client, poller) = await Setup();
        await using var _ = server;
        await using var __ = client;
        server.SetInput(160, 10, RegisterFormat.Float32);

        var stale = new List<bool>();
        for (var i = 0; i < 4; i++) stale.Add((await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None)).Stale);
        server.SetInput(160, 11, RegisterFormat.Float32);
        stale.Add((await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None)).Stale);

        Assert.Equal([false, false, true, true, false], stale);
    }

    [Fact]
    public async Task Reads_only_what_the_tags_need()
    {
        var (server, client, poller) = await Setup();
        await using var _ = server;
        await using var __ = client;
        await poller.PollAsync(DateTimeOffset.UnixEpoch, CancellationToken.None);
        Assert.Equal([new ReadBlock(0, 4), new ReadBlock(50, 1), new ReadBlock(160, 2)], poller.Plan);
        Assert.Equal(3, server.RequestCount);
    }

    [Fact]
    public void Duplicate_tag_names_are_refused()
    {
        var o = Options();
        o.Tags.Add(new TagOptions { Name = "main_drum_level", Address = 90 });
        Assert.Throws<ArgumentException>(() => new PlantPoller(o, new ModbusTcpClient("127.0.0.1", 1, 1, TimeSpan.FromSeconds(1))));
    }
}
