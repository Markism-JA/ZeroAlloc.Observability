using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.Sink;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Egress;

/// <summary>
/// High-throughput unmanaged ingress bridge demuxing UltraGate cluster telemetry packets
/// into <see cref="EgressHost"/> ingestion sinks.
/// </summary>
public sealed unsafe class EgressIngressBridge : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    public struct NativeEgressBridgeContext
    {
        public UnmanagedEgressIngestSink IngestSink;
        public byte* StagingSlab;
        public int StagingSlotCapacity;
        public int StagingSlotMask;
        public int MaxBatchBytes;
        public long EnqueueSequence;
        public ushort TelemetryBatchProtocolId;
    }

    private readonly NativeEgressBridgeContext* _context;
    private readonly UltraGateEgressOptions _options;
    private int _isDisposed;

    public UltraGateEgressOptions Options => _options;
    public NativeEgressBridgeContext* ContextPointer => _context;

    public EgressIngressBridge(
        in UnmanagedEgressIngestSink ingestSink,
        in UltraGateEgressOptions options = default
    )
    {
        UltraGateEgressOptions effectiveOptions =
            options == default ? UltraGateEgressOptions.Default : options;
        effectiveOptions.Validate();
        _options = effectiveOptions;

        _context = (NativeEgressBridgeContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(NativeEgressBridgeContext), 16);
        NativeMemory.Clear(_context, (nuint)sizeof(NativeEgressBridgeContext));

        int capacity = _options.StagingSlotCapacity;
        int maxBytes = _options.MaxBatchBytes;
        nuint slabBytes = (nuint)((long)capacity * maxBytes);

        byte* stagingSlab = (byte*)NativeMemory.AlignedAlloc(slabBytes, 64);
        NativeMemory.Clear(stagingSlab, slabBytes);

        *_context = new NativeEgressBridgeContext
        {
            IngestSink = ingestSink,
            StagingSlab = stagingSlab,
            StagingSlotCapacity = capacity,
            StagingSlotMask = capacity - 1,
            MaxBatchBytes = maxBytes,
            EnqueueSequence = 0,
            TelemetryBatchProtocolId = _options.TelemetryBatchProtocolId,
        };
    }

    #region UltraGate Ingress Registration

    /// <summary>
    /// Registers ingress packet routes on UltraGate to demultiplex incoming telemetry batches into Egress.
    /// </summary>
    public ClusterProtocolBuilder BindIngress(
        ClusterProtocolBuilder builder,
        IngressBackpressurePolicy? backpressurePolicy = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ThrowIfDisposed();

        builder.RegisterDirectNative(
            protocolId: _options.TelemetryBatchProtocolId,
            callback: &OnTelemetryBatchPacketReceivedNative,
            context: _context
        );

        return builder;
    }

    #endregion

    #region Native Ingress Callbacks

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OnTelemetryBatchPacketReceivedNative(
        ClusterTransportHeader* header,
        byte* payload,
        int payloadLength,
        void* context
    )
    {
        if (
            context == null
            || payload == null
            || payloadLength < ObservabilityBatchHeader.HeaderSize
        )
            return;

        var ctx = (NativeEgressBridgeContext*)context;
        if (payloadLength > ctx->MaxBatchBytes)
            return;

        long seq = Interlocked.Increment(ref ctx->EnqueueSequence) - 1;
        int slotIndex = (int)(seq & ctx->StagingSlotMask);
        byte* slotPtr = ctx->StagingSlab + ((long)slotIndex * ctx->MaxBatchBytes);

        Buffer.MemoryCopy(payload, slotPtr, ctx->MaxBatchBytes, payloadLength);

        ctx->IngestSink.Enqueue(slotPtr, payloadLength);
    }

    #endregion

    #region Lifecycle

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(EgressIngressBridge));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        if (_context != null)
        {
            if (_context->StagingSlab != null)
            {
                NativeMemory.AlignedFree(_context->StagingSlab);
                _context->StagingSlab = null;
            }

            NativeMemory.AlignedFree(_context);
        }
    }

    #endregion
}
