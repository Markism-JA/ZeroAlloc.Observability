namespace Observability.Probe.Primitives;

/// <summary>
/// Canonical execution lane (Highway) identifiers and allocation boundaries.
/// Standardizes execution routing across telemetry gating, event envelopes, and metric slots.
/// </summary>
public static class ProbeHighways
{
    /// <summary>
    /// Designated execution lane identifier (<c>0xFF</c> / <c>255</c>) for auxiliary daemons,
    /// background I/O threads, transport drivers, and threadpool tasks.
    /// Bypasses pinned-worker gate overrides and resolves directly to node global diagnostic levels.
    /// </summary>
    public const byte OutOfBand = 0xFF;

    /// <summary>
    /// Maximum index for dedicated pinned compute worker highway lanes (<c>0..61</c>).
    /// Bound to the 62-byte HighwayLevels table in Cache Line 0 of <see cref="DiagnosticGate"/>.
    /// </summary>
    public const byte MaxPinnedHighway = 61;

    /// <summary>
    /// Total capacity of dedicated pinned worker lanes supported by the diagnostic control plane.
    /// </summary>
    public const int PinnedHighwayCapacity = 62;
}
