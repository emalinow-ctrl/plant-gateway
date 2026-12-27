using System.Net.Sockets;

namespace PlantGateway.Modbus;

/// <summary>
/// A small Modbus TCP client for register reads (functions 3 and 4). One request is in flight at a time,
/// and every reply is checked against the request's transaction id, unit id, function and length.
/// Any timeout or protocol error closes the socket, because a late reply would otherwise be read as the
/// answer to the next request.
/// </summary>
public sealed class ModbusTcpClient(string host, int port, byte unitId, TimeSpan timeout) : IRegisterReader
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public bool IsConnected => _tcp?.Connected == true;

    public async Task ConnectAsync(CancellationToken ct)
    {
        Close();
        var tcp = new TcpClient { NoDelay = true };
        using var cts = Linked(ct);
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TimeoutException($"Connecting to {host}:{port} took longer than {timeout.TotalMilliseconds} ms.");
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public async Task<ushort[]> ReadAsync(RegisterTable table, ushort start, ushort count, CancellationToken ct)
    {
        var function = table == RegisterTable.Holding ? ModbusFrame.ReadHoldingRegisters : ModbusFrame.ReadInputRegisters;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Not connected.");
            var id = unchecked(++_transactionId);
            var request = ModbusFrame.BuildReadRequest(id, unitId, function, start, count);
            using var cts = Linked(ct);
            try
            {
                await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);

                var header = new byte[ModbusFrame.HeaderLength];
                await stream.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
                var rest = ModbusFrame.ParseHeader(header, out var replyId, out var replyUnit);
                var pdu = new byte[rest];
                await stream.ReadExactlyAsync(pdu, cts.Token).ConfigureAwait(false);

                if (replyId != id) throw new ModbusProtocolException($"Reply has transaction id {replyId}, expected {id}.");
                if (replyUnit != unitId) throw new ModbusProtocolException($"Reply is from unit {replyUnit}, expected {unitId}.");
                return ModbusFrame.ParseReadResponse(pdu, function, count);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Close();
                throw new TimeoutException($"No reply within {timeout.TotalMilliseconds} ms.");
            }
            catch (ModbusException)
            {
                throw; // a clean exception reply leaves the connection in a known state
            }
            catch
            {
                Close();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private CancellationTokenSource Linked(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }

    private void Close()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
    }

    public ValueTask DisposeAsync()
    {
        Close();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
