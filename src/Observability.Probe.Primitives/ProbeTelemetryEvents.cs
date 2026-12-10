using Observability.Core;
using Observability.Core.Attributes;
using Observability.Probe.Primitives.Events.OutOfBand;

namespace Observability.Probe.Primitives;

/// <summary>
/// Telemetry definitions for the Probe host runtime, gate actuation, and aggregator daemon.
/// </summary>
[TelemetryGroup("Probe")]
public static partial class ProbeTelemetryEvents
{
    #region Out-Of-Band Internal Events

    [TelemetryEvent(
        "Gate level changed on node {nodeId} (Highway: {highwayId}, Old: {oldLevel}, New: {newLevel})",
        Level = DiagnosticLevel.Info
    )]
    public static partial bool TryGateLevelChanged(
        this OutOfBandProbeContext ctx,
        ushort nodeId,
        byte highwayId,
        byte oldLevel,
        byte newLevel
    );

    [TelemetryEvent(
        "Metric slot registry exhausted on node {nodeId}! Capacity: {capacity}",
        Level = DiagnosticLevel.Critical
    )]
    public static partial bool TryMetricRegistryExhausted(
        this OutOfBandProbeContext ctx,
        ushort nodeId,
        uint capacity
    );

    #endregion
}
