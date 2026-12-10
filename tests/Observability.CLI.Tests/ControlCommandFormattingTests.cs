using Observability.Cli.Commands.Ctl;
using Observability.Core;
using Observability.Core.Control;
using Xunit;

namespace Observability.Cli.Tests;

public class ControlCommandFormattingTests : CtlCommandBase<CtlStatusSettings>
{
    protected override Task<int> ExecuteAsync(
        Spectre.Console.Cli.CommandContext context,
        CtlStatusSettings settings,
        CancellationToken cancellationToken
    ) => Task.FromResult(0);

    [Theory]
    [InlineData("0", true, DiagnosticLevel.Off)]
    [InlineData("1", true, DiagnosticLevel.Critical)]
    [InlineData("2", true, DiagnosticLevel.Error)]
    [InlineData("3", true, DiagnosticLevel.Warning)]
    [InlineData("4", true, DiagnosticLevel.Info)]
    [InlineData("5", true, DiagnosticLevel.Debug)]
    [InlineData("6", true, DiagnosticLevel.Trace)]
    [InlineData("Trace", true, DiagnosticLevel.Trace)]
    [InlineData("DEBUG", true, DiagnosticLevel.Debug)]
    [InlineData("info", true, DiagnosticLevel.Info)]
    [InlineData("Warn", true, DiagnosticLevel.Warning)]
    [InlineData("Warning", true, DiagnosticLevel.Warning)]
    [InlineData("Error", true, DiagnosticLevel.Error)]
    [InlineData("Critical", true, DiagnosticLevel.Critical)]
    [InlineData("Off", true, DiagnosticLevel.Off)]
    [InlineData("InvalidLevel", false, DiagnosticLevel.Off)]
    [InlineData("99", false, DiagnosticLevel.Off)]
    public void TryParseLevel_VariousInputs_ResolvesAccurately(string input, bool expectedSuccess, DiagnosticLevel expectedLevel)
    {
        bool success = TryParseLevel(input, out var level);

        Assert.Equal(expectedSuccess, success);
        if (expectedSuccess)
        {
            Assert.Equal(expectedLevel, level);
        }
    }

    [Theory]
    [InlineData(DiagnosticStatusCode.Ok, "Ok")]
    [InlineData(DiagnosticStatusCode.OkNoOp, "OkNoOp (state already active)")]
    [InlineData(DiagnosticStatusCode.InvalidMagic, "InvalidMagic - Corrupted wire frame magic")]
    [InlineData(DiagnosticStatusCode.AbiVersionMismatch, "AbiVersionMismatch - Incompatible wire protocol version")]
    [InlineData(DiagnosticStatusCode.HighwayOutOfRange, "HighwayOutOfRange - Target highway ID exceeds node configured ring capacity")]
    [InlineData(DiagnosticStatusCode.InvalidLevel, "InvalidLevel - Severity level out of bounds")]
    public void GetStatusDescription_KnownCodes_ReturnsAccurateDescriptions(sbyte code, string expectedSubstring)
    {
        string desc = GetStatusDescription(code);
        Assert.Contains(expectedSubstring, desc);
    }

    [Fact]
    public void DiagnosticGateCommandWireFrame_Fields_PackCorrectly()
    {
        var frame = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 42,
            Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
            TargetNodeId = 3,
            Level = (byte)DiagnosticLevel.Debug
        };

        Assert.Equal(42u, frame.CorrelationId);
        Assert.Equal(DiagnosticGateWireOpcode.SetGlobalLevel, frame.Opcode);
        Assert.Equal(3, frame.TargetNodeId);
        Assert.Equal((byte)DiagnosticLevel.Debug, frame.Level);
    }

    [Fact]
    public void DiagnosticAckWireFrame_Fields_PackCorrectly()
    {
        var ack = new DiagnosticAckWireFrame
        {
            CorrelationId = 99,
            StatusCode = DiagnosticStatusCode.Ok,
            OpCode = DiagnosticGateWireOpcode.QueryState,
            ActiveLevel = (byte)DiagnosticLevel.Info,
            HasOverrides = 1,
            RespondingNodeId = 2
        };

        Assert.Equal(99u, ack.CorrelationId);
        Assert.Equal(DiagnosticStatusCode.Ok, ack.StatusCode);
        Assert.Equal(DiagnosticGateWireOpcode.QueryState, ack.OpCode);
        Assert.Equal((byte)DiagnosticLevel.Info, ack.ActiveLevel);
        Assert.Equal(1, ack.HasOverrides);
        Assert.Equal(2, ack.RespondingNodeId);
    }
}
