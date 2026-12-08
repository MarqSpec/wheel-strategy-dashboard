using System.Text.Json;
using MarqSpec.WheelStrategyDashboard.Api;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Json;

public sealed class UtcDateTimeOffsetConverterTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new UtcDateTimeOffsetConverter() },
    };

    private sealed record Stamped(DateTimeOffset At, DateTimeOffset? Until, DateOnly On);

    [Fact]
    public void Write_ShouldEndInZ_WhenTheValueIsUtc()
    {
        var json = JsonSerializer.Serialize(new DateTimeOffset(2026, 12, 8, 15, 15, 0, TimeSpan.Zero), Options);

        json.Should().Be("\"2026-12-08T15:15:00Z\"");
    }

    [Theory]
    [InlineData(-5, "\"2026-12-08T15:15:00Z\"")]
    [InlineData(-4, "\"2026-12-08T14:15:00Z\"")]
    [InlineData(9, "\"2026-12-08T01:15:00Z\"")]
    public void Write_ShouldConvertToUtcAndEndInZ_WhenTheValueHasAnotherOffset(int offsetHours, string expected)
    {
        var json = JsonSerializer.Serialize(new DateTimeOffset(2026, 12, 8, 10, 15, 0, TimeSpan.FromHours(offsetHours)), Options);

        json.Should().Be(expected);
    }

    [Theory]
    [InlineData(5_000_000, "\"2026-12-08T15:15:00.5Z\"")]
    [InlineData(1_230_000, "\"2026-12-08T15:15:00.123Z\"")]
    [InlineData(1_234_567, "\"2026-12-08T15:15:00.1234567Z\"")]
    [InlineData(1, "\"2026-12-08T15:15:00.0000001Z\"")]
    public void Write_ShouldKeepTheFractionTrimmed_WhenItIsNotZero(long ticks, string expected)
    {
        var at = new DateTimeOffset(2026, 12, 8, 15, 15, 0, TimeSpan.Zero).AddTicks(ticks);

        JsonSerializer.Serialize(at, Options).Should().Be(expected);
    }

    [Fact]
    public void Write_ShouldWriteNullableTimestampsInZAndNullAsNull_WhenTheyArePropertiesOfAContract()
    {
        var value = new Stamped(
            new DateTimeOffset(2026, 12, 8, 15, 15, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 8, 10, 45, 30, TimeSpan.FromHours(-5)),
            new DateOnly(2026, 12, 8));

        JsonSerializer.Serialize(value, Options)
            .Should().Be("{\"at\":\"2026-12-08T15:15:00Z\",\"until\":\"2026-12-08T15:45:30Z\",\"on\":\"2026-12-08\"}");
        JsonSerializer.Serialize(value with { Until = null }, Options).Should().Contain("\"until\":null");
    }

    [Theory]
    [InlineData("\"2026-12-08T10:15:00-05:00\"", -5)]
    [InlineData("\"2026-07-08T10:15:00-04:00\"", -4)]
    [InlineData("\"2026-12-08T15:15:00Z\"", 0)]
    [InlineData("\"2026-12-08T15:15:00+00:00\"", 0)]
    public void Read_ShouldKeepTheOffsetSent_WhenTheValueHasAnyOffset(string json, int offsetHours)
    {
        var at = JsonSerializer.Deserialize<DateTimeOffset>(json, Options);

        at.Offset.Should().Be(TimeSpan.FromHours(offsetHours));
        at.Should().Be(DateTimeOffset.Parse(json.Trim('"'), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Read_ShouldReadNull_WhenANullableTimestampIsNull()
    {
        JsonSerializer.Deserialize<Stamped>("{\"at\":\"2026-12-08T15:15:00Z\",\"until\":null,\"on\":\"2026-12-08\"}", Options)!
            .Until.Should().BeNull();
    }

    [Fact]
    public void Read_ShouldRefuse_WhenTheValueIsNotATimestamp()
    {
        var read = () => JsonSerializer.Deserialize<DateTimeOffset>("\"yesterday\"", Options);

        read.Should().Throw<JsonException>();
    }
}
