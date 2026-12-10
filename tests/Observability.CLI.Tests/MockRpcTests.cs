using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Tui.State;
using Observability.Core;
using Xunit;

namespace Observability.Cli.Tests;

public class MockRpcTests
{
    [Fact]
    public void ObservabilityContext_IsMockMode_Honored()
    {
        var config = new ObsConfig();
        var ctxMock = new ObservabilityContext(config, null, DriverManifestRepository.Empty, null, false, isMockMode: true);
        Assert.True(ctxMock.IsMockMode);

        var ctxReal = new ObservabilityContext(config, null, DriverManifestRepository.Empty, null, false, isMockMode: false);
        Assert.False(ctxReal.IsMockMode);
    }

    [Fact]
    public void CockpitTuiState_AddAuditRecord_CapsAt100Entries()
    {
        var state = new CockpitTuiState();

        for (int i = 0; i < 150; i++)
        {
            state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                (ushort)i,
                $"Op{i}",
                0,
                $"Status{i}",
                DiagnosticLevel.Info,
                false
            ));
        }

        lock (state.Lock)
        {
            Assert.Equal(100, state.AuditLog.Count);
            // Index 0 is the newest (i=149), and index 99 is the 100th newest (i=50)
            Assert.Equal(149, state.AuditLog[0].NodeId);
            Assert.Equal(50, state.AuditLog[99].NodeId);
        }
    }

    [Theory]
    [InlineData("0", DiagnosticLevel.Off, true)]
    [InlineData("1", DiagnosticLevel.Critical, true)]
    [InlineData("2", DiagnosticLevel.Error, true)]
    [InlineData("3", DiagnosticLevel.Warning, true)]
    [InlineData("4", DiagnosticLevel.Info, true)]
    [InlineData("5", DiagnosticLevel.Debug, true)]
    [InlineData("6", DiagnosticLevel.Trace, true)]
    [InlineData("Info", DiagnosticLevel.Info, true)]
    [InlineData("info", DiagnosticLevel.Info, true)]
    [InlineData("Warn", DiagnosticLevel.Warning, true)]
    [InlineData("Warning", DiagnosticLevel.Warning, true)]
    [InlineData("DEBUG", DiagnosticLevel.Debug, true)]
    [InlineData("Critical", DiagnosticLevel.Critical, true)]
    [InlineData("Crit", DiagnosticLevel.Critical, false)] // Exact name or alias
    [InlineData("invalid", DiagnosticLevel.Off, false)]
    public void LevelParsing_MatchesExpectedDiagnosticLevel(string input, DiagnosticLevel expected, bool succeeds)
    {
        bool parsedOk = TryParseLevel(input, out var actual);
        Assert.Equal(succeeds, parsedOk);
        if (succeeds)
        {
            Assert.Equal(expected, actual);
        }
    }

    private static bool TryParseLevel(string? input, out DiagnosticLevel level)
    {
        if (byte.TryParse(input, out byte num) && num <= (byte)DiagnosticLevel.Trace)
        {
            level = (DiagnosticLevel)num;
            return true;
        }

        if (Enum.TryParse<DiagnosticLevel>(input, ignoreCase: true, out var parsed))
        {
            level = parsed;
            return true;
        }

        if (string.Equals(input, "Warn", StringComparison.OrdinalIgnoreCase))
        {
            level = DiagnosticLevel.Warning;
            return true;
        }

        level = DiagnosticLevel.Off;
        return false;
    }
}
