using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.EgressContext;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Control;

public sealed unsafe class UltraGateControlBridge : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    public struct NativeControlBridgeContext
    {
        public NativeOutOfBandClusterContext* NativeOobContext;
        public UnmanagedCommandSink RouterCommandSink;
        public ushort GateAckProtocolId;
        public ushort GateCommandProtocolId;
        public ushort RouteTokenClientMask;
        public byte DriverId;
        public byte RouteTokenDriverShift;
    }

    private readonly ControlRouter _router;
    private readonly NativeControlBridgeContext* _context;
    private readonly byte _driverId;
    private readonly UltraGateControlOptions _options;
    private int _isDisposed;

    public byte DriverId => _driverId;
    public UltraGateControlOptions Options => _options;
    public NativeControlBridgeContext* Context => _context;

    public UltraGateControlBridge(
        ControlRouter router,
        in OutOfBandEgressContext egressContext = default,
        in UltraGateControlOptions options = default
    )
    {
        ArgumentNullException.ThrowIfNull(router);

        UltraGateControlOptions effectiveOptions =
            options == default ? UltraGateControlOptions.Default : options;
        effectiveOptions.Validate();

        _router = router;
        _options = effectiveOptions;
        _driverId = _options.DriverId;

        _context = (NativeControlBridgeContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(NativeControlBridgeContext), 16);
        NativeMemory.Clear(_context, (nuint)sizeof(NativeControlBridgeContext));

        _context->NativeOobContext = egressContext.DangerousGetNativeContext();
        _context->RouterCommandSink = router.CommandSink;
        _context->GateAckProtocolId = _options.GateAckProtocolId;
        _context->GateCommandProtocolId = _options.GateCommandProtocolId;
        _context->DriverId = _driverId;
        _context->RouteTokenDriverShift = ControlRouter.RouteTokenDriverShift;
        _context->RouteTokenClientMask = ControlRouter.RouteTokenClientMask;

        var vTable = new ControlDriverVTable(
            instructControlChange: null,
            receiveControlResponse: &OnReceiveControlResponseNative,
            start: &OnStartTransportNative,
            stop: &OnStopTransportNative
        );

        _router.Drivers.RegisterReserved(_driverId, _context, in vTable);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AttachEgress(in OutOfBandEgressContext egressContext)
    {
        ThrowIfDisposed();
        _context->NativeOobContext = egressContext.DangerousGetNativeContext();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RefreshCommandSink()
    {
        ThrowIfDisposed();
        _context->RouterCommandSink = _router.CommandSink;
    }

    public ClusterProtocolBuilder BindIngress(
        ClusterProtocolBuilder builder,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ThrowIfDisposed();

        builder.RegisterDirectNative(
            protocolId: _context->GateCommandProtocolId,
            callback: &OnCommandPacketReceivedNative,
            context: _context
        );

        return builder;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OnReceiveControlResponseNative(
        void* context,
        ushort returnRouteToken,
        DiagnosticAckWireFrame* pAck
    )
    {
        if (context == null || pAck == null)
            return;

        var ctx = (NativeControlBridgeContext*)context;
        if (ctx->NativeOobContext == null)
            return;

        ClusterAddress dest = returnRouteToken;
        ctx->NativeOobContext->TryEnqueueOutbound(
            dest,
            ctx->GateAckProtocolId,
            (byte*)pAck,
            sizeof(DiagnosticAckWireFrame)
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OnCommandPacketReceivedNative(
        ClusterTransportHeader* header,
        byte* payload,
        int payloadLength,
        void* context
    )
    {
        if (
            context == null
            || payload == null
            || payloadLength < sizeof(DiagnosticGateCommandWireFrame)
        )
            return;

        var ctx = (NativeControlBridgeContext*)context;

        ushort sourceNode = header != null ? header->SourceNodeAddress.RawValue : (ushort)0;
        ushort clientToken = (ushort)(sourceNode & ctx->RouteTokenClientMask);
        ushort returnRouteToken = (ushort)(
            (ctx->DriverId << ctx->RouteTokenDriverShift) | clientToken
        );

        ctx->RouterCommandSink.Enqueue(
            returnRouteToken,
            in *(DiagnosticGateCommandWireFrame*)payload
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int OnStartTransportNative(void* context) => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OnStopTransportNative(void* context) { }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            throw new ObjectDisposedException(nameof(UltraGateControlBridge));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        _router.Drivers.Unregister(_driverId);

        if (_context != null)
        {
            NativeMemory.AlignedFree(_context);
        }
    }
}
