namespace PlantGateway;

public enum AlarmState
{
    Normal,
    Low,
    High,
}

public sealed record Reading(string Name, double Value, string Unit, AlarmState State);

public sealed record Snapshot(DateTimeOffset Time, IReadOnlyList<Reading> Readings, double? SimulatorSeconds, bool Stale)
{
    public Reading? this[string name] => Readings.FirstOrDefault(r => r.Name == name);
}

/// <summary>
/// Turns a value into Normal, Low or High with a deadband, so a value hovering on a limit
/// raises one alarm instead of dozens.
/// </summary>
public static class Alarms
{
    public static AlarmState Next(AlarmState current, double value, TagOptions tag)
    {
        var db = tag.Deadband;
        if (tag.AlarmLow is { } lo && value < lo) return AlarmState.Low;
        if (tag.AlarmHigh is { } hi && value > hi) return AlarmState.High;

        return current switch
        {
            AlarmState.Low when tag.AlarmLow is { } l && value < l + db => AlarmState.Low,
            AlarmState.High when tag.AlarmHigh is { } h && value > h - db => AlarmState.High,
            _ => AlarmState.Normal,
        };
    }
}
