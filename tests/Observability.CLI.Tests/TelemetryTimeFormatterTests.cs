using System.Diagnostics;
using Observability.Cli.Formatting;
using Xunit;

namespace Observability.Cli.Tests;

public class TelemetryTimeFormatterTests
{
    [Fact]
    public void FormatHeartbeat_ZeroOrNegative_ReturnsNever()
    {
        Assert.Equal("Never", TelemetryTimeFormatter.FormatHeartbeat(0));
        Assert.Equal("Never", TelemetryTimeFormatter.FormatHeartbeat(-100));
        Assert.Equal("Never", TelemetryTimeFormatter.FormatHeartbeat((string?)null));
        Assert.Equal("Never", TelemetryTimeFormatter.FormatHeartbeat(""));
        Assert.Equal("Never", TelemetryTimeFormatter.FormatHeartbeat("invalid"));
    }

    [Fact]
    public void FormatHeartbeat_EpochNanoseconds_FormatsProperly()
    {
        // 1 second ago in epoch ns
        long nowNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
        long oneSecAgoNs = nowNs - 1_500_000_000L; // 1.5s ago

        string result = TelemetryTimeFormatter.FormatHeartbeat(oneSecAgoNs);
        Assert.Contains("s", result);

        // String overload
        string strResult = TelemetryTimeFormatter.FormatHeartbeat(oneSecAgoNs.ToString());
        Assert.Contains("s", strResult);
        Assert.StartsWith("1.5", strResult);
    }

    [Fact]
    public void FormatHeartbeat_FutureTimestamp_ClampsToZero()
    {
        // Future timestamp due to clock skew
        long nowNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
        long futureNs = nowNs + 10_000_000_000L;

        string result = TelemetryTimeFormatter.FormatHeartbeat(futureNs);
        Assert.Equal("<1ms", result);
    }

    [Fact]
    public void FormatHeartbeat_StopwatchTicks_FormatsProperly()
    {
        long nowTicks = Stopwatch.GetTimestamp();
        long twoSecAgoTicks = nowTicks - (Stopwatch.Frequency * 2);

        string result = TelemetryTimeFormatter.FormatHeartbeat(twoSecAgoTicks);
        Assert.Contains("s", result);
    }

    [Fact]
    public void FormatTime_ZeroOrNegative_ReturnsDashes()
    {
        Assert.Equal("--:--:--.---", TelemetryTimeFormatter.FormatTime(0));
        Assert.Equal("--:--:--.---", TelemetryTimeFormatter.FormatTime(-1));
    }
}
