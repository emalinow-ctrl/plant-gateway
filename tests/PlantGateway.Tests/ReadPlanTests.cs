using PlantGateway.Modbus;

namespace PlantGateway.Tests;

public class ReadPlanTests
{
    [Fact]
    public void Nearby_tags_share_one_read()
    {
        var plan = ReadPlan.For([(0, RegisterFormat.Float32), (2, RegisterFormat.Float32), (8, RegisterFormat.Int16)]);
        Assert.Equal([new ReadBlock(0, 9)], plan);
    }

    [Fact]
    public void A_wide_gap_starts_a_new_read()
    {
        var plan = ReadPlan.For([(0, RegisterFormat.Float32), (100, RegisterFormat.Float32)], maxGap: 8);
        Assert.Equal([new ReadBlock(0, 2), new ReadBlock(100, 2)], plan);
    }

    [Fact]
    public void No_read_is_longer_than_125_registers()
    {
        var tags = Enumerable.Range(0, 80).Select(i => ((ushort)(2 * i), RegisterFormat.Float32));
        var plan = ReadPlan.For(tags);
        Assert.All(plan, b => Assert.InRange(b.Count, 1, 125));
        Assert.Equal(160, plan.Sum(b => b.Count));
    }

    [Fact]
    public void Order_of_tags_does_not_matter()
    {
        var plan = ReadPlan.For([(10, RegisterFormat.Float32), (0, RegisterFormat.Float32)]);
        Assert.Equal([new ReadBlock(0, 12)], plan);
    }
}
