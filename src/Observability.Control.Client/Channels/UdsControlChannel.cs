using System.Buffers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Observability.Control.Client.Abstractions;
using Observability.Core.Control;

namespace Observability.Control.Client.Channels;

public sealed class UdsControlChannel : IControlChannel
{
    public const int FrameSizeBytes = 16;

    private readonly string _socketPath;
    private readonly Lock _lifecycleLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private Socket? _socket;
    private bool _isDisposed;

    public bool IsConnected => _socket?.Connected ?? false;
    public string SocketPath => _socketPath;

    public UdsControlChannel(ushort nodeId, string? appScope = null)
        : this(
            UdsEndpointResolver.ResolveClientSocketPath(
                nodeId,
                appScope ?? UdsEndpointResolver.DefaultAppScope
            )
        ) { }

    public UdsControlChannel(string socketPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        _socketPath = socketPath;
    }

    public async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        lock (_lifecycleLock)
        {
            if (_socket is { Connected: true })
                return;

            _socket?.Dispose();
            _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        }

        var endpoint = new UnixDomainSocketEndPoint(_socketPath);
        await _socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public async ValueTask SendCommandAsync(
        DiagnosticGateCommandWireFrame command,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        Socket socket = EnsureConnected();

        byte[] buffer = ArrayPool<byte>.Shared.Rent(FrameSizeBytes);
        try
        {
            // Synchronous unsafe blit isolated before the await suspension point
            PackCommand(in command, buffer);

            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await socket
                    .SendAsync(buffer.AsMemory(0, FrameSizeBytes), SocketFlags.None, ct)
                    .ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public async ValueTask<DiagnosticAckWireFrame> ReceiveAckAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        Socket socket = EnsureConnected();

        byte[] buffer = ArrayPool<byte>.Shared.Rent(FrameSizeBytes);
        try
        {
            int totalRead = 0;
            while (totalRead < FrameSizeBytes)
            {
                int bytesRead = await socket
                    .ReceiveAsync(
                        buffer.AsMemory(totalRead, FrameSizeBytes - totalRead),
                        SocketFlags.None,
                        ct
                    )
                    .ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    throw new SocketException((int)SocketError.ConnectionReset);
                }

                totalRead += bytesRead;
            }

            // Synchronous unsafe unpack isolated after the await suspension point
            return UnpackAck(buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        lock (_lifecycleLock)
        {
            if (_socket != null)
            {
                try
                {
                    _socket.Shutdown(SocketShutdown.Both);
                }
                catch { }
                _socket.Close();
                _socket.Dispose();
                _socket = null;
            }
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        _sendLock.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Socket EnsureConnected()
    {
        Socket? socket = _socket;
        if (socket is not { Connected: true })
        {
            throw new InvalidOperationException(
                "Control channel is not connected. Call ConnectAsync() first."
            );
        }
        return socket;
    }

    #region Isolated Unsafe Blitters

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void PackCommand(
        in DiagnosticGateCommandWireFrame command,
        byte[] destination
    )
    {
        fixed (DiagnosticGateCommandWireFrame* pCmd = &command)
        fixed (byte* pDst = destination)
        {
            Unsafe.CopyBlockUnaligned(pDst, pCmd, FrameSizeBytes);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe DiagnosticAckWireFrame UnpackAck(byte[] source)
    {
        DiagnosticAckWireFrame ack;
        fixed (byte* pSrc = source)
        {
            Unsafe.CopyBlockUnaligned(&ack, pSrc, FrameSizeBytes);
        }
        return ack;
    }

    #endregion
}
