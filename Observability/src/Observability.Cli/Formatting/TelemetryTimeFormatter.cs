using System.Diagnostics;

namespace Observability.Cli.Formatting;

public static class TelemetryTimeFormatter
{
    private const long EpochNsThreshold = 1_000_000_000_000_000_000L;

    /// <summary>
    /// Accurately formats elapsed heartbeat duration, handling both Stopwatch ticks
    /// and UTC epoch nanoseconds gracefully without negative overflows.
    /// </summary>
    public static string FormatHeartbeat(long lastTimestamp)
    {
        if (lastTimestamp <= 0) return "Never";

        double ms;
        if (lastTimestamp >= EpochNsThreshold)
        {
            // Timestamp is UTC epoch nanoseconds
            long nowNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L;
            long deltaNs = Math.Max(0, nowNs - lastTimestamp);
            ms = deltaNs / 1_000_000.0;
        }
        else
        {
            // Timestamp is CPU Stopwatch ticks
            long deltaTicks = Math.Max(0, Stopwatch.GetTimestamp() - lastTimestamp);
            ms = (deltaTicks * 1000.0) / Stopwatch.Frequency;
        }

        if (ms < 1.0) return "<1ms";
        if (ms < 1000.0) return $"{ms:F1}ms";
        if (ms < 60_000.0) return $"{ms / 1000.0:F2}s";
        return $"{ms / 60_000.0:F1}m";
    }

    /// <summary>
    /// String overload for heartbeat formatting with fallback.
    /// </summary>
    public static string FormatHeartbeat(string? timestampStr)
    {
        if (string.IsNullOrWhiteSpace(timestampStr) || !long.TryParse(timestampStr, out long ts))
            return "Never";
        return FormatHeartbeat(ts);
    }

    /// <summary>
    /// Formats a nanosecond timestamp to UTC time string.
    /// </summary>
    public static string FormatTime(long timestampNs)
    {
        if (timestampNs <= 0) return "--:--:--.---";
        long unixTicks = timestampNs / 100;
        long totalTicks = unixTicks > 500_000_000_000_000_000L ? unixTicks : DateTime.UnixEpoch.Ticks + unixTicks;
        if (totalTicks < DateTimeOffset.MinValue.Ticks || totalTicks > DateTimeOffset.MaxValue.Ticks)
            return $"{timestampNs}";
        return new DateTimeOffset(totalTicks, TimeSpan.Zero).ToString("HH:mm:ss.ffffff");
    }
}
