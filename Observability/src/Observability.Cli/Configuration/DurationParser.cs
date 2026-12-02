using System.Globalization;

namespace Observability.Cli.Configuration;

public static class DurationParser
{
    public static bool TryParse(string? input, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        input = input.Trim().ToLowerInvariant();

        if (input.EndsWith("ms"))
        {
            if (double.TryParse(input[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) && ms > 0)
            {
                result = TimeSpan.FromMilliseconds(ms);
                return true;
            }
            return false;
        }

        if (input.EndsWith('s'))
        {
            if (double.TryParse(input[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0)
            {
                result = TimeSpan.FromSeconds(s);
                return true;
            }
            return false;
        }

        if (input.EndsWith('m'))
        {
            if (double.TryParse(input[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m) && m > 0)
            {
                result = TimeSpan.FromMinutes(m);
                return true;
            }
            return false;
        }

        if (input.EndsWith('h'))
        {
            if (double.TryParse(input[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && h > 0)
            {
                result = TimeSpan.FromHours(h);
                return true;
            }
            return false;
        }

        if (input.EndsWith('d'))
        {
            if (double.TryParse(input[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0)
            {
                result = TimeSpan.FromDays(d);
                return true;
            }
            return false;
        }

        // Fallback standard TimeSpan parsing (e.g. 00:05:00)
        return TimeSpan.TryParse(input, CultureInfo.InvariantCulture, out result);
    }

    public static void ComputeTimestampBounds(
        string? since,
        string? until,
        long? fromEpochNs,
        long? toEpochNs,
        out long minTimestampNs,
        out long maxTimestampNs
    )
    {
        minTimestampNs = 0;
        maxTimestampNs = 0;

        long nowUnixNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;

        if (fromEpochNs.HasValue && fromEpochNs.Value > 0)
        {
            minTimestampNs = fromEpochNs.Value;
        }
        else if (!string.IsNullOrEmpty(since) && TryParse(since, out var sinceSpan))
        {
            long sinceNs = (long)(sinceSpan.TotalMilliseconds * 1_000_000.0);
            minTimestampNs = Math.Max(0, nowUnixNs - sinceNs);
        }

        if (toEpochNs.HasValue && toEpochNs.Value > 0)
        {
            maxTimestampNs = toEpochNs.Value;
        }
        else if (!string.IsNullOrEmpty(until) && TryParse(until, out var untilSpan))
        {
            long untilNs = (long)(untilSpan.TotalMilliseconds * 1_000_000.0);
            maxTimestampNs = Math.Max(0, nowUnixNs - untilNs);
        }
    }
}
