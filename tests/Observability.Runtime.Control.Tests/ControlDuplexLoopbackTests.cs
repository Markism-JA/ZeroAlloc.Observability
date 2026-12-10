using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using Observability.Runtime.Control.Tests.Harness;

namespace Observability.Runtime.Control.Tests;

public unsafe class ControlDuplexLoopbackTests : IDisposable
{
    private readonly ControlDriverRegistry _driverRegistry = new();
    private readonly FakeGateAdapter _gateAdapter = new();
    private readonly FakeDriverEndpoint _driverEndpoint = new();
    private readonly ControlRouter _router;
    private readonly byte _driverId;

    public ControlDuplexLoopbackTests()
    {
        _driverId = _driverEndpoint.Register(_driverRegistry);
        _router = new ControlRouter(_driverRegistry, ControlOptions.Default);
        _router.BindCommandSink(_gateAdapter.AcquireCommandSink());
        _router.Start();
    }

    public void Dispose()
    {
        _router.Dispose();
        _gateAdapter.Dispose();
        _driverRegistry.Dispose();
        _driverEndpoint.Dispose();
    }

    [Fact]
    public void FullDuplexRoundTrip_PreservesTokensAndPayloads()
    {
        ushort clientToken = 101;
        ushort returnRouteToken = (ushort)(
            (
                (_driverId & ControlRouter.RouteTokenDriverMask)
                << ControlRouter.RouteTokenDriverShift
            ) | (clientToken & ControlRouter.RouteTokenClientMask)
        );

        var command = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 0xDEADBEEF,
            Opcode = DiagnosticGateWireOpcode.SetHighwayLevel,
            HighwayId = 2,
            Level = 3,
            Flags = 0x01,
            TargetNodeId = 42,
        };

        // 1. Dispatch command from driver into router
        sbyte status = _router.DispatchCommand(returnRouteToken, &command);
        Assert.Equal(DiagnosticStatusCode.Ok, status);

        // 2. Verify engine adapter received the command frame exactly as sent
        Assert.Single(_gateAdapter.ReceivedCommands);
        var enqueued = _gateAdapter.ReceivedCommands.First();
        Assert.Equal(returnRouteToken, enqueued.RouteToken);
        Assert.Equal(command.CorrelationId, enqueued.Command.CorrelationId);
        Assert.Equal(command.Opcode, enqueued.Command.Opcode);
        Assert.Equal(command.HighwayId, enqueued.Command.HighwayId);
        Assert.Equal(command.Level, enqueued.Command.Level);
        Assert.Equal(command.Flags, enqueued.Command.Flags);
        Assert.Equal(command.TargetNodeId, enqueued.Command.TargetNodeId);

        // 3. Engine responds with an ACK via router's ACK sink
        UnmanagedAckSink ackSink = _router.AcquireAckSink();
        var ack = new DiagnosticAckWireFrame
        {
            CorrelationId = enqueued.Command.CorrelationId,
            StatusCode = DiagnosticStatusCode.Ok,
            OpCode = enqueued.Command.Opcode,
            ActiveLevel = enqueued.Command.Level,
            HasOverrides = 1,
            RespondingNodeId = enqueued.Command.TargetNodeId,
        };

        ackSink.Ack(enqueued.RouteToken, in ack);

        // 4. Verify driver received ACK back with decoded clientToken
        Assert.Single(_driverEndpoint.ReceivedAcks);
        var receivedAck = _driverEndpoint.ReceivedAcks.First();
        Assert.Equal(clientToken, receivedAck.ClientToken);
        Assert.Equal(ack.CorrelationId, receivedAck.Ack.CorrelationId);
        Assert.Equal(ack.StatusCode, receivedAck.Ack.StatusCode);
        Assert.Equal(ack.OpCode, receivedAck.Ack.OpCode);
        Assert.Equal(ack.ActiveLevel, receivedAck.Ack.ActiveLevel);
        Assert.Equal(ack.HasOverrides, receivedAck.Ack.HasOverrides);
        Assert.Equal(ack.RespondingNodeId, receivedAck.Ack.RespondingNodeId);
    }

    [Fact]
    public void DispatchCommand_WhenGateQueueFull_ReturnsPreconditionFailed()
    {
        _gateAdapter.EnqueueResult = false;

        var command = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 1,
            Opcode = DiagnosticGateWireOpcode.QueryState,
        };

        sbyte status = _router.DispatchCommand(0x1001, &command);

        Assert.Equal(DiagnosticStatusCode.PreconditionFailed, status);
        Assert.Empty(_gateAdapter.ReceivedCommands);
    }

    [Fact]
    public void DispatchCommand_WithNullPointer_ReturnsMalformedPayload()
    {
        sbyte status = _router.DispatchCommand(0x1001, null);

        Assert.Equal(DiagnosticStatusCode.MalformedPayload, status);
        Assert.Empty(_gateAdapter.ReceivedCommands);
    }
}
