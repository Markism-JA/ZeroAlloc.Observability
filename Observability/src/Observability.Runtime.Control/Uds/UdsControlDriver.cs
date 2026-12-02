using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Platform.Diagnostics;

namespace Observability.Runtime.Control.Uds;

public sealed class UdsControlDriver : IDisposable
{
    public const int FrameSizeBytes = 16;

    private readonly ControlRouter _router;
    private readonly string _socketPath;
    private readonly int _maxClients;
    private readonly int _listenBacklog;
    private readonly byte _driverId;

    private readonly Socket?[] _clientSlots;
    private readonly Lock _slotLock = new();

    private GCHandle _gcHandle;
    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private int _isDisposed;

    public string SocketPath => _socketPath;
    public byte DriverId => _driverId;

    public unsafe UdsControlDriver(ControlRouter router, in UdsControlDriverOptions options)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _maxClients = options.MaxClients;
        _listenBacklog = options.ListenBacklog;
        _driverId = UdsControlDriverOptions.DefaultUdsDriverId;
        _socketPath =
            options.SocketPath
            ?? UdsEndpointResolver.ResolveServerSocketPath(_router.NodeId, options.AppScope);
        _clientSlots = new Socket?[_maxClients + 1]; // 1-based indexing; slot 0 reserved

        // Allocate instance anchor for unmanaged dispatch
        _gcHandle = GCHandle.Alloc(this);
        void* context = (void*)GCHandle.ToIntPtr(_gcHandle);

        var vTable = new ControlDriverVTable(
            instructControlChange: null,
            receiveControlResponse: &OnReceiveControlResponse,
            start: &OnStartTransport,
            stop: &OnStopTransport
        );

        // Register instance context alongside VTable
        _router.Drivers.RegisterReserved(_driverId, context, in vTable);
    }

    #region Lifecycle

    private int Start()
    {
        if (Volatile.Read(ref _isDisposed) != 0 || _listener != null)
            return 0;

        try
        {
            string? directory = Path.GetDirectoryName(_socketPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            if (File.Exists(_socketPath))
                File.Delete(_socketPath);

            _cts = new CancellationTokenSource();
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
            _listener.Listen(_listenBacklog);

            _ = AcceptLoopAsync(_listener, _cts.Token);
            return 0;
        }
        catch
        {
            CleanupSocket();
            return -1;
        }
    }

    private void Stop()
    {
        _cts?.Cancel();

        lock (_slotLock)
        {
            for (int i = 1; i <= _maxClients; i++)
                DisconnectClientUnsafe((ushort)i);
        }

        if (_listener != null)
        {
            try
            {
                _listener.Close();
            }
            catch { }
            _listener = null;
        }

        CleanupSocket();
        _cts?.Dispose();
        _cts = null;
    }

    private void CleanupSocket()
    {
        try
        {
            if (File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch { }
    }

    #endregion

    #region Ingress Pipeline

    private async Task AcceptLoopAsync(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Volatile.Read(ref _isDisposed) == 0)
        {
            try
            {
                Socket client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                ushort slot = AssignClientSlot(client);

                if (slot == 0)
                {
                    client.Close();
                    continue;
                }

                _ = RunClientReaderAsync(client, slot, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // Benign shutdown race: socket closed by Stop() while AcceptAsync was pending
                if (ct.IsCancellationRequested || Volatile.Read(ref _isDisposed) != 0)
                    break;

                NativeDiagnostics.FailFast(
                    "[Observability] FATAL: UDS control plane listener crashed unexpectedly. Terminating process.\n"u8
                );
            }
        }
    }

    private async Task RunClientReaderAsync(Socket client, ushort clientToken, CancellationToken ct)
    {
        byte[] buffer = new byte[FrameSizeBytes];

        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _isDisposed) == 0)
            {
                int totalRead = 0;
                while (totalRead < FrameSizeBytes)
                {
                    int bytesRead = await client
                        .ReceiveAsync(
                            buffer.AsMemory(totalRead, FrameSizeBytes - totalRead),
                            SocketFlags.None,
                            ct
                        )
                        .ConfigureAwait(false);

                    if (bytesRead == 0)
                        return;

                    totalRead += bytesRead;
                }

                DispatchFrame(clientToken, buffer);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        catch (Exception)
        {
            // Benign shutdown: client reader interrupted during active teardown
            if (ct.IsCancellationRequested || Volatile.Read(ref _isDisposed) != 0)
                return;

            NativeDiagnostics.FailFast(
                "[Observability] FATAL: UDS client reader crashed unexpectedly during command ingestion. Terminating process.\n"u8
            );
        }
        finally
        {
            DisconnectClient(clientToken);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe void DispatchFrame(ushort clientToken, byte[] buffer)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            return;

        fixed (byte* pBuffer = buffer)
        {
            var pCmd = (DiagnosticGateCommandWireFrame*)pBuffer;

            ushort returnRouteToken = (ushort)(
                (_driverId << ControlRouter.RouteTokenDriverShift)
                | (clientToken & ControlRouter.RouteTokenClientMask)
            );

            _router.DispatchCommand(returnRouteToken, pCmd);
        }
    }

    #endregion

    #region Egress (ACK Delivery)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe void SendResponse(ushort clientToken, DiagnosticAckWireFrame* pAck)
    {
        if (
            Volatile.Read(ref _isDisposed) != 0
            || clientToken == 0
            || clientToken > _maxClients
            || pAck == null
        )
            return;

        Socket? client;
        lock (_slotLock)
        {
            client = _clientSlots[clientToken];
        }

        if (client == null || !client.Connected)
            return;

        try
        {
            var span = new ReadOnlySpan<byte>(pAck, sizeof(DiagnosticAckWireFrame));
            client.Send(span, SocketFlags.None);
        }
        catch (SocketException)
        {
            DisconnectClient(clientToken);
        }
        catch (Exception)
        {
            if (Volatile.Read(ref _isDisposed) != 0)
                return;

            NativeDiagnostics.FailFast(
                "[Observability] FATAL: UDS control plane driver crashed unexpectedly during response transmission. Terminating process.\n"u8
            );
        }
    }

    #endregion

    #region Slot Management

    private ushort AssignClientSlot(Socket client)
    {
        lock (_slotLock)
        {
            for (ushort i = 1; i <= _maxClients; i++)
            {
                if (_clientSlots[i] == null)
                {
                    _clientSlots[i] = client;
                    return i;
                }
            }
        }
        return 0;
    }

    private void DisconnectClient(ushort slot)
    {
        lock (_slotLock)
        {
            DisconnectClientUnsafe(slot);
        }
    }

    private void DisconnectClientUnsafe(ushort slot)
    {
        if (slot == 0 || slot > _maxClients)
            return;

        Socket? socket = _clientSlots[slot];
        _clientSlots[slot] = null;

        if (socket != null)
        {
            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch { }
            try
            {
                socket.Close();
            }
            catch { }
            socket.Dispose();
        }
    }

    #endregion

    #region C-ABI Instanced Trampolines

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe int OnStartTransport(void* context)
    {
        if (context == null)
            return -1;

        var transport = (UdsControlDriver)GCHandle.FromIntPtr((IntPtr)context).Target!;
        return transport.Start();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void OnStopTransport(void* context)
    {
        if (context == null)
            return;

        var transport = (UdsControlDriver)GCHandle.FromIntPtr((IntPtr)context).Target!;
        transport.Stop();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void OnReceiveControlResponse(
        void* context,
        ushort clientToken,
        DiagnosticAckWireFrame* pAck
    )
    {
        if (context == null || pAck == null)
            return;

        var transport = (UdsControlDriver)GCHandle.FromIntPtr((IntPtr)context).Target!;
        transport.SendResponse(clientToken, pAck);
    }

    #endregion

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        Stop();

        _router.Drivers.Unregister(_driverId);

        if (_gcHandle.IsAllocated)
        {
            _gcHandle.Free();
        }
    }
}
