using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.UltraGate.Constant;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Probe;

/// <summary>
/// Configuration options governing UltraGate telemetry egress, diagnostic gate command ingress,
/// protocol identifiers, and service group routing across probe compute nodes.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct UltraGateProbeOptions()
{
    #region Default Constants

    public const ushort DefaultTelemetryBatchProtocolId =
        ObservabilityProtocolId.DefaultTelemetryBatchProtocolId;
    public const ushort DefaultGateCommandProtocolId =
        ObservabilityProtocolId.DefaultGateCommandProtocolId;
    public const ushort DefaultGateAckProtocolId =
        ObservabilityProtocolId.DefaultGateAckProtocolId;

    public const ushort DefaultEgressServicePoolId =
        ObservabilityServiceGroup.TelemetryEgressServicePool;

    public const IngressBackpressurePolicy DefaultBackpressurePolicy =
        IngressBackpressurePolicy.DropSilently;

    #endregion

    public ushort TelemetryBatchProtocolId { get; init; } = DefaultTelemetryBatchProtocolId;
    public ushort GateCommandProtocolId { get; init; } = DefaultGateCommandProtocolId;
    public ushort GateAckProtocolId { get; init; } = DefaultGateAckProtocolId;
    public ushort EgressServicePoolId { get; init; } = DefaultEgressServicePoolId;
    public ushort? TargetEgressNodeId { get; init; }
    public IngressBackpressurePolicy BackpressurePolicy { get; init; } = DefaultBackpressurePolicy;

    public static readonly UltraGateProbeOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (TelemetryBatchProtocolId == 0)
            ThrowOutOfRange(
                nameof(TelemetryBatchProtocolId),
                "TelemetryBatchProtocolId must be non-zero."
            );

        if (GateCommandProtocolId == 0)
            ThrowOutOfRange(
                nameof(GateCommandProtocolId),
                "GateCommandProtocolId must be non-zero."
            );

        if (GateAckProtocolId == 0)
            ThrowOutOfRange(
                nameof(GateAckProtocolId),
                "GateAckProtocolId must be non-zero."
            );
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string paramName, string message) =>
        throw new ArgumentOutOfRangeException(paramName, message);

    #endregion
}
