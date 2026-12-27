namespace PlantGateway.Modbus;

public enum RegisterFormat
{
    /// <summary>One register, signed.</summary>
    Int16,
    /// <summary>One register, unsigned.</summary>
    UInt16,
    /// <summary>Two registers, IEEE 754, high word first ("ABCD"), the most common layout.</summary>
    Float32,
    /// <summary>Two registers, IEEE 754, low word first ("CDAB"), used by many PLCs.</summary>
    Float32WordSwapped,
}

public static class RegisterDecoding
{
    public static int Width(RegisterFormat format) => format is RegisterFormat.Float32 or RegisterFormat.Float32WordSwapped ? 2 : 1;

    public static double Decode(ReadOnlySpan<ushort> registers, RegisterFormat format) => format switch
    {
        RegisterFormat.Int16 => unchecked((short)registers[0]),
        RegisterFormat.UInt16 => registers[0],
        RegisterFormat.Float32 => BitConverter.UInt32BitsToSingle(((uint)registers[0] << 16) | registers[1]),
        RegisterFormat.Float32WordSwapped => BitConverter.UInt32BitsToSingle(((uint)registers[1] << 16) | registers[0]),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The reverse of <see cref="Decode"/>, for servers and tests.</summary>
    public static void Encode(double value, RegisterFormat format, Span<ushort> into)
    {
        switch (format)
        {
            case RegisterFormat.Int16:
                into[0] = unchecked((ushort)(short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue));
                break;
            case RegisterFormat.UInt16:
                into[0] = (ushort)Math.Clamp(Math.Round(value), 0, ushort.MaxValue);
                break;
            case RegisterFormat.Float32:
            case RegisterFormat.Float32WordSwapped:
                var bits = BitConverter.SingleToUInt32Bits((float)value);
                var (hi, lo) = ((ushort)(bits >> 16), (ushort)bits);
                (into[0], into[1]) = format == RegisterFormat.Float32 ? (hi, lo) : (lo, hi);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }
}
