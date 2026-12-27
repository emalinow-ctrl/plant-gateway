using PlantGateway.Modbus;

namespace PlantGateway.Tests;

public class RegisterDecodingTests
{
    [Fact]
    public void Float32_high_word_first()
    {
        // 1850.5 is 0x44E75000
        Assert.Equal(1850.5, RegisterDecoding.Decode([0x44E7, 0x5000], RegisterFormat.Float32));
    }

    [Fact]
    public void Float32_word_swapped() =>
        Assert.Equal(1850.5, RegisterDecoding.Decode([0x5000, 0x44E7], RegisterFormat.Float32WordSwapped));

    [Fact]
    public void Int16_is_signed() =>
        Assert.Equal(-72, RegisterDecoding.Decode([unchecked((ushort)-72)], RegisterFormat.Int16));

    [Theory]
    [InlineData(RegisterFormat.Float32, -61.25)]
    [InlineData(RegisterFormat.Float32WordSwapped, 3600.0)]
    [InlineData(RegisterFormat.Int16, -130)]
    [InlineData(RegisterFormat.UInt16, 65535)]
    public void Encode_and_decode_round_trip(RegisterFormat format, double value)
    {
        var regs = new ushort[2];
        RegisterDecoding.Encode(value, format, regs);
        Assert.Equal(value, RegisterDecoding.Decode(regs, format));
    }
}
