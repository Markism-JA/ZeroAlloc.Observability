using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Core.Protocol;

/// <summary>
/// Framing header for all telemetry batches sent to the Observability Runtime Egress.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = HeaderSize)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly struct ObservabilityBatchHeader(
    ObservabilityKind batchKind,
    ushort itemCount,
    uint flags = 0
) : IEquatable<ObservabilityBatchHeader>
{
    public const int HeaderSize = 16;

    /// <summary>
    /// Decides what kind of telemetry items are packed in this batch (<see cref="ObservabilityKind"/>).
    /// </summary>
    [FieldOffset(0)]
    public readonly ObservabilityKind BatchKind = batchKind;

    /// <summary>
    /// Exact count of contiguous items packed immediately behind this header.
    /// </summary>
    [FieldOffset(2)]
    public readonly ushort ItemCount = itemCount;

    /// <summary>
    /// Reserved for pipeline flags (e.g. compression, schema epoch).
    /// </summary>
    [FieldOffset(4)]
    public readonly uint Flags = flags;

    /// <summary>
    /// Reserved for future expansion as well as for cache-alignment.
    /// Must be zeroed by the sender and ignored by the receiver.
    /// </summary>
    [FieldOffset(8)]
    public readonly ulong Reserved;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(ObservabilityBatchHeader other) =>
        BatchKind == other.BatchKind && ItemCount == other.ItemCount && Flags == other.Flags;

    public override bool Equals(object? obj) =>
        obj is ObservabilityBatchHeader other && Equals(other);

    public override int GetHashCode() => HashCode.Combine((ushort)BatchKind, ItemCount, Flags);

    public static bool operator ==(ObservabilityBatchHeader left, ObservabilityBatchHeader right) =>
        left.Equals(right);

    public static bool operator !=(ObservabilityBatchHeader left, ObservabilityBatchHeader right) =>
        !left.Equals(right);
}
