using Observability.Core.Control;

namespace Observability.Control.Client.Abstractions;

/// <summary>
/// Low-level transport channel abstraction for exchanging 16-byte fixed wire frames with a control runtime.
/// </summary>
public interface IControlChannel : IAsyncDisposable
{
    /// <summary>
    /// Gets a value indicating whether the underlying transport is currently connected.
    /// </summary>
    public bool IsConnected { get; }

    /// <summary>
    /// Establishes the connection to the control runtime host.
    /// </summary>
    public ValueTask ConnectAsync(CancellationToken ct = default);

    /// <summary>
    /// Transmits a 16-byte command wire frame.
    /// </summary>
    public ValueTask SendCommandAsync(
        DiagnosticGateCommandWireFrame command,
        CancellationToken ct = default
    );

    /// <summary>
    /// Reads the next 16-byte acknowledgment wire frame from the transport.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> ReceiveAckAsync(CancellationToken ct = default);

    /// <summary>
    /// Gracefully closes and disconnects the transport.
    /// </summary>
    public ValueTask DisconnectAsync(CancellationToken ct = default);
}
