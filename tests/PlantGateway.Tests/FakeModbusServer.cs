using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

using PlantGateway.Modbus;

namespace PlantGateway.Tests;

/// <summary>
/// A minimal Modbus TCP server over two register banks, for tests. It can
/// also misbehave on purpose: stop answering, answer with an exception, or answer with the wrong id.
/// </summary>
public sealed class FakeModbusServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly List<TcpClient> _clients = [];
    private readonly Lock _lock = new();

    public ushort[] Holding { get; } = new ushort[65536];
    public ushort[] Input { get; } = new ushort[65536];

    /// <summary>When true the server reads requests but never answers.</summary>
    public bool Silent { get; set; }
    /// <summary>When set, every read is answered with this exception code.</summary>
    public byte? ExceptionCode { get; set; }
    /// <summary>When true, replies carry a transaction id one higher than the request's.</summary>
    public bool WrongTransactionId { get; set; }
    /// <summary>Unit id the server answers as. Requests to other units get exception 11.</summary>
    public byte UnitId { get; set; } = 1;

    public int RequestCount;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeModbusServer(int port = 0, IPAddress? address = null)
    {
        _listener = new TcpListener(address ?? IPAddress.Loopback, port);
        _listener.Start();
        _accepting = AcceptAsync(_stop.Token);
    }

    /// <summary>Writes values into the input bank under the lock, so a reader never sees half of a float.</summary>
    public void SetInput(ushort address, double value, RegisterFormat format)
    {
        lock (_lock) RegisterDecoding.Encode(value, format, Input.AsSpan(address));
    }

    public void Update(Action<ushort[], ushort[]> change)
    {
        lock (_lock) change(Holding, Input);
    }

    /// <summary>Closes every open connection, as if the network dropped.</summary>
    public void DropConnections()
    {
        lock (_lock)
        {
            foreach (var c in _clients) c.Dispose();
            _clients.Clear();
        }
    }

    private async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch { return; }
            lock (_lock) _clients.Add(client);
            _ = ServeAsync(client, ct);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            var stream = client.GetStream();
            var header = new byte[ModbusFrame.HeaderLength];
            while (!ct.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, ct);
                var rest = ModbusFrame.ParseHeader(header, out var id, out var unit);
                var pdu = new byte[rest];
                await stream.ReadExactlyAsync(pdu, ct);
                Interlocked.Increment(ref RequestCount);
                if (Silent) continue;

                var reply = Answer(pdu, unit);
                var frame = new byte[ModbusFrame.HeaderLength + reply.Length];
                BinaryPrimitives.WriteUInt16BigEndian(frame, WrongTransactionId ? unchecked((ushort)(id + 1)) : id);
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(reply.Length + 1));
                frame[6] = unit;
                reply.CopyTo(frame, ModbusFrame.HeaderLength);
                await stream.WriteAsync(frame, ct);
            }
        }
        catch
        {
            // the client went away, or we were stopped
        }
        finally
        {
            lock (_lock) _clients.Remove(client);
            client.Dispose();
        }
    }

    private byte[] Answer(byte[] pdu, byte unit)
    {
        var function = pdu.Length > 0 ? pdu[0] : (byte)0;
        byte[] Fail(byte code) => [(byte)(function | 0x80), code];

        if (unit != UnitId) return Fail(11);
        if (ExceptionCode is { } forced) return Fail(forced);
        if (function is not (ModbusFrame.ReadHoldingRegisters or ModbusFrame.ReadInputRegisters)) return Fail(1);
        if (pdu.Length != 5) return Fail(3);

        var start = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var count = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (count is 0 or > ModbusFrame.MaxRegistersPerRead) return Fail(3);
        if (start + count > 0x10000) return Fail(2);

        var bank = function == ModbusFrame.ReadHoldingRegisters ? Holding : Input;
        var reply = new byte[2 + count * 2];
        reply[0] = function;
        reply[1] = (byte)(count * 2);
        lock (_lock)
        {
            for (var i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2 + i * 2), bank[start + i]);
        }
        return reply;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        DropConnections();
        try { await _accepting; } catch { }
        _stop.Dispose();
    }
}
