using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Probe.Gating;
using Observability.Runtime.Probe.Hosting;
using Observability.Runtime.Probe.Sinks;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.EgressContext;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Probe;

/// <summary>
/// Unmanaged bridge connecting <see cref="ProbeHost"/> telemetry sinks and diagnostic gate controller
/// to UltraGate out-of-band cluster transport. Supports pre-construction and late-binding of cluster egress.
/// </summary>
public sealed unsafe class ProbeEgressBridge : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    public struct NativeProbeEgressContext
    {
        public NativeOutOfBandClusterContext* NativeOobContext;
        public ushort TelemetryBatchProtocolId;
        public ushort GateCommandProtocolId;
        public ushort GateAckProtocolId;
        public ushort EgressServicePoolId;
        public ushort TargetEgressNodeId;
        public byte HasDirectTarget;
        public byte HasController;
        private fixed byte _reserved[4];
        public DiagnosticGateController Controller;
    }

    private readonly NativeProbeEgressContext* _context;
    private readonly UltraGateProbeOptions _options;
    private int _isDisposed;

    public UltraGateProbeOptions Options => _options;
    public NativeProbeEgressContext* ContextPointer => _context;
    public bool IsBound => _context != null && _context->NativeOobContext != null;

    /// <summary>
    /// Constructs a pre-allocated unmanaged bridge before ClusterHost exists.
    /// Allows ProbeHost to boot first and feed its telemetry contexts into ClusterHostOptions.
    /// </summary>
    public ProbeEgressBridge(in UltraGateProbeOptions options = default)
    {
        UltraGateProbeOptions effectiveOptions =
            options == default ? UltraGateProbeOptions.Default : options;
        effectiveOptions.Validate();
        _options = effectiveOptions;

        _context = (NativeProbeEgressContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(NativeProbeEgressContext), 16);
        NativeMemory.Clear(_context, (nuint)sizeof(NativeProbeEgressContext));

        _context->NativeOobContext = null;
        _context->TelemetryBatchProtocolId = _options.TelemetryBatchProtocolId;
        _context->GateCommandProtocolId = _options.GateCommandProtocolId;
        _context->GateAckProtocolId = _options.GateAckProtocolId;
        _context->EgressServicePoolId = (ushort)(
            _options.EgressServicePoolId & ClusterAddress.IdMask
        );

        if (_options.TargetEgressNodeId.HasValue)
        {
            _context->TargetEgressNodeId = _options.TargetEgressNodeId.Value;
            _context->HasDirectTarget = 1;
        }
        else
        {
            _context->HasDirectTarget = 0;
        }
    }

    /// <summary>
    /// Direct binding constructor when an active OutOfBandEgressContext is already available.
    /// </summary>
    public ProbeEgressBridge(
        OutOfBandEgressContext egressContext,
        in UltraGateProbeOptions options = default
    )
        : this(in options)
    {
        BindClusterContext(egressContext);
    }

    /// <summary>
    /// Late-binds the materialized cluster out-of-band egress context to this bridge.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindClusterContext(OutOfBandEgressContext egressContext)
    {
        ThrowIfDisposed();
        _context->NativeOobContext = egressContext.DangerousGetNativeContext();
    }

    /// <summary>
    /// Attaches the initialized gate controller to receive remote commands.
    /// </summary>
    public void AttachController(in DiagnosticGateController controller)
    {
        ThrowIfDisposed();
        _context->Controller = controller;
        _context->HasController = 1;
    }

    /// <summary>
    /// Produces pure C-ABI <see cref="ProbeSinks"/> wired to the UltraGate egress pipeline.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ProbeSinks CreateSinks()
    {
        ThrowIfDisposed();

        return new ProbeSinks(
            EventSink: new UnmanagedObservabilityBatchSink(&EmitTelemetryBatchNative, _context),
            MetricSink: new UnmanagedObservabilityBatchSink(&EmitTelemetryBatchNative, _context),
            FlushSink: new UnmanagedFlushSink(&FlushNative, _context),
            GateResponseSink: new UnmanagedGateResponseSink(&EmitGateAckNative, _context)
        );
    }

    #region UltraGate Ingress Registration

    /// <summary>
    /// Registers an ingress route on UltraGate to receive incoming diagnostic gate commands.
    /// Can be registered directly into ClusterProtocolBuilder during the Assembly Phase.
    /// </summary>
    public ClusterProtocolBuilder BindIngress(
        ClusterProtocolBuilder builder,
        IngressBackpressurePolicy? backpressurePolicy = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ThrowIfDisposed();

        builder.RegisterDirectNative(
            protocolId: _options.GateCommandProtocolId,
            callback: &OnGateCommandPacketReceivedNative,
            context: _context
        );

        return builder;
    }

    #endregion

    #region Native C-ABI Callbacks

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EmitTelemetryBatchNative(byte* batchPtr, int totalWireBytes, void* context)
    {
        if (batchPtr == null || totalWireBytes <= 0 || context == null)
            return;

        var ctx = (NativeProbeEgressContext*)context;
        if (ctx->NativeOobContext == null)
            return;

        ClusterAddress destination =
            ctx->HasDirectTarget != 0
                ? ClusterAddress.Direct(ctx->TargetEgressNodeId)
                : ClusterAddress.Anycast(ctx->EgressServicePoolId);

        ctx->NativeOobContext->TryEnqueueOutbound(
            destination,
            ctx->TelemetryBatchProtocolId,
            batchPtr,
            totalWireBytes
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FlushNative(void* context)
    {
        if (context == null)
            return;

        var ctx = (NativeProbeEgressContext*)context;
        if (ctx->NativeOobContext != null)
        {
            ctx->NativeOobContext->AggregatorHandle.WakeIfSleeping();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EmitGateAckNative(
        ushort returnRouteToken,
        DiagnosticAckWireFrame* pAck,
        void* context
    )
    {
        if (pAck == null || context == null)
            return;

        var ctx = (NativeProbeEgressContext*)context;
        if (ctx->NativeOobContext == null)
            return;

        ClusterAddress destination = (ClusterAddress)returnRouteToken;
        ctx->NativeOobContext->TryEnqueueOutbound(
            destination,
            ctx->GateAckProtocolId,
            (byte*)pAck,
            sizeof(DiagnosticAckWireFrame)
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OnGateCommandPacketReceivedNative(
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

        var ctx = (NativeProbeEgressContext*)context;
        if (ctx->HasController == 0)
            return;

        var pCmd = (DiagnosticGateCommandWireFrame*)payload;
        ushort returnRouteToken = header != null ? header->SourceNodeAddress.RawValue : (ushort)0;

        ctx->Controller.IngestGateCommand(pCmd, returnRouteToken);
    }

    #endregion

    #region Lifecycle

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ProbeEgressBridge));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        if (_context != null)
        {
            NativeMemory.AlignedFree(_context);
        }
    }

    #endregion
}
