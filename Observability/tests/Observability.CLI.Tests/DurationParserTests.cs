using Observability.Cli.Configuration;
using Xunit;

namespace Observability.Cli.Tests;

public class DurationParserTests
{
    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("30s", 30 * 1000)]
    [InlineData("5m", 5 * 60 * 1000)]
    [InlineData("2h", 2 * 3600 * 1000)]
    [InlineData("1d", 24 * 3600 * 1000)]
    public void TryParse_ValidInputs_ReturnsExpectedTimeSpan(string input, double expectedTotalMs)
    {
        bool success = DurationParser.TryParse(input, out var timeSpan);

        Assert.True(success);
        Assert.Equal(expectedTotalMs, timeSpan.TotalMilliseconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("-5s")]
    [InlineData("10x")]
    public void TryParse_InvalidInputs_ReturnsFalse(string? input)
    {
        bool success = DurationParser.TryParse(input, out var timeSpan);

        Assert.False(success);
        Assert.Equal(TimeSpan.Zero, timeSpan);
    }

    [Fact]
    public void ComputeTimestampBounds_SinceProvided_ComputesRelativeLowerBound()
    {
        DurationParser.ComputeTimestampBounds(
            since: "1m",
            until: null,
            fromEpochNs: null,
            toEpochNs: null,
            out long minTs,
            out long maxTs
        );

        Assert.True(minTs > 0);
        Assert.Equal(0, maxTs);
    }

    [Fact]
    public void ComputeTimestampBounds_ExplicitEpochs_TakePrecedence()
    {
        long explicitMin = 100_000_000L;
        long explicitMax = 200_000_000L;

        DurationParser.ComputeTimestampBounds(
            since: "5m", // Should be ignored because fromEpochNs is set
            until: "1m", // Should be ignored because toEpochNs is set
            fromEpochNs: explicitMin,
            toEpochNs: explicitMax,
            out long minTs,
            out long maxTs
        );

        Assert.Equal(explicitMin, minTs);
        Assert.Equal(explicitMax, maxTs);
    }

    [Fact]
    public void ComputeTimestampBounds_BothSinceAndUntil_ComputesBoundedWindow()
    {
        DurationParser.ComputeTimestampBounds(
            since: "5m",
            until: "1m",
            fromEpochNs: null,
            toEpochNs: null,
            out long minTs,
            out long maxTs
        );

        Assert.True(minTs > 0);
        Assert.True(maxTs > 0);
        Assert.True(minTs < maxTs);
    }
}
