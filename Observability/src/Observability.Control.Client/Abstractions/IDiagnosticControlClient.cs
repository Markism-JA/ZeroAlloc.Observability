using Observability.Core.Control;

namespace Observability.Control.Client.Abstractions;

/// <summary>
/// High-level asynchronous client for executing diagnostic gate control operations.
/// </summary>
public interface IDiagnosticControlClient : IAsyncDisposable, IDisposable
{
    /// <summary>
    /// Connects the underlying transport and starts the background response multiplexer.
    /// </summary>
    public ValueTask ConnectAsync(CancellationToken ct = default);

    /// <summary>
    /// Sets the global diagnostic level across the entire node.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> SetGlobalLevelAsync(
        byte level,
        byte flags = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    );

    /// <summary>
    /// Overrides the diagnostic level for an isolated highway lane.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> SetHighwayLevelAsync(
        byte highwayId,
        byte level,
        byte flags = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    );

    /// <summary>
    /// Clears any dynamic highway or group level overrides, resetting them to baseline defaults.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> ResetOverridesAsync(
        byte highwayId = 0,
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    );

    /// <summary>
    /// Queries the current gate levels and active override state of the node.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> QueryStateAsync(
        ushort targetNodeId = 0,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    );

    /// <summary>
    /// Sends a raw command frame with explicit correlation and awaits its correlated ACK.
    /// </summary>
    public ValueTask<DiagnosticAckWireFrame> SendCommandAsync(
        DiagnosticGateCommandWireFrame command,
        TimeSpan? timeout = null,
        CancellationToken ct = default
    );
}
