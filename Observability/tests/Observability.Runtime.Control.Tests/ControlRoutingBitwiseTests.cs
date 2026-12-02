using Observability.Core.Control;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;

namespace Observability.Runtime.Control.Tests;

public unsafe class ControlRoutingBitwiseTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 4095)]
    [InlineData(7, 0)]
    [InlineData(7, 4095)]
    [InlineData(3, 1024)]
    [InlineData(15, 2048)] // Max 4-bit driver ID boundary
    public void RouteToken_PackingAndUnpacking_PreservesValuesWithoutCollisions(
        byte driverId,
        ushort clientToken
    )
    {
        // Act: Pack into 16-bit integer
        ushort packedToken = (ushort)(
            ((driverId & ControlRouter.RouteTokenDriverMask) << ControlRouter.RouteTokenDriverShift)
            | (clientToken & ControlRouter.RouteTokenClientMask)
        );

        // Assert: Unpack and verify both sides
        byte unpackedDriverId = (byte)(
            (packedToken >> ControlRouter.RouteTokenDriverShift)
            & ControlRouter.RouteTokenDriverMask
        );
        ushort unpackedClientToken = (ushort)(packedToken & ControlRouter.RouteTokenClientMask);

        Assert.Equal(driverId, unpackedDriverId);
        Assert.Equal(clientToken, unpackedClientToken);
    }

    [Fact]
    public void StructLayout_SinkSizes_PassInRegisters()
    {
        // Enforce 16-byte maximum for dual 64-bit general-purpose register passing
        Assert.Equal(16, sizeof(UnmanagedCommandSink));
        Assert.Equal(16, sizeof(UnmanagedAckSink));
    }

    [Fact]
    public void UnmanagedCommandSink_NullInstance_ReturnsFalseGracefully()
    {
        var nullSink = UnmanagedCommandSink.Null;
        var command = new DiagnosticGateCommandWireFrame();

        // Command ingress returns bool (success / drop)
        bool result = nullSink.Enqueue(1234, in command);

        Assert.False(result);
        Assert.False(nullSink.IsBound);
    }

    [Fact]
    public void UnmanagedAckSink_NullInstance_DoesNotFaultAndDropsSilently()
    {
        var nullSink = UnmanagedAckSink.Null;
        var ack = new DiagnosticAckWireFrame();

        // Outbound ACK returns void; must not throw or fault
        nullSink.Ack(1234, in ack);

        Assert.False(nullSink.IsBound);
    }
}
