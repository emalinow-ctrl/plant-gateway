namespace PlantGateway;

/// <summary>Doubling reconnect delay, capped, reset after a good poll.</summary>
public sealed class Backoff(TimeSpan first, TimeSpan max)
{
    private readonly TimeSpan _first = first;
    private TimeSpan _next = first;

    public TimeSpan Next()
    {
        var now = _next;
        _next = TimeSpan.FromTicks(Math.Min(max.Ticks, _next.Ticks * 2));
        return now;
    }

    public void Reset() => _next = _first;
}
