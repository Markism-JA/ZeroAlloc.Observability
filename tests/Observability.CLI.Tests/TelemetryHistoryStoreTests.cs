using Observability.Cli.History;
using Observability.Cli.Tui.State;
using Observability.Core;
using Observability.Core.Events;
using Xunit;

namespace Observability.Cli.Tests;

public class TelemetryHistoryStoreTests : IDisposable
{
    private readonly string _tempFile;

    public TelemetryHistoryStoreTests()
    {
        _tempFile = Path.Combine(Path.GetTempPath(), $"telemetry_history_test_{Guid.NewGuid():N}.bin");
    }

    public void Dispose()
    {
        if (File.Exists(_tempFile))
        {
            try { File.Delete(_tempFile); } catch { }
        }
    }

    [Fact]
    public void ResolveDefaultHistoryPath_ReturnsExpectedPath()
    {
        var custom = TelemetryHistoryStore.ResolveDefaultHistoryPath("/custom/dir/history.bin");
        Assert.Equal(Path.GetFullPath("/custom/dir/history.bin"), custom);

        var def = TelemetryHistoryStore.ResolveDefaultHistoryPath();
        Assert.EndsWith(".echoes/telemetry_history.bin", def.Replace('\\', '/'));
    }

    [Fact]
    public void SaveAndLoad_RoundtripsEventsAndAuditRecords()
    {
        var state1 = new CockpitTuiState();
        lock (state1.Lock)
        {
            state1.EventsBuffer.Add(new EventEnvelope
            {
                TimestampNs = 1700000000123456789L,
                NodeId = 1,
                HighwayId = 2,
                Level = 3,
                TemplateId = 0xABCD,
                Arg0 = 100,
                Arg1 = 200
            });
            state1.EventsBuffer.Add(new EventEnvelope
            {
                TimestampNs = 1700000000987654321L,
                NodeId = 2,
                HighwayId = 0,
                Level = 1,
                TemplateId = 0x1234,
                Arg0 = 300,
                Arg1 = 400
            });

            state1.AuditLog.Add(new RpcAuditRecord(
                new DateTime(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc),
                1,
                "SetLevel(Info)",
                0,
                "Success",
                DiagnosticLevel.Info,
                false
            ));
        }

        bool saveOk = TelemetryHistoryStore.TrySave(_tempFile, state1);
        Assert.True(saveOk);
        Assert.True(File.Exists(_tempFile));

        var state2 = new CockpitTuiState();
        bool loadOk = TelemetryHistoryStore.TryLoad(_tempFile, state2);
        Assert.True(loadOk);

        lock (state2.Lock)
        {
            Assert.Equal(2, state2.EventsBuffer.Count);
            Assert.Equal(1700000000123456789L, state2.EventsBuffer[0].TimestampNs);
            Assert.Equal(1, state2.EventsBuffer[0].NodeId);
            Assert.Equal(2, state2.EventsBuffer[0].HighwayId);
            Assert.Equal(3, state2.EventsBuffer[0].Level);
            Assert.Equal(0xABCDu, state2.EventsBuffer[0].TemplateId);
            Assert.Equal(100u, state2.EventsBuffer[0].Arg0);
            Assert.Equal(200u, state2.EventsBuffer[0].Arg1);

            Assert.Equal(1700000000987654321L, state2.EventsBuffer[1].TimestampNs);
            Assert.Equal(2, state2.EventsBuffer[1].NodeId);

            Assert.Single(state2.AuditLog);
            var audit = state2.AuditLog[0];
            Assert.Equal(1, audit.NodeId);
            Assert.Equal("SetLevel(Info)", audit.Operation);
            Assert.Equal(0, audit.StatusCode);
            Assert.Equal("Success", audit.StatusText);
            Assert.Equal(DiagnosticLevel.Info, audit.ActiveLevel);
            Assert.False(audit.HasOverrides);
        }
    }

    [Fact]
    public void Save_TruncatesToMaxEvents_RetainingLatest()
    {
        var state1 = new CockpitTuiState();
        lock (state1.Lock)
        {
            for (int i = 0; i < 20; i++)
            {
                state1.EventsBuffer.Add(new EventEnvelope
                {
                    TimestampNs = i * 1_000_000L,
                    NodeId = (ushort)i,
                    TemplateId = (uint)i
                });
            }
        }

        // Limit to 5
        bool saveOk = TelemetryHistoryStore.TrySave(_tempFile, state1, maxEvents: 5);
        Assert.True(saveOk);

        var state2 = new CockpitTuiState();
        bool loadOk = TelemetryHistoryStore.TryLoad(_tempFile, state2);
        Assert.True(loadOk);

        lock (state2.Lock)
        {
            Assert.Equal(5, state2.EventsBuffer.Count);
            // Should be the latest 5: 15, 16, 17, 18, 19
            Assert.Equal(15, state2.EventsBuffer[0].NodeId);
            Assert.Equal(19, state2.EventsBuffer[4].NodeId);
        }
    }

    [Fact]
    public void Load_NonExistentFile_ReturnsFalse()
    {
        var state = new CockpitTuiState();
        bool loadOk = TelemetryHistoryStore.TryLoad("/path/to/nonexistent/history.bin", state);
        Assert.False(loadOk);
    }

    [Fact]
    public void Load_CorruptedHeader_ReturnsFalse()
    {
        File.WriteAllBytes(_tempFile, new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01, 0x00 });
        var state = new CockpitTuiState();
        bool loadOk = TelemetryHistoryStore.TryLoad(_tempFile, state);
        Assert.False(loadOk);
    }
}
