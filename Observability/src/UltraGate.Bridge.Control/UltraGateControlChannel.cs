using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.Spsc;
using Observability.Control.Client.Abstractions;
using Observability.Core.Control;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.EgressContext;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Control;

public sealed class UltraGateControlChannel : IControlChannel, IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    public unsafe struct NativeControlChannelContext
    {
        public NativeOutOfBandClusterContext* NativeOobContext;
        public NativeSpscRing<DiagnosticAckWireFrame>* AckRing;
        public ushort GateCommandProtocolId;
        public ushort GateAckProtocolId;
        public ushort TargetNodeId;
        public int IsConnected;
        public int IsDisposed;
    }

    public const int DefaultAckRingCapacity = 1024;

    private readonly unsafe NativeControlChannelContext* _context;
    private readonly UltraGateControlOptions _options;
    private int _isDisposed;

    public unsafe bool IsConnected =>
        _context != null
        && Volatile.Read(ref _context->IsConnected) == 1
        && Volatile.Read(ref _context->IsDisposed) == 0;

    public unsafe void* NativeContext => _context;
    public UltraGateControlOptions Options => _options;

    public unsafe UltraGateControlChannel(
        in OutOfBandEgressContext egressContext = default,
        ushort targetNodeId = 0,
        in UltraGateControlOptions options = default,
        int ackRingCapacity = DefaultAckRingCapacity
    )
    {
        var mutContext = egressContext;

        UltraGateControlOptions effectiveOptions =
            options == default ? UltraGateControlOptions.Default : options;
        effectiveOptions.Validate();
        _options = effectiveOptions;

        // Allocate 16-byte aligned unmanaged context slab (0 GC allocations, 0 GC handles)
        _context = (NativeControlChannelContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(NativeControlChannelContext), 16);
        NativeMemory.Clear(_context, (nuint)sizeof(NativeControlChannelContext));

        _context->NativeOobContext = mutContext.DangerousGetNativeContext();
        _context->AckRing = NativeSpscRing<DiagnosticAckWireFrame>.Allocate(ackRingCapacity);
        _context->GateCommandProtocolId = _options.GateCommandProtocolId;
        _context->GateAckProtocolId = _options.GateAckProtocolId;
        _context->TargetNodeId = targetNodeId;
        _context->IsConnected = 0;
        _context->IsDisposed = 0;
    }

    public unsafe void AttachEgress(in OutOfBandEgressContext egressContext)
    {
        ThrowIfDisposed();
        var mutContext = egressContext;
        _context->NativeOobContext = mutContext.DangerousGetNativeContext();
    }

    public unsafe void BindIngress(ClusterProtocolBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ThrowIfDisposed();

        builder.RegisterDirectNative(
            protocolId: _context->GateAckProtocolId,
            callback: &OnAckPacketReceivedNative,
            context: _context
        );
    }

    public unsafe ValueTask ConnectAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        Interlocked.Exchange(ref _context->IsConnected, 1);
        return ValueTask.CompletedTask;
    }

    public unsafe ValueTask SendCommandAsync(
        DiagnosticGateCommandWireFrame command,
        CancellationToken ct = default
    )
    {
        ThrowIfDisposed();
        if (Volatile.Read(ref _context->IsConnected) == 0)
            throw new InvalidOperationException("Control channel is not connected.");

        NativeOutOfBandClusterContext* nativeOob = _context->NativeOobContext;
        if (nativeOob == null)
            throw new InvalidOperationException("Native OutOfBandClusterContext is null.");

        ushort destNode = command.TargetNodeId != 0 ? command.TargetNodeId : _context->TargetNodeId;
        ClusterAddress dest =
            destNode != 0 ? ClusterAddress.Direct(destNode) : ClusterAddress.Broadcast();

        bool enqueued = nativeOob->TryEnqueueOutbound(
            dest,
            _context->GateCommandProtocolId,
            (byte*)&command,
            sizeof(DiagnosticGateCommandWireFrame)
        );

        if (!enqueued)
            throw new InvalidOperationException("Failed to enqueue gate command to outbound ring.");

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Synchronous fast-path: drains an ACK immediately without spinning or allocating an async state machine.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> ReceiveAckAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();

        if (TryReadAck(out var immediateAck))
        {
            return new ValueTask<DiagnosticAckWireFrame>(immediateAck);
        }

        return ReceiveAckSlowAsync(ct);
    }

    /// <summary>
    /// Safe async slow-path: Contains zero pointers and zero unsafe blocks, allowing await.
    /// </summary>
    private async ValueTask<DiagnosticAckWireFrame> ReceiveAckSlowAsync(CancellationToken ct)
    {
        var spinner = new SpinWait();

        while (!ct.IsCancellationRequested && Volatile.Read(ref _isDisposed) == 0)
        {
            if (TryReadAck(out var ack))
            {
                return ack;
            }

            if (spinner.Count < 20)
            {
                spinner.SpinOnce();
            }
            else if (spinner.Count < 40)
            {
                await Task.Yield();
                spinner.SpinOnce();
            }
            else
            {
                await Task.Delay(1, ct).ConfigureAwait(false);
            }
        }

        ct.ThrowIfCancellationRequested();
        throw new ObjectDisposedException(nameof(UltraGateControlChannel));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReadAck(out DiagnosticAckWireFrame ack)
    {
        Unsafe.SkipInit(out ack);

        unsafe
        {
            if (_context != null && _context->AckRing != null)
            {
                fixed (DiagnosticAckWireFrame* pAck = &ack)
                {
                    return _context->AckRing->Drain(new Span<DiagnosticAckWireFrame>(pAck, 1)) == 1;
                }
            }
        }

        return false;
    }

    public unsafe ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        if (_context != null)
        {
            Interlocked.Exchange(ref _context->IsConnected, 0);
        }

        return ValueTask.CompletedTask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe void OnAckPacketReceivedNative(
        ClusterTransportHeader* header,
        byte* payload,
        int payloadLength,
        void* context
    )
    {
        if (context == null || payload == null || payloadLength < sizeof(DiagnosticAckWireFrame))
            return;

        var ctx = (NativeControlChannelContext*)context;
        if (Volatile.Read(ref ctx->IsDisposed) != 0 || Volatile.Read(ref ctx->IsConnected) == 0)
            return;

        if (ctx->AckRing != null)
        {
            ref readonly var ack = ref *(DiagnosticAckWireFrame*)payload;
            ctx->AckRing->TryEnqueue(in ack);
        }
    }

    private unsafe void ThrowIfDisposed()
    {
        if (_context == null || Volatile.Read(ref _context->IsDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(UltraGateControlChannel));
        }
    }

    public unsafe void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        if (_context != null)
        {
            Volatile.Write(ref _context->IsConnected, 0);
            Volatile.Write(ref _context->IsDisposed, 1);

            if (_context->AckRing != null)
            {
                NativeSpscRing<DiagnosticAckWireFrame>.Free(_context->AckRing);
                _context->AckRing = null;
            }

            NativeMemory.AlignedFree(_context);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
