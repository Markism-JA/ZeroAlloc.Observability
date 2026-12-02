using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Sink;

namespace Observability.Runtime.Control.Router;

public sealed unsafe class ControlRouter : IDisposable
{
    public const int RouteTokenDriverShift = 12;
    public const ushort RouteTokenDriverMask = 0x000F;
    public const ushort RouteTokenClientMask = 0x0FFF;

    private readonly ControlOptions _options;
    private readonly ControlDriverRegistry _driverRegistry;
    private ControlAckContext* _ackContext;

    private UnmanagedCommandSink _commandSink;
    private int _isDisposed;
    private int _isRunning;

    public ushort NodeId => _options.NodeId;
    public ControlDriverRegistry Drivers => _driverRegistry;
    public ControlOptions Options => _options;
    public bool IsRunning => _isRunning == 1;

    public ControlRouter(ControlDriverRegistry driverRegistry, in ControlOptions options)
    {
        options.Validate();
        _options = options;
        _driverRegistry = driverRegistry ?? throw new ArgumentNullException(nameof(driverRegistry));

        // Allocate 64-byte aligned ack context
        _ackContext = (ControlAckContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(ControlAckContext), 64);
        NativeMemory.Clear(_ackContext, (nuint)sizeof(ControlAckContext));

        _ackContext->Slots = _driverRegistry.DangerousGetSlotsPointer();
        _ackContext->MaxDrivers = ControlDriverRegistry.MaxDrivers;
        _ackContext->IsActive = 1;
        _ackContext->ActiveOperations = 0;
        _ackContext->RefCount = 2; // Router + Sink
    }

    /// <summary>
    /// Gets the unmanaged command sink bound to this router.
    /// </summary>
    public ref readonly UnmanagedCommandSink CommandSink => ref _commandSink;

    /// <summary>
    /// Produces the unmanaged ACK sink for the ack ingestion.
    /// </summary>
    public UnmanagedAckSink AcquireAckSink()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        return new UnmanagedAckSink(context: _ackContext, emitAck: &ControlAckDispatch.FastEmitAck);
    }

    /// <summary>
    /// Binds the command ingress sink provided by the engine/gate.
    /// </summary>
    public void BindCommandSink(in UnmanagedCommandSink commandSink)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        _commandSink = commandSink;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte DispatchCommand(ushort returnRouteToken, DiagnosticGateCommandWireFrame* pCmd)
    {
        if (pCmd == null)
            return DiagnosticStatusCode.MalformedPayload;

        if (Volatile.Read(ref _isRunning) == 0)
            return DiagnosticStatusCode.PreconditionFailed;

        if (!_commandSink.Enqueue(returnRouteToken, in *pCmd))
            return DiagnosticStatusCode.PreconditionFailed;

        return DiagnosticStatusCode.Ok;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
            return;

        if (!_commandSink.IsBound)
            throw new InvalidOperationException(
                "Cannot start ControlHost: Command sink is not bound."
            );

        _driverRegistry.StartAll();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        Interlocked.Exchange(ref _isRunning, 0);

        if (_ackContext != null)
        {
            // Phase 1: Circuit breaker rejects incoming ACKs immediately
            Volatile.Write(ref _ackContext->IsActive, 0);

            // Phase 2: Quiesce in-flight FastEmitAck callers before modifying slots
            SpinWait spinner = default;
            while (Volatile.Read(ref _ackContext->ActiveOperations) > 0)
            {
                spinner.SpinOnce();
            }
        }

        // Phase 3: Safely stop and dispose of driver slots once callers are drained
        _driverRegistry.StopAll();
        _driverRegistry.Dispose();

        // Phase 4: Drop router's reference to the tombstone
        ReleaseAckContext(_ackContext);
        _ackContext = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ReleaseAckContext(ControlAckContext* ptr)
    {
        if (ptr != null && Interlocked.Decrement(ref ptr->RefCount) == 0)
        {
            NativeMemory.AlignedFree(ptr);
        }
    }
}
