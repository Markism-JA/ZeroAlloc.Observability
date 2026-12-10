using System.Runtime.InteropServices;

namespace Observability.Core.Egress;

[StructLayout(LayoutKind.Explicit, Size = 128)]
public unsafe struct EgressDaemonMetrics
{
    // =========================================================================
    // CACHE LINE 0 (0..63) - Worker Loop & Ring Drain State (Updated every sweep)
    // =========================================================================

    /// <summary>
    /// Monotonically increasing sequence number for lock-free read consistency.
    /// Odd = write in progress, Even = write committed.
    /// </summary>
    [FieldOffset(0)]
    public uint Version;

    /// <summary>
    /// Logical node identifier for this egress host instance.
    /// </summary>
    [FieldOffset(4)]
    public ushort NodeId;

    /// <summary>
    /// Reserved for status flags or sub-state indicators.
    /// </summary>
    [FieldOffset(6)]
    public ushort Flags;

    /// <summary>
    /// Cumulative count of EgressWireBatch instances drained from inbound rings.
    /// </summary>
    [FieldOffset(8)]
    public ulong TotalBatchesDrained;

    /// <summary>
    /// Cumulative raw bytes processed across all wire batches.
    /// </summary>
    [FieldOffset(16)]
    public ulong TotalBytesDrained;

    /// <summary>
    /// Cumulative count of empty sweeps (spins / yields).
    /// </summary>
    [FieldOffset(24)]
    public ulong TotalIdleSweeps;

    /// <summary>
    /// Timestamp (Stopwatch ticks) of the most recent sweep pass.
    /// </summary>
    [FieldOffset(32)]
    public long LastSweepTimestampTicks;

    /// <summary>
    /// Duration (Stopwatch ticks) taken by the most recent ring sweep pass.
    /// </summary>
    [FieldOffset(40)]
    public long LastSweepDurationTicks;

    /// <summary>
    /// Maximum ring fill ratio observed across all rings (scaled: 0..10000 = 0.00%..100.00%).
    /// </summary>
    [FieldOffset(48)]
    public uint MaxRingFillBps;

    /// <summary>
    /// Number of inbound rings currently monitored by the daemon.
    /// </summary>
    [FieldOffset(52)]
    public uint ActiveRingCount;

    // Bytes 56..63: Explicit padding to complete Cache Line 0
    [FieldOffset(56)]
    private fixed byte _padLine0[8];

    // =========================================================================
    // CACHE LINE 1 (64..127) - Driver Registry & Epoch State (Updated on flush)
    // =========================================================================

    /// <summary>
    /// Current egress epoch tracked by the sweeper.
    /// </summary>
    [FieldOffset(64)]
    public ulong CurrentEpoch;

    /// <summary>
    /// Total number of DriverRegistry.FlushAll() executions.
    /// </summary>
    [FieldOffset(72)]
    public ulong TotalFlushes;

    /// <summary>
    /// Duration (Stopwatch ticks) of the most recent FlushAll() execution.
    /// </summary>
    [FieldOffset(80)]
    public long LastFlushDurationTicks;

    /// <summary>
    /// Worst-case FlushAll() duration (Stopwatch ticks) observed since daemon start.
    /// </summary>
    [FieldOffset(88)]
    public long PeakFlushDurationTicks;

    /// <summary>
    /// Total driver error count encountered during serialization or sinks.
    /// </summary>
    [FieldOffset(96)]
    public ulong DriverErrorsTotal;

    // Bytes 104..127: Padding to fill Cache Line 1 (24 bytes remaining)
    [FieldOffset(104)]
    private fixed byte _padLine1[24];
}
