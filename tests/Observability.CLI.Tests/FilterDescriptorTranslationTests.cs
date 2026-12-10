using Observability.Core;
using Observability.Reader.Filtering;
using Xunit;

namespace Observability.Cli.Tests;

public class FilterDescriptorTranslationTests
{
    [Fact]
    public void EventFilterDescriptor_Default_HasExpectedWildcards()
    {
        var filter = EventFilterDescriptor.CreateDefault();

        Assert.Equal(0xFFFF, filter.TargetNodeId);
        Assert.Equal(0xFF, filter.TargetHighwayId);
        Assert.Equal(DiagnosticLevel.Trace, filter.MinLevel);
        Assert.Equal(DiagnosticLevel.Off, filter.MaxLevel);
        Assert.Equal(0UL, filter.Arg0Bitmask);
        Assert.Equal(0UL, filter.Arg1Bitmask);
        Assert.Equal(0L, filter.MinTimestampNs);
        Assert.Equal(0L, filter.MaxTimestampNs);
        Assert.False(filter.InvertMatch);
    }

    [Fact]
    public void EventFilterDescriptor_BitmasksAndLevels_SetProperly()
    {
        var filter = EventFilterDescriptor.CreateDefault();
        filter.TargetNodeId = 2;
        filter.TargetHighwayId = 1;
        filter.MinLevel = DiagnosticLevel.Warning;
        filter.MaxLevel = DiagnosticLevel.Error;
        filter.Arg0Bitmask = 0xFF00;
        filter.Arg0Expected = 0xAA00;
        filter.Arg1Bitmask = 0x0001;
        filter.Arg1Expected = 0x0001;
        filter.MinTimestampNs = 1000L;
        filter.MaxTimestampNs = 5000L;
        filter.InvertMatch = true;

        Assert.Equal(2, filter.TargetNodeId);
        Assert.Equal(1, filter.TargetHighwayId);
        Assert.Equal(DiagnosticLevel.Warning, filter.MinLevel);
        Assert.Equal(DiagnosticLevel.Error, filter.MaxLevel);
        Assert.Equal(0xFF00UL, filter.Arg0Bitmask);
        Assert.Equal(0xAA00UL, filter.Arg0Expected);
        Assert.Equal(0x0001UL, filter.Arg1Bitmask);
        Assert.Equal(0x0001UL, filter.Arg1Expected);
        Assert.Equal(1000L, filter.MinTimestampNs);
        Assert.Equal(5000L, filter.MaxTimestampNs);
        Assert.True(filter.InvertMatch);
    }

    [Fact]
    public void DaemonEventFilterDescriptor_DefaultAndProperties_WorkAsExpected()
    {
        var filter = DaemonEventFilterDescriptor.CreateDefault();

        Assert.Equal(0xFFFF, filter.TargetNodeId);
        Assert.Equal(0xFFFF, filter.TargetDriverId);
        Assert.False(filter.OnlyErrors);
        Assert.Equal(0u, filter.MinConsecutiveFailures);

        filter.TargetNodeId = 1;
        filter.TargetDriverId = 3;
        filter.OnlyErrors = true;
        filter.MinConsecutiveFailures = 5;

        Assert.Equal(1, filter.TargetNodeId);
        Assert.Equal(3, filter.TargetDriverId);
        Assert.True(filter.OnlyErrors);
        Assert.Equal(5u, filter.MinConsecutiveFailures);
    }

    [Fact]
    public void DriverMetricFilterDescriptor_DefaultAndProperties_WorkAsExpected()
    {
        var filter = DriverMetricFilterDescriptor.CreateDefault();

        Assert.Equal(0xFFFF, filter.TargetNodeId);
        Assert.Equal(0xFFFF, filter.TargetDriverId);
        Assert.False(filter.OnlyWithTraffic);
        Assert.False(filter.InvertMatch);

        filter.TargetNodeId = 0;
        filter.TargetDriverId = 1;
        filter.OnlyWithTraffic = true;
        filter.InvertMatch = true;

        Assert.Equal(0, filter.TargetNodeId);
        Assert.Equal(1, filter.TargetDriverId);
        Assert.True(filter.OnlyWithTraffic);
        Assert.True(filter.InvertMatch);
    }

    [Fact]
    public void DefaultFilterDescriptors_MatchLiveShmRecordsForArbitraryNodesAndSlotZero()
    {
        var metricFilter = MetricFilterDescriptor.CreateDefault();
        var driverFilter = DriverMetricFilterDescriptor.CreateDefault();
        var daemonFilter = DaemonEventFilterDescriptor.CreateDefault();

        Assert.Equal(0xFFFF, metricFilter.TargetNodeId);
        Assert.Equal(0xFF, metricFilter.TargetHighwayId);
        Assert.Equal(0xFFFFFFFFU, metricFilter.TargetMetricTypeId);
        Assert.Equal(0U, metricFilter.MinMetricTypeId);
        Assert.Equal(uint.MaxValue, metricFilter.MaxMetricTypeId);

        var sampleFrame = new Observability.Core.Metrics.MetricSnapshotFrame
        {
            HighwayId = 0,
            TimestampNs = 1_000_000L,
            PayloadSize = 32
        };
        Assert.True(metricFilter.Matches(in sampleFrame, nodeId: 30, metricTypeId: 0x305D1556));

        // Verify that default-constructed struct (without CreateDefault) fails to match Node 30,
        // proving why CreateDefault() is required in live SHM polling
        var uninitializedMetricFilter = new MetricFilterDescriptor();
        Assert.False(uninitializedMetricFilter.Matches(in sampleFrame, nodeId: 30, metricTypeId: 0x305D1556));

        Assert.Equal(0xFFFF, driverFilter.TargetNodeId);
        Assert.Equal(0xFFFF, driverFilter.TargetDriverId);
        Assert.Equal(0xFFFF, daemonFilter.TargetNodeId);
        Assert.Equal(0xFFFF, daemonFilter.TargetDriverId);
    }
}
