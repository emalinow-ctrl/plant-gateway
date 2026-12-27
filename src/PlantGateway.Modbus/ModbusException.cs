namespace PlantGateway.Modbus;

/// <summary>The server answered, but with a Modbus exception code instead of data.</summary>
public sealed class ModbusException(byte functionCode, byte exceptionCode)
    : Exception($"Modbus exception {exceptionCode} ({Describe(exceptionCode)}) for function {functionCode}")
{
    public byte FunctionCode { get; } = functionCode;
    public byte ExceptionCode { get; } = exceptionCode;

    public static string Describe(byte code) => code switch
    {
        1 => "illegal function",
        2 => "illegal data address",
        3 => "illegal data value",
        4 => "server device failure",
        6 => "server device busy",
        10 => "gateway path unavailable",
        11 => "gateway target failed to respond",
        _ => "unknown",
    };
}

/// <summary>The bytes on the wire did not make a valid Modbus TCP reply.</summary>
public sealed class ModbusProtocolException(string message) : Exception(message);
