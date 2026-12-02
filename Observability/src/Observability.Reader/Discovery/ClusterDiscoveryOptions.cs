using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;

namespace Observability.Reader.Discovery;

/// <summary>
/// Configuration governing discovery sweep cadence,
/// timeouts, and validation rules for attached cluster nodes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct ClusterDiscoveryOptions()
{
    #region Default Constants

    internal const string DefaultSegmentPrefix = MemDefaults.DefaultSegmentPrefix;
    internal const uint DefaultExpectedMagic = MemDefaults.DefaultExpectedMagic;
    internal const uint DefaultExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion;
    public const int DefaultMaxDiscoveredNodes = 64;
    public const int DefaultStaleThresholdSeconds = 3;
    public const int DefaultDeadThresholdSeconds = 10;
    public const bool DefaultAutoDetachDeadNodes = true;

    #endregion

    #region Properties

    /// <summary>
    /// Shared memory segment prefix used to identify valid nodes in /dev/shm or NT Object Manager.
    /// </summary>
    public string SegmentPrefix { get; init; } = DefaultSegmentPrefix;

    /// <summary>
    /// Expected FourCC magic signature at offset 0 of the superblock (e.g. 'EGRS').
    /// </summary>
    public uint ExpectedMagic { get; init; } = DefaultExpectedMagic;

    /// <summary>
    /// Expected ABI version number of the memory layout schema.
    /// </summary>
    public uint ExpectedAbiVersion { get; init; } = DefaultExpectedAbiVersion;

    /// <summary>
    /// Maximum number of active cluster nodes monitored concurrently by this reader.
    /// Valid range: 1 to 256. Defaults to 64.
    /// </summary>
    public int MaxDiscoveredNodes { get; init; } = DefaultMaxDiscoveredNodes;

    /// <summary>
    /// Threshold in seconds without a heartbeat sweep before marking a node as Stale.
    /// Defaults to 3 seconds.
    /// </summary>
    public int StaleThresholdSeconds { get; init; } = DefaultStaleThresholdSeconds;

    /// <summary>
    /// Threshold in seconds without a heartbeat sweep before marking a node as Dead.
    /// Defaults to 10 seconds.
    /// </summary>
    public int DeadThresholdSeconds { get; init; } = DefaultDeadThresholdSeconds;

    /// <summary>
    /// When true, dead nodes are automatically detached and their OS descriptors released.
    /// </summary>
    public bool AutoDetachDeadNodes { get; init; } = DefaultAutoDetachDeadNodes;

    #endregion

    public static readonly ClusterDiscoveryOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SegmentPrefix))
            ThrowOutOfRange(nameof(SegmentPrefix), "Segment prefix cannot be null or empty.");

        if (MaxDiscoveredNodes is <= 0 or > 256)
            ThrowOutOfRange(
                nameof(MaxDiscoveredNodes),
                "Max discovered nodes must be between 1 and 256."
            );

        if (StaleThresholdSeconds <= 0)
            ThrowOutOfRange(
                nameof(StaleThresholdSeconds),
                "Stale threshold must be greater than zero."
            );

        if (DeadThresholdSeconds <= StaleThresholdSeconds)
            ThrowOutOfRange(
                nameof(DeadThresholdSeconds),
                "Dead threshold must be greater than the stale threshold."
            );
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);

    #endregion
}
