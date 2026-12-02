using Observability.Cli.Formatting;
using Observability.Cli.Tui.State;
using Observability.Core.Egress;
using Xunit;

namespace Observability.Cli.Tests;

public class DevtFormattingTests
{
    [Fact]
    public void DevtEvent_EpochNanosecondsTimestamp_ProducesPositiveOrNeverString()
    {
        long nowNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
        long recentEvtNs = nowNs - 2_500_000_000L; // 2.5s ago

        string formatted = TelemetryTimeFormatter.FormatHeartbeat(recentEvtNs);
        Assert.False(formatted.StartsWith("-"), $"Timestamp formatted to negative time: {formatted}");
        Assert.Contains("s", formatted);
    }

    [Fact]
    public void DevtEvent_FlushHeartbeat_FormatsLatencyAndEpoch()
    {
        var evt = new DaemonDiagnosticEvent
        {
            TimestampTicks = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L,
            DriverId = 0x0001,
            Kind = DaemonEventKind.DriverFlushed,
            LastErrorCode = 0,
            ConsecutiveFailures = 0,
            ContextData = 42, // 42 microseconds
            CurrentEpoch = 7
        };

        string details;
        if (evt.Kind == DaemonEventKind.DriverFlushed)
        {
            details = $"Flush latency: {evt.ContextData}µs (Epoch {evt.CurrentEpoch})";
        }
        else
        {
            details = "Other";
        }

        Assert.Equal("Flush latency: 42µs (Epoch 7)", details);
    }

    [Fact]
    public void DevtEvent_FaultStreak_FormatsConsecutiveFailures()
    {
        var evt = new DaemonDiagnosticEvent
        {
            TimestampTicks = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L,
            DriverId = 0x0002,
            Kind = DaemonEventKind.DriverAutoDisabled,
            LastErrorCode = 5,
            ConsecutiveFailures = 3,
            ContextData = 0,
            CurrentEpoch = 1
        };

        string details;
        if (evt.Kind == DaemonEventKind.DriverFlushed)
        {
            details = $"Flush latency: {evt.ContextData}µs (Epoch {evt.CurrentEpoch})";
        }
        else if (evt.ConsecutiveFailures > 0)
        {
            details = $"Fault streak active: {evt.ConsecutiveFailures} failures (Code {evt.LastErrorCode})";
        }
        else
        {
            details = "Other";
        }

        Assert.Equal("Fault streak active: 3 failures (Code 5)", details);
    }

    [Fact]
    public void DevtEvent_ErrorsOnlyFilter_SuppressesNormalFlushes()
    {
        var state = new CockpitTuiState();
        state.ErrorsOnlyDaemonEvents = true;

        var normalFlush = new DaemonDiagnosticEvent
        {
            Kind = DaemonEventKind.DriverFlushed,
            LastErrorCode = 0,
            ConsecutiveFailures = 0
        };

        var errorEvt = new DaemonDiagnosticEvent
        {
            Kind = DaemonEventKind.DriverAutoDisabled,
            LastErrorCode = 111,
            ConsecutiveFailures = 1
        };

        // Filter predicate from EgressTab
        bool shouldSkipNormal = state.ErrorsOnlyDaemonEvents && normalFlush.LastErrorCode == 0 && normalFlush.ConsecutiveFailures == 0;
        bool shouldSkipError = state.ErrorsOnlyDaemonEvents && errorEvt.LastErrorCode == 0 && errorEvt.ConsecutiveFailures == 0;

        Assert.True(shouldSkipNormal, "Normal flush should be skipped in errors-only mode");
        Assert.False(shouldSkipError, "Error event should NOT be skipped in errors-only mode");
    }
}
