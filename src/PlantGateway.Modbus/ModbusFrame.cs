using System.Buffers.Binary;

namespace PlantGateway.Modbus;

/// <summary>
/// Builds and checks Modbus TCP frames. Kept free of sockets so every edge case can be unit tested.
/// A frame is the 7-byte MBAP header (transaction id, protocol id 0, length, unit id) followed by the PDU.
/// </summary>
public static class ModbusFrame
{
    public const int HeaderLength = 7;
    public const byte ReadHoldingRegisters = 0x03;
    public const byte ReadInputRegisters = 0x04;

    /// <summary>The spec caps one read at 125 registers so the reply fits in 253 bytes of PDU.</summary>
    public const int MaxRegistersPerRead = 125;

    public static byte[] BuildReadRequest(ushort transactionId, byte unitId, byte function, ushort start, ushort count)
    {
        if (function is not (ReadHoldingRegisters or ReadInputRegisters))
            throw new ArgumentOutOfRangeException(nameof(function), "Only register reads are supported.");
        if (count is 0 or > MaxRegistersPerRead)
            throw new ArgumentOutOfRangeException(nameof(count), $"A read takes 1 to {MaxRegistersPerRead} registers.");
        if (start + count > 0x10000)
            throw new ArgumentOutOfRangeException(nameof(start), "The read runs past address 65535.");

        var frame = new byte[HeaderLength + 5];
        var s = frame.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], 0);      // protocol id: always 0 for Modbus
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], 6);      // unit id + 5 bytes of PDU
        s[6] = unitId;
        s[7] = function;
        BinaryPrimitives.WriteUInt16BigEndian(s[8..], start);
        BinaryPrimitives.WriteUInt16BigEndian(s[10..], count);
        return frame;
    }

    /// <summary>Reads the MBAP header and returns how many bytes follow it.</summary>
    public static int ParseHeader(ReadOnlySpan<byte> header, out ushort transactionId, out byte unitId)
    {
        if (header.Length < HeaderLength) throw new ModbusProtocolException("Header is shorter than 7 bytes.");
        transactionId = BinaryPrimitives.ReadUInt16BigEndian(header);
        var protocol = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
        if (protocol != 0) throw new ModbusProtocolException($"Protocol id is {protocol}, not 0.");
        var length = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
        if (length is < 2 or > 254) throw new ModbusProtocolException($"Length field {length} is out of range.");
        unitId = header[6];
        return length - 1; // the length counts the unit id, which is already in the header
    }

    /// <summary>Turns a reply PDU into register values, or throws the exception the server sent.</summary>
    public static ushort[] ParseReadResponse(ReadOnlySpan<byte> pdu, byte expectedFunction, ushort expectedCount)
    {
        if (pdu.Length < 2) throw new ModbusProtocolException("Reply PDU is too short.");
        var function = pdu[0];
        if (function == (expectedFunction | 0x80)) throw new ModbusException(expectedFunction, pdu[1]);
        if (function != expectedFunction)
            throw new ModbusProtocolException($"Reply is for function {function}, not {expectedFunction}.");

        var byteCount = pdu[1];
        if (byteCount != expectedCount * 2 || pdu.Length != 2 + byteCount)
            throw new ModbusProtocolException($"Expected {expectedCount * 2} data bytes, got {byteCount} (PDU {pdu.Length} bytes).");

        var values = new ushort[expectedCount];
        for (var i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu[(2 + i * 2)..]);
        return values;
    }
}
