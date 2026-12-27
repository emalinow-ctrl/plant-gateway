using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PlantGateway.Modbus;

namespace PlantGateway.Tests;

/// <summary>The whole service against a fake plant, with real sockets and short timings.</summary>
public class GatewayWorkerTests
{
    private static GatewayOptions Options(int port, string? output = null) => new()
    {
        Port = port,
        PollIntervalMs = 50,
        TimeoutMs = 300,
        MaxBackoffMs = 200,
        OutputPath = output,
        Tags = [new() { Name = "main_steam_pressure", Address = 0, Unit = "kPa" }],
    };

    private static GatewayWorker Worker(GatewayOptions o) => new(
        Microsoft.Extensions.Options.Options.Create(o),
        x => new ModbusTcpClient("127.0.0.1", x.Port, x.UnitId, TimeSpan.FromMilliseconds(x.TimeoutMs)),
        TimeProvider.System,
        NullLogger<GatewayWorker>.Instance);

    private static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Polls_the_plant_and_keeps_the_latest_values()
    {
        await using var server = new FakeModbusServer();
        server.SetInput(0, 1900, RegisterFormat.Float32);
        var worker = Worker(Options(server.Port));
        await worker.StartAsync(CancellationToken.None);

        await Until(() => worker.Latest?["main_steam_pressure"]?.Value == 1900);
        server.SetInput(0, 1950, RegisterFormat.Float32);
        await Until(() => worker.Latest?["main_steam_pressure"]?.Value == 1950);

        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Survives_a_dropped_link_and_a_silent_plant()
    {
        await using var server = new FakeModbusServer();
        server.SetInput(0, 1900, RegisterFormat.Float32);
        var worker = Worker(Options(server.Port));
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.Latest is not null);

        server.DropConnections();
        server.Silent = true;
        await Task.Delay(500);
        server.Silent = false;
        server.SetInput(0, 1800, RegisterFormat.Float32);

        await Until(() => worker.Latest?["main_steam_pressure"]?.Value == 1800);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Starts_before_the_plant_and_connects_when_it_appears()
    {
        int port;
        await using (var probe = new FakeModbusServer()) port = probe.Port;

        var worker = Worker(Options(port));
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(300); // a few failed connects with backoff

        await using var server = new FakeModbusServer(port);
        server.SetInput(0, 1850, RegisterFormat.Float32);
        await Until(() => worker.Latest?["main_steam_pressure"]?.Value == 1850);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Writes_one_json_line_per_poll()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plant-gateway-{Guid.NewGuid():N}.jsonl");
        try
        {
            await using var server = new FakeModbusServer();
            server.SetInput(0, 1900, RegisterFormat.Float32);
            var worker = Worker(Options(server.Port, path));
            await worker.StartAsync(CancellationToken.None);
            await Until(() => File.Exists(path) && ReadLines(path).Length >= 3);
            await worker.StopAsync(CancellationToken.None);

            var line = ReadLines(path)[0];
            Assert.Contains("\"name\":\"main_steam_pressure\"", line);
            Assert.Contains("\"value\":1900", line);
            Assert.Contains("\"state\":\"Normal\"", line);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string[] ReadLines(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(f);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
