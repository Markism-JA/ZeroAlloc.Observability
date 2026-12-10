using Observability.Cli.Tui.State;
using Xunit;

namespace Observability.Cli.Tests;

public class CockpitMockDataProviderTests
{
    [Fact]
    public void SeedInitialState_PopulatesInitialClusterAndEgress()
    {
        var provider = new CockpitMockDataProvider();
        var state = new CockpitTuiState();
        provider.SeedInitialState(state);

        Assert.NotEmpty(state.DiscoveredNodes);
        Assert.NotEmpty(state.ActiveHighways);
        Assert.NotEmpty(state.MetricSlots);
        Assert.NotEmpty(state.DriverSlots);
        Assert.True(state.HasDaemonMetrics);
        Assert.True(state.DiscoveredNodes.Count >= 2);
    }

    [Fact]
    public void Tick_GeneratesEventsAndUpdatesMetrics()
    {
        var provider = new CockpitMockDataProvider();
        var state = new CockpitTuiState();
        provider.SeedInitialState(state);

        int initialEvents = state.EventsBuffer.Count;
        ulong initialBytes = state.CurrentDaemonMetrics.TotalBytesDrained;

        provider.Tick(state);

        Assert.True(state.EventsBuffer.Count > initialEvents);
        Assert.True(state.CurrentDaemonMetrics.TotalBytesDrained > initialBytes);
    }
}
