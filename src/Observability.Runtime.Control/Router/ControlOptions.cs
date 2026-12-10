using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Runtime.Control.Router;

/// <summary>
/// Immutable, unmanaged configuration specification governing the routing boundaries,
/// driver topology, and subsystem capacities of <see cref="ControlRouter"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct ControlOptions()
{
    #region Default Constants

    public const ushort DefaultNodeId = 0;
    public const int DefaultMaxDriverSlots = 8;

    #endregion

    #region Topology & Identification

    /// <summary>
    /// Logical cluster node identifier for this host instance.
    /// Used to determine whether incoming command frames execute locally or require mesh forwarding.
    /// Defaults to <c>0</c>.
    /// </summary>
    public ushort NodeId { get; init; } = DefaultNodeId;

    #endregion

    #region Capacity & Slots

    /// <summary>
    /// Maximum number of external transport driver slots managed by the associated driver registry.
    /// Valid range: 1 to 16 (constrained by the 4-bit driver ID return route token mask).
    /// Defaults to <c>8</c>.
    /// </summary>
    public int MaxDriverSlots { get; init; } = DefaultMaxDriverSlots;

    #endregion

    /// <summary>
    /// Default pre-configured <see cref="ControlOptions"/> instance.
    /// </summary>
    public static readonly ControlOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (MaxDriverSlots is <= 0 or > 16)
        {
            ThrowOutOfRange(
                nameof(MaxDriverSlots),
                "Max driver slots must be between 1 and 16 (bounded by 4-bit return route token packing)."
            );
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);

    #endregion
}
