using System.Runtime.CompilerServices;
using Memory.Collections.CircularWindow;
using Observability.Client.Events;

namespace Observability.Client.Sinks;

/// <summary>
/// Driver sink bridging drained event frames directly into an unmanaged NativeCircularWindow.
/// Supports zero-copy concurrent inspection from Unity/UI threads via the per-slot Seqlock protocol.
/// </summary>
public sealed unsafe class CircularWindowSink : IDisposable
{
    private readonly NativeCircularWindow<ClientLogWindowItem>* _window;
    private readonly bool _ownsWindow;
    private uint _registeredSinkId = uint.MaxValue;
    private ClientSinkRegistry? _boundRegistry;
    private bool _isDisposed;

    public NativeCircularWindow<ClientLogWindowItem>* WindowPtr => _window;

    public CircularWindowSink(int capacity = 2048)
    {
        _window = NativeCircularWindow<ClientLogWindowItem>.Allocate(capacity);
        _ownsWindow = true;
    }

    public CircularWindowSink(NativeCircularWindow<ClientLogWindowItem>* externalWindow)
    {
        if (externalWindow == null)
            throw new ArgumentNullException(nameof(externalWindow));

        _window = externalWindow;
        _ownsWindow = false;
    }

    public void RegisterWith(ClientSinkRegistry registry)
    {
        if (_isDisposed)
            ThrowDisposed();

        var vtable = new ClientSinkVTable(
            pushFrame: &OnPushFrame,
            flush: null,
            start: null,
            stop: null
        );

        _boundRegistry = registry;
        _registeredSinkId = registry.RegisterSink(_window, in vtable);
    }

    private static int OnPushFrame(
        void* context,
        ClientEventWireHeader* header,
        byte* utf8Payload,
        int payloadLength
    )
    {
        var window = (NativeCircularWindow<ClientLogWindowItem>*)context;
        if (window == null)
            return -1;

        var span = new ReadOnlySpan<byte>(utf8Payload, payloadLength);
        var item = new ClientLogWindowItem(
            header->TimestampNs,
            header->ChannelId,
            header->ClientId,
            header->HighwayId,
            (DiagnosticLevel)header->Level,
            span
        );

        window->Append(in item);
        return ClientSinkVTable.Success;
    }

    public int ReadLatest(Span<ClientLogWindowItem> destination)
    {
        if (_isDisposed)
            ThrowDisposed();

        if (destination.IsEmpty || _window == null)
            return 0;

        fixed (ClientLogWindowItem* destPtr = destination)
        {
            return _window->ReadLatest(destPtr, destination.Length);
        }
    }

    public int QueryFiltered(
        Span<ClientLogWindowItem> destination,
        void* filterContext,
        delegate* <void*, ClientLogWindowItem*, int> predicate
    )
    {
        if (_isDisposed)
            ThrowDisposed();

        if (destination.IsEmpty || _window == null)
            return 0;

        fixed (ClientLogWindowItem* destPtr = destination)
        {
            return _window->QueryFiltered(destPtr, destination.Length, filterContext, predicate);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_boundRegistry != null && _registeredSinkId != uint.MaxValue)
        {
            _boundRegistry.UnregisterSink(_registeredSinkId);
            _boundRegistry = null;
        }

        if (_ownsWindow && _window != null)
        {
            NativeCircularWindow<ClientLogWindowItem>.Free(_window);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(CircularWindowSink));
    }
}
