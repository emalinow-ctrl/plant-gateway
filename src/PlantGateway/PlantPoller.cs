using PlantGateway.Modbus;

namespace PlantGateway;

/// <summary>
/// One poll of the plant: read the planned blocks, decode each tag, update alarm states and watch the heartbeat.
/// Has no timers or retries of its own, so tests can drive it one poll at a time.
/// </summary>
public sealed class PlantPoller
{
    private readonly GatewayOptions _options;
    private readonly IRegisterReader _reader;
    private readonly IReadOnlyList<ReadBlock> _plan;
    private readonly Dictionary<string, AlarmState> _states = [];
    private double? _lastHeartbeat;
    private int _stillPolls;

    public PlantPoller(GatewayOptions options, IRegisterReader reader)
    {
        var dupes = options.Tags.GroupBy(t => t.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0) throw new ArgumentException($"Tag names must be unique: {string.Join(", ", dupes)}");

        _options = options;
        _reader = reader;
        var wanted = options.Tags.Select(t => (t.Address, t.Format)).ToList();
        if (options.HeartbeatAddress is { } hb) wanted.Add((hb, RegisterFormat.Float32));
        _plan = ReadPlan.For(wanted);
    }

    public IReadOnlyList<ReadBlock> Plan => _plan;

    /// <summary>Alarm changes from the last poll, for logging.</summary>
    public List<(TagOptions Tag, AlarmState From, AlarmState To, double Value)> Changes { get; } = [];

    public async Task<Snapshot> PollAsync(DateTimeOffset now, CancellationToken ct)
    {
        var bank = new Dictionary<ushort, ushort>();
        foreach (var block in _plan)
        {
            var values = await _reader.ReadAsync(_options.Table, block.Start, block.Count, ct);
            for (var i = 0; i < values.Length; i++) bank[(ushort)(block.Start + i)] = values[i];
        }

        Changes.Clear();
        var readings = new List<Reading>(_options.Tags.Count);
        foreach (var tag in _options.Tags)
        {
            var value = Value(bank, tag.Address, tag.Format) * tag.Scale + tag.Offset;
            var before = _states.GetValueOrDefault(tag.Name);
            var after = double.IsFinite(value) ? Alarms.Next(before, value, tag) : before;
            if (after != before) Changes.Add((tag, before, after, value));
            _states[tag.Name] = after;
            readings.Add(new Reading(tag.Name, value, tag.Unit, after));
        }

        double? heartbeat = _options.HeartbeatAddress is { } hb ? Value(bank, hb, RegisterFormat.Float32) : null;
        if (heartbeat is { } h)
        {
            _stillPolls = _lastHeartbeat == h ? _stillPolls + 1 : 0;
            _lastHeartbeat = h;
        }
        var stale = _stillPolls >= _options.StaleAfterPolls;
        return new Snapshot(now, readings, heartbeat, stale);
    }

    private static double Value(Dictionary<ushort, ushort> bank, ushort address, RegisterFormat format)
    {
        Span<ushort> regs = stackalloc ushort[2];
        for (var i = 0; i < RegisterDecoding.Width(format); i++) regs[i] = bank[(ushort)(address + i)];
        return RegisterDecoding.Decode(regs, format);
    }
}
