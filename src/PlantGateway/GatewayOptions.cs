using PlantGateway.Modbus;

namespace PlantGateway;

/// <summary>Settings from the "Gateway" section of appsettings.json.</summary>
public sealed class GatewayOptions
{
    public const string Section = "Gateway";

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 502;
    public byte UnitId { get; set; } = 1;
    public RegisterTable Table { get; set; } = RegisterTable.Input;
    public int PollIntervalMs { get; set; } = 1000;
    public int TimeoutMs { get; set; } = 1000;
    /// <summary>Longest wait between reconnect attempts. The wait doubles from PollIntervalMs up to this.</summary>
    public int MaxBackoffMs { get; set; } = 30_000;
    /// <summary>Optional register (float32) the simulator advances every step. If it stops moving, the data is stale.</summary>
    public ushort? HeartbeatAddress { get; set; }
    /// <summary>How many polls in a row the heartbeat may stay still before the gateway calls the data stale.</summary>
    public int StaleAfterPolls { get; set; } = 3;
    /// <summary>Optional file that gets one JSON line per poll.</summary>
    public string? OutputPath { get; set; }
    public List<TagOptions> Tags { get; set; } = [];
}

/// <summary>One named value: where it lives, how to decode it and when it is out of range.</summary>
public sealed class TagOptions
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public ushort Address { get; set; }
    public RegisterFormat Format { get; set; } = RegisterFormat.Float32;
    public string Unit { get; set; } = "";
    /// <summary>Engineering value = raw * Scale + Offset. Useful for scaled Int16 registers.</summary>
    public double Scale { get; set; } = 1;
    public double Offset { get; set; }
    public double? AlarmLow { get; set; }
    public double? AlarmHigh { get; set; }
    /// <summary>How far back inside the limit a value must come before the alarm clears, to stop chatter.</summary>
    public double Deadband { get; set; }
}
