namespace PlantGateway.Modbus;

public enum RegisterTable
{
    Holding,
    Input,
}

/// <summary>Anything that can read a block of 16-bit registers. The poller depends on this, not on sockets.</summary>
public interface IRegisterReader : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken ct);
    Task<ushort[]> ReadAsync(RegisterTable table, ushort start, ushort count, CancellationToken ct);
}
