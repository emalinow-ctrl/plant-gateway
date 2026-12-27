namespace PlantGateway.Tests;

public class AlarmTests
{
    private static readonly TagOptions Level = new() { Name = "main_drum_level", AlarmLow = -60, AlarmHigh = 70, Deadband = 5 };

    [Theory]
    [InlineData(0, AlarmState.Normal)]
    [InlineData(-61, AlarmState.Low)]
    [InlineData(71, AlarmState.High)]
    public void Value_outside_a_limit_raises_an_alarm(double value, AlarmState expected) =>
        Assert.Equal(expected, Alarms.Next(AlarmState.Normal, value, Level));

    [Fact]
    public void Low_alarm_holds_until_the_value_clears_the_deadband()
    {
        Assert.Equal(AlarmState.Low, Alarms.Next(AlarmState.Low, -57, Level));   // back inside, but within 5 mm
        Assert.Equal(AlarmState.Normal, Alarms.Next(AlarmState.Low, -54, Level));
    }

    [Fact]
    public void High_alarm_holds_until_the_value_clears_the_deadband()
    {
        Assert.Equal(AlarmState.High, Alarms.Next(AlarmState.High, 66, Level));
        Assert.Equal(AlarmState.Normal, Alarms.Next(AlarmState.High, 64, Level));
    }

    [Fact]
    public void Tag_without_limits_is_always_normal() =>
        Assert.Equal(AlarmState.Normal, Alarms.Next(AlarmState.Normal, 1e9, new TagOptions { Name = "flow" }));
}

public class BackoffTests
{
    [Fact]
    public void Doubles_up_to_the_cap_and_resets()
    {
        var b = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2, 4, 5, 5], Enumerable.Range(0, 5).Select(_ => b.Next().TotalSeconds));
        b.Reset();
        Assert.Equal(1, b.Next().TotalSeconds);
    }
}
