using Observability.Cli.Tui.State;
using Observability.Cli.Tui.Tabs;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Xunit;

namespace Observability.Cli.Tests;

public class CockpitTuiStateTests
{
    [Fact]
    public void InitialState_HasExpectedDefaults()
    {
        var state = new CockpitTuiState();

        Assert.Equal(CockpitTabType.Topology, state.ActiveTab);
        Assert.False(state.IsPaused);
        Assert.False(state.IsHistoricalMode);
        Assert.Equal(0, state.SelectedNodeId);
        Assert.Empty(state.EventsBuffer);
        Assert.Empty(state.DaemonEventsBuffer);
        Assert.Empty(state.AuditLog);
        Assert.True(state.GrepIgnoreCase);
    }

    [Fact]
    public void TabSwitching_UpdatesActiveTab()
    {
        var state = new CockpitTuiState();

        state.ActiveTab = CockpitTabType.Events;
        Assert.Equal(CockpitTabType.Events, state.ActiveTab);

        state.ActiveTab = CockpitTabType.Metrics;
        Assert.Equal(CockpitTabType.Metrics, state.ActiveTab);

        state.ActiveTab = CockpitTabType.EgressAndDrivers;
        Assert.Equal(CockpitTabType.EgressAndDrivers, state.ActiveTab);

        state.ActiveTab = CockpitTabType.ControlRpc;
        Assert.Equal(CockpitTabType.ControlRpc, state.ActiveTab);
    }

    [Fact]
    public void AddEvents_UnderCapacity_AppendsAll()
    {
        var state = new CockpitTuiState();
        var batch = new EventEnvelope[5];
        for (int i = 0; i < batch.Length; i++)
        {
            batch[i].TimestampNs = 1000 + i;
            batch[i].TemplateId = (uint)i;
        }

        state.AddEvents(batch);

        Assert.Equal(5, state.EventsBuffer.Count);
        Assert.Equal(5, state.TotalEventsCount);
        Assert.Equal(1000, state.EventsBuffer[0].TimestampNs);
        Assert.Equal(1004, state.EventsBuffer[4].TimestampNs);
    }

    [Fact]
    public void AddEvents_ExceedingCapacity_CapsAt2000AndMaintainsLatest()
    {
        var state = new CockpitTuiState();
        var batch = new EventEnvelope[1200];
        for (int i = 0; i < batch.Length; i++)
        {
            batch[i].TimestampNs = i;
        }

        // Add 1200 twice -> total 2400
        state.AddEvents(batch);
        for (int i = 0; i < batch.Length; i++)
        {
            batch[i].TimestampNs = 1200 + i;
        }
        state.AddEvents(batch);

        Assert.Equal(2000, state.EventsBuffer.Count);
        Assert.Equal(2400, state.TotalEventsCount);
        // Oldest 400 dropped: first element should be 400
        Assert.Equal(400, state.EventsBuffer[0].TimestampNs);
        Assert.Equal(2399, state.EventsBuffer[^1].TimestampNs);
    }

    [Fact]
    public void ClearEvents_EmptiesBuffer_PreservesTotalCounter()
    {
        var state = new CockpitTuiState();
        var batch = new EventEnvelope[10];
        state.AddEvents(batch);
        Assert.Equal(10, state.EventsBuffer.Count);

        state.ClearEvents();

        Assert.Empty(state.EventsBuffer);
        Assert.Equal(10, state.TotalEventsCount);
    }

    [Fact]
    public void AddDaemonEvents_ExceedingCapacity_CapsAt500()
    {
        var state = new CockpitTuiState();
        var batch = new DaemonDiagnosticEvent[300];
        for (int i = 0; i < batch.Length; i++)
        {
            batch[i] = new DaemonDiagnosticEvent
            {
                TimestampTicks = i,
                DriverId = (byte)(i % 10)
            };
        }

        state.AddDaemonEvents(batch);
        state.AddDaemonEvents(batch); // 600 total

        Assert.Equal(500, state.DaemonEventsBuffer.Count);
    }

    [Fact]
    public void AddAuditRecord_PrependsAndCapsAt100()
    {
        var state = new CockpitTuiState();

        for (int i = 0; i < 120; i++)
        {
            state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                (ushort)i,
                $"Op_{i}",
                0,
                "OK",
                DiagnosticLevel.Info,
                false
            ));
        }

        Assert.Equal(100, state.AuditLog.Count);
        // Latest inserted should be at index 0 (Op_119)
        Assert.Equal("Op_119", state.AuditLog[0].Operation);
        // Oldest retained should be Op_20
        Assert.Equal("Op_20", state.AuditLog[^1].Operation);
    }
}
