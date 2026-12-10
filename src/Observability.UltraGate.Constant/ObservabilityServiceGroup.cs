namespace Observability.UltraGate.Constant;

/// <summary>
/// Assigned Partition: 0x0100 - 0x3FFE (256 - 16382)
/// </summary>
public static class ObservabilityServiceGroup
{
    /// <summary>
    /// Anycast stateless service pool where active telemetry egress collector nodes register.
    /// Inbound telemetry batches are round-robined or load-balanced across active nodes in this pool.
    /// </summary>
    public const ushort TelemetryEgressServicePool = 0x0080;

    /// <summary>
    /// Multicast listener group for cluster-wide egress announcements and cordoning notifications.
    /// </summary>
    public const ushort TelemetryEgressListenerGroup = 0x0081;

    /// <summary>
    /// Multicast listener group for diagnostic control mesh orchestration.
    /// </summary>
    public const ushort ObservabilityControlListenerGroup = 0x0082;
}
