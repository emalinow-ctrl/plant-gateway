using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using PlantGateway.Modbus;

namespace PlantGateway;

/// <summary>
/// The background service: connect, poll on a fixed interval, log alarm changes, write each snapshot,
/// and reconnect with backoff whenever the link fails. It never crashes on a bad reply; it logs it and retries.
/// </summary>
public sealed class GatewayWorker(
    IOptions<GatewayOptions> options,
    Func<GatewayOptions, IRegisterReader> readerFactory,
    TimeProvider clock,
    ILogger<GatewayWorker> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public Snapshot? Latest { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (o.Tags.Count == 0)
        {
            log.LogError("No tags are configured under {Section}:Tags, so there is nothing to read.", GatewayOptions.Section);
            return;
        }

        await using var reader = readerFactory(o);
        var poller = new PlantPoller(o, reader);
        var interval = TimeSpan.FromMilliseconds(o.PollIntervalMs);
        var backoff = new Backoff(interval, TimeSpan.FromMilliseconds(o.MaxBackoffMs));
        var wasStale = false;
        StreamWriter? output = o.OutputPath is { Length: > 0 } path ? new StreamWriter(path, append: true) { AutoFlush = true } : null;

        log.LogInformation("Reading {Count} tags from {Host}:{Port} unit {Unit} in {Blocks} read(s) every {Interval} ms.",
            o.Tags.Count, o.Host, o.Port, o.UnitId, poller.Plan.Count, o.PollIntervalMs);

        try
        {
            using var timer = new PeriodicTimer(interval, clock);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!reader.IsConnected)
                    {
                        await reader.ConnectAsync(stoppingToken);
                        log.LogInformation("Connected to {Host}:{Port}.", o.Host, o.Port);
                    }

                    var snap = await poller.PollAsync(clock.GetUtcNow(), stoppingToken);
                    Latest = snap;
                    backoff.Reset();
                    Report(poller, snap, ref wasStale);
                    if (output is not null) await output.WriteLineAsync(JsonSerializer.Serialize(snap, Json));
                    await timer.WaitForNextTickAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e) when (e is ModbusException)
                {
                    log.LogWarning("The plant refused the read: {Message}", e.Message);
                    await Task.Delay(backoff.Next(), clock, stoppingToken);
                }
                catch (Exception e)
                {
                    var wait = backoff.Next();
                    log.LogWarning("Lost the plant ({Kind}: {Message}). Trying again in {Wait} ms.",
                        e.GetType().Name, e.Message, (int)wait.TotalMilliseconds);
                    await Task.Delay(wait, clock, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            output?.Dispose();
        }
    }

    private void Report(PlantPoller poller, Snapshot snap, ref bool wasStale)
    {
        foreach (var (tag, from, to, value) in poller.Changes)
        {
            if (to == AlarmState.Normal)
                log.LogInformation("CLEAR {Tag} back to normal at {Value:0.##} {Unit} (was {From}).", tag.Name, value, tag.Unit, from);
            else
                log.LogWarning("ALARM {Tag} {State} at {Value:0.##} {Unit}, limit {Limit} ({Description}).",
                    tag.Name, to, value, tag.Unit, to == AlarmState.Low ? tag.AlarmLow : tag.AlarmHigh, tag.Description);
        }

        if (snap.Stale != wasStale)
        {
            if (snap.Stale) log.LogWarning("The simulator clock has stopped at {Seconds} s, so these values are stale.", snap.SimulatorSeconds);
            else log.LogInformation("The simulator clock is moving again.");
            wasStale = snap.Stale;
        }

        if (log.IsEnabled(LogLevel.Debug))
            log.LogDebug("{Values}", string.Join("  ", snap.Readings.Select(r => $"{r.Name}={r.Value:0.#}{r.Unit}")));
    }
}
