using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Sink;

namespace Observability.Runtime.Control.Tests.Harness;

/// <summary>
/// Mock engine gate adapter capturing unmanaged commands and emitting ACKs.
/// </summary>
public sealed unsafe class FakeGateAdapter : IDisposable
{
    public readonly record struct EnqueuedCommand(
        ushort RouteToken,
        DiagnosticGateCommandWireFrame Command
    );

    private readonly ConcurrentQueue<EnqueuedCommand> _receivedCommands = new();
    private GCHandle _selfHandle;
    private readonly void* _context;
    private int _shouldSucceed = 1;
    private bool _isDisposed;

    public IReadOnlyCollection<EnqueuedCommand> ReceivedCommands => _receivedCommands;

    public bool EnqueueResult
    {
        get => Volatile.Read(ref _shouldSucceed) == 1;
        set => Volatile.Write(ref _shouldSucceed, value ? 1 : 0);
    }

    public FakeGateAdapter()
    {
        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        _context = (void*)GCHandle.ToIntPtr(_selfHandle);
    }

    public UnmanagedCommandSink AcquireCommandSink()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        return new UnmanagedCommandSink(context: _context, tryEnqueue: &TryEnqueueCommand);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TryEnqueueCommand(
        void* context,
        ushort returnRouteToken,
        DiagnosticGateCommandWireFrame* pCmd
    )
    {
        if (context == null || pCmd == null)
            return 0;

        var adapter = (FakeGateAdapter)GCHandle.FromIntPtr((IntPtr)context).Target!;
        if (!adapter.EnqueueResult)
            return 0;

        adapter._receivedCommands.Enqueue(new EnqueuedCommand(returnRouteToken, *pCmd));
        return 1;
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }
}
