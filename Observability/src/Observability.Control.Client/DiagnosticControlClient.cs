using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Observability.Control.Client.Abstractions;
using Observability.Control.Client.Channels;
using Observability.Core.Control;

namespace Observability.Control.Client;

public sealed class DiagnosticControlClient(IControlChannel channel) : IDiagnosticControlClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly IControlChannel _channel =
        channel ?? throw new ArgumentNullException(nameof(channel));
    private readonly ConcurrentDictionary<
        uint,
        TaskCompletionSource<DiagnosticAckWireFrame>
    > _pending = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    private Task? _receiveLoopTask;
    private int _correlationSequence;
    private int _isStarted;
    private bool _isDisposed;

    public bool IsConnected => _channel.IsConnected;

    #region Static Ergonomic Factories

    public static DiagnosticControlClient CreateUds(ushort nodeId, string? appScope = null) =>
        new(new UdsControlChannel(nodeId, appScope));

    public static DiagnosticControlClient CreateUds(string socketPath) =>
        new(new UdsControlChannel(socketPath));

    #endregion

    public async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (Interlocked.CompareExchange(ref _isStarted, 1, 0) != 0)
            return;

        await _channel.ConnectAsync(ct).ConfigureAwait(false);

        // Spawn background demuxing pump
        _receiveLoopTask = Task.Run(ReceivePumpLoopAsync, ct);
    }

    public ValueTask<DiagnosticAckWireFrame> SetGlobalLevelAsync(
        byte level,
        byte flags = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    )
    {
        return SendCommandInternalAsync(
            opcode: DiagnosticGateWireOpcode.SetGlobalLevel,
            highwayId: 0,
            level: level,
            flags: flags,
            targetNodeId: targetNodeId,
            timeout: timeout,
            ct: ct
        );
    }

    public ValueTask<DiagnosticAckWireFrame> SetHighwayLevelAsync(
        byte highwayId,
        byte level,
        byte flags = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    )
    {
        return SendCommandInternalAsync(
            opcode: DiagnosticGateWireOpcode.SetHighwayLevel,
            highwayId: highwayId,
            level: level,
            flags: flags,
            targetNodeId: targetNodeId,
            timeout: timeout,
            ct: ct
        );
    }

    public ValueTask<DiagnosticAckWireFrame> ResetOverridesAsync(
        byte highwayId = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    )
    {
        return SendCommandInternalAsync(
            opcode: DiagnosticGateWireOpcode.ClearOverrides,
            highwayId: highwayId,
            level: 0,
            flags: 0,
            targetNodeId: targetNodeId,
            timeout: timeout,
            ct: ct
        );
    }

    public ValueTask<DiagnosticAckWireFrame> QueryStateAsync(
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    )
    {
        return SendCommandInternalAsync(
            opcode: DiagnosticGateWireOpcode.QueryState,
            highwayId: 0,
            level: 0,
            flags: 0,
            targetNodeId: targetNodeId,
            timeout: timeout,
            ct: ct
        );
    }

    public async ValueTask<DiagnosticAckWireFrame> SendCommandAsync(
        DiagnosticGateCommandWireFrame command,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        // Ensure CorrelationId is strictly non-zero and tracked
        if (command.CorrelationId == 0)
        {
            command.CorrelationId = NextCorrelationId();
        }

        return await ExecuteCorrelatedRoundTripAsync(command, timeout ?? DefaultTimeout, ct)
            .ConfigureAwait(false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ValueTask<DiagnosticAckWireFrame> SendCommandInternalAsync(
        byte opcode,
        byte highwayId,
        byte level,
        byte flags,
        ushort targetNodeId,
        TimeSpan? timeout,
        CancellationToken ct
    )
    {
        var command = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = NextCorrelationId(),
            Opcode = opcode,
            HighwayId = highwayId,
            Level = level,
            Flags = flags,
            TargetNodeId = targetNodeId,
        };

        return SendCommandAsync(command, timeout, ct);
    }

    private async ValueTask<DiagnosticAckWireFrame> ExecuteCorrelatedRoundTripAsync(
        DiagnosticGateCommandWireFrame command,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        var tcs = new TaskCompletionSource<DiagnosticAckWireFrame>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        if (!_pending.TryAdd(command.CorrelationId, tcs))
        {
            throw new InvalidOperationException(
                $"Correlation ID collision: {command.CorrelationId}"
            );
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            ct,
            _shutdownCts.Token
        );
        linkedCts.CancelAfter(timeout);

        try
        {
            await _channel.SendCommandAsync(command, linkedCts.Token).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!ct.IsCancellationRequested && !_shutdownCts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Control command {command.Opcode} (CorrelationId: 0x{command.CorrelationId:X}) timed out after {timeout.TotalMilliseconds} ms."
            );
        }
        finally
        {
            _pending.TryRemove(command.CorrelationId, out _);
        }
    }

    private async Task ReceivePumpLoopAsync()
    {
        try
        {
            while (!_shutdownCts.IsCancellationRequested && _channel.IsConnected)
            {
                DiagnosticAckWireFrame ack = await _channel
                    .ReceiveAckAsync(_shutdownCts.Token)
                    .ConfigureAwait(false);

                // Dispatch ACK to awaiting caller
                if (_pending.TryRemove(ack.CorrelationId, out var tcs))
                {
                    tcs.TrySetResult(ack);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Fault all in-flight promises if the socket crashes or disconnects unexpectedly
            foreach (var kvp in _pending)
            {
                if (_pending.TryRemove(kvp.Key, out var tcs))
                {
                    tcs.TrySetException(
                        new IOException("Underlying control transport disconnected.", ex)
                    );
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint NextCorrelationId()
    {
        uint id;
        do
        {
            id = unchecked((uint)Interlocked.Increment(ref _correlationSequence));
        } while (id == 0); // Reserve 0 as invalid/unassigned

        return id;
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        _shutdownCts.Cancel();

        if (_receiveLoopTask != null)
        {
            try
            {
                await _receiveLoopTask.ConfigureAwait(false);
            }
            catch { }
        }

        await _channel.DisposeAsync().ConfigureAwait(false);
        _shutdownCts.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
