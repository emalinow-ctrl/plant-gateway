using PlantGateway.Modbus;

namespace PlantGateway.Tests;

public class ModbusFrameTests
{
    [Fact]
    public void Read_request_matches_the_spec_byte_for_byte()
    {
        // Read 10 input registers from address 0x0100, transaction 0x0102, unit 0x11.
        var frame = ModbusFrame.BuildReadRequest(0x0102, 0x11, ModbusFrame.ReadInputRegisters, 0x0100, 10);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x00, 0x00, 0x00, 0x06, 0x11, 0x04, 0x01, 0x00, 0x00, 0x0A }, frame);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(126)]
    public void Read_count_outside_1_to_125_is_refused(ushort count) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusFrame.BuildReadRequest(1, 1, 4, 0, count));

    [Fact]
    public void Read_past_the_last_address_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusFrame.BuildReadRequest(1, 1, 3, 65530, 10));

    [Fact]
    public void Header_with_a_nonzero_protocol_id_is_rejected() =>
        Assert.Throws<ModbusProtocolException>(() => ModbusFrame.ParseHeader([0, 1, 0, 1, 0, 6, 1], out _, out _));

    [Fact]
    public void Header_length_counts_the_unit_id()
    {
        var rest = ModbusFrame.ParseHeader([0x12, 0x34, 0, 0, 0, 5, 7], out var id, out var unit);
        Assert.Equal((4, (ushort)0x1234, (byte)7), (rest, id, unit));
    }

    [Fact]
    public void Exception_reply_becomes_a_ModbusException_with_its_code()
    {
        var e = Assert.Throws<ModbusException>(() => ModbusFrame.ParseReadResponse([0x84, 0x02], 0x04, 1));
        Assert.Equal(2, e.ExceptionCode);
        Assert.Contains("illegal data address", e.Message);
    }

    [Fact]
    public void Reply_with_the_wrong_byte_count_is_rejected() =>
        Assert.Throws<ModbusProtocolException>(() => ModbusFrame.ParseReadResponse([0x04, 0x02, 0x00, 0x01], 0x04, 2));

    [Fact]
    public void Reply_registers_are_big_endian() =>
        Assert.Equal(new ushort[] { 0x1234, 0xABCD }, ModbusFrame.ParseReadResponse([0x03, 0x04, 0x12, 0x34, 0xAB, 0xCD], 0x03, 2));
}
