using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.UltraGate.Constant;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Egress;

/// <summary>
/// Configuration options governing UltraGate telemetry ingress routing, staging buffer capacity,
/// protocol identifiers, and service group Anycast pool registration for egress collector nodes.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct UltraGateEgressOptions()
{
    #region Default Constants

    public const ushort DefaultTelemetryBatchProtocolId =
        ObservabilityProtocolId.DefaultTelemetryBatchProtocolId;
    public const ushort DefaultEgressServicePoolId =
        ObservabilityServiceGroup.TelemetryEgressServicePool;
    public const ushort DefaultEgressListenerGroup =
        ObservabilityServiceGroup.TelemetryEgressListenerGroup;

    public const int DefaultStagingSlotCapacity = 512;
    public const int DefaultMaxBatchBytes = 65536;

    public const IngressBackpressurePolicy DefaultBackpressurePolicy =
        IngressBackpressurePolicy.DropSilently;

    #endregion

    public ushort TelemetryBatchProtocolId { get; init; } = DefaultTelemetryBatchProtocolId;
    public ushort EgressServicePoolId { get; init; } = DefaultEgressServicePoolId;
    public ushort EgressListenerGroup { get; init; } = DefaultEgressListenerGroup;
    public int StagingSlotCapacity { get; init; } = DefaultStagingSlotCapacity;
    public int MaxBatchBytes { get; init; } = DefaultMaxBatchBytes;
    public IngressBackpressurePolicy BackpressurePolicy { get; init; } = DefaultBackpressurePolicy;

    public static readonly UltraGateEgressOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (TelemetryBatchProtocolId == 0)
            ThrowOutOfRange(
                nameof(TelemetryBatchProtocolId),
                "TelemetryBatchProtocolId must be non-zero."
            );

        if (StagingSlotCapacity <= 0 || (StagingSlotCapacity & (StagingSlotCapacity - 1)) != 0)
            ThrowOutOfRange(
                nameof(StagingSlotCapacity),
                "StagingSlotCapacity must be a positive power of two."
            );

        if (MaxBatchBytes <= 0)
            ThrowOutOfRange(nameof(MaxBatchBytes), "MaxBatchBytes must be greater than zero.");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string paramName, string message) =>
        throw new ArgumentOutOfRangeException(paramName, message);

    #endregion
}
