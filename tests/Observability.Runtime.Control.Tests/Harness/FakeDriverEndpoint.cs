using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;

namespace Observability.Runtime.Control.Tests.Harness;

/// <summary>
/// Mock external driver capturing outgoing ACKs delivered from the router.
/// Uses an instanced GCHandle context to support concurrent test execution without static state.
/// </summary>
public sealed unsafe class FakeDriverEndpoint : IDisposable
{
    public readonly record struct ReceivedAck(ushort ClientToken, DiagnosticAckWireFrame Ack);

    private readonly ConcurrentQueue<ReceivedAck> _receivedAcks = new();
    private GCHandle _gcHandle;
    private bool _isDisposed;

    /// <summary>
    /// Opaque pointer to this instance for passing to registry registration.
    /// </summary>
    public void* Context { get; }

    public IReadOnlyCollection<ReceivedAck> ReceivedAcks => _receivedAcks;
    public bool WasStarted { get; private set; }
    public bool WasStopped { get; private set; }

    public FakeDriverEndpoint()
    {
        _gcHandle = GCHandle.Alloc(this);
        Context = (void*)GCHandle.ToIntPtr(_gcHandle);
    }

    public ControlDriverVTable CreateVTable()
    {
        return new ControlDriverVTable(
            instructControlChange: null,
            receiveControlResponse: &OnReceiveResponse,
            start: &OnStart,
            stop: &OnStop
        );
    }

    /// <summary>
    /// Convenience helper to register this fake driver into an arbitrary slot.
    /// </summary>
    public byte Register(ControlDriverRegistry registry)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return registry.RegisterDriver(Context, CreateVTable());
    }

    /// <summary>
    /// Convenience helper to register this fake driver into a well-known reserved slot.
    /// </summary>
    public void RegisterReserved(ControlDriverRegistry registry, byte driverId)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        registry.RegisterReserved(driverId, Context, CreateVTable());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OnReceiveResponse(
        void* context,
        ushort clientToken,
        DiagnosticAckWireFrame* pAck
    )
    {
        if (context == null || pAck == null)
            return;

        var endpoint = (FakeDriverEndpoint)GCHandle.FromIntPtr((IntPtr)context).Target!;
        endpoint._receivedAcks.Enqueue(new ReceivedAck(clientToken, *pAck));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int OnStart(void* context)
    {
        if (context == null)
            return -1;

        var endpoint = (FakeDriverEndpoint)GCHandle.FromIntPtr((IntPtr)context).Target!;
        endpoint.WasStarted = true;
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OnStop(void* context)
    {
        if (context == null)
            return;

        var endpoint = (FakeDriverEndpoint)GCHandle.FromIntPtr((IntPtr)context).Target!;
        endpoint.WasStopped = true;
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_gcHandle.IsAllocated)
        {
            _gcHandle.Free();
        }
    }
}
