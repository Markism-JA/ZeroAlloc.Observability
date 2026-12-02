namespace Observability.UltraGate.Constant;

/// <summary>
/// Assigned Partition: 0x0800 - 0x0EFF (2048 - 3839)
/// </summary>
public static class ObservabilityProtocolId
{
    #region Egress Telemetry Streaming

    /// <summary>
    /// Default protocol ID used to frame and stream multiplexed event/metric batches
    /// (<c>ObservabilityBatchHeader</c> followed by <c>EventEnvelope</c> or <c>MetricSnapshotFrame</c>).
    /// </summary>
    public const ushort DefaultTelemetryBatchProtocolId = 0x0800;

    #endregion

    #region Diagnostic Control Plane

    /// <summary>
    /// Protocol ID used to dispatch a 16-byte fixed <c>DiagnosticGateCommandWireFrame</c>
    /// to a target cluster node.
    /// </summary>
    public const ushort DefaultGateCommandProtocolId = 0x0801;

    /// <summary>
    /// Protocol ID used to emit a 16-byte fixed <c>DiagnosticAckWireFrame</c>
    /// in response to a diagnostic command.
    /// </summary>
    public const ushort DefaultGateAckProtocolId = 0x0802;

    #endregion
}
