using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.UltraGate.Constant;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Control;

/// <summary>
/// Configuration options governing UltraGate diagnostic control command dispatch,
/// ACK ingress routing, and driver slot registration.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct UltraGateControlOptions()
{
    #region Default Constants

    public const ushort DefaultGateCommandProtocolId =
        ObservabilityProtocolId.DefaultGateCommandProtocolId;
    public const ushort DefaultGateAckProtocolId = ObservabilityProtocolId.DefaultGateAckProtocolId;
    public const ushort DefaultControlListenerGroup =
        ObservabilityServiceGroup.ObservabilityControlListenerGroup;

    public const byte DefaultDriverId = 1;

    public const IngressBackpressurePolicy DefaultBackpressurePolicy =
        IngressBackpressurePolicy.DropSilently;

    #endregion

    public ushort GateCommandProtocolId { get; init; } = DefaultGateCommandProtocolId;
    public ushort GateAckProtocolId { get; init; } = DefaultGateAckProtocolId;
    public ushort ControlListenerGroup { get; init; } = DefaultControlListenerGroup;
    public byte DriverId { get; init; } = DefaultDriverId;
    public IngressBackpressurePolicy BackpressurePolicy { get; init; } = DefaultBackpressurePolicy;

    public static readonly UltraGateControlOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (GateCommandProtocolId == 0)
            ThrowOutOfRange(
                nameof(GateCommandProtocolId),
                "GateCommandProtocolId must be non-zero."
            );

        if (GateAckProtocolId == 0)
            ThrowOutOfRange(nameof(GateAckProtocolId), "GateAckProtocolId must be non-zero.");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string paramName, string message) =>
        throw new ArgumentOutOfRangeException(paramName, message);

    #endregion
}
