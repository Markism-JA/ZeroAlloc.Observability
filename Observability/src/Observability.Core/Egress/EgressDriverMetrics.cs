using System.Runtime.InteropServices;

namespace Observability.Core.Egress;

/// <summary>
/// Cache-line aligned (64 bytes) per-driver telemetry slot stored in unmanaged shared memory (/dev/shm).
/// Protected by a seqlock (<see cref="Version"/>).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
public struct EgressDriverMetrics
{
    // ==========================================
    // 0..7: Control & Identity Header (8 bytes)
    // ==========================================

    /// <summary>
    /// Seqlock version counter. Odd = write in progress; Even = consistent snapshot.
    /// </summary>
    [FieldOffset(0)]
    public uint Version;

    /// <summary>
    /// Dynamic registry slot index (0..63) where this driver is currently registered.
    /// </summary>
    [FieldOffset(4)]
    public ushort DriverId;

    /// <summary>
    /// Static schema type identifier (e.g., 0x0001 = SharedMemory, 0x0002 = ClickHouse, 0x0003 = Kafka).
    /// Used by detached readers to index into the compile-time JSON manifest.
    /// </summary>
    [FieldOffset(6)]
    public ushort DriverTypeId;

    // ==========================================
    // 8..39: Standard Pipeline Throughput (32 bytes)
    // ==========================================

    /// <summary>
    /// Total wire batches successfully consumed by this driver.
    /// </summary>
    [FieldOffset(8)]
    public ulong BatchesProcessed;

    /// <summary>
    /// Total discrete event envelopes or metric frames ingested.
    /// </summary>
    [FieldOffset(16)]
    public ulong ItemsProcessed;

    /// <summary>
    /// Total payload bytes egressed (wire batch bytes, excluding batch transport headers).
    /// </summary>
    [FieldOffset(24)]
    public ulong BytesEgressed;

    /// <summary>
    /// High-resolution stopwatch duration in ticks of the last transit or native batch push operation.
    /// </summary>
    [FieldOffset(32)]
    public long LastTransitDurationTicks;

    // ==========================================
    // 40..63: Driver Custom Telemetry Slots (24 bytes)
    // ==========================================

    /// <summary>
    /// Driver custom metric slot 0 (mapped via [DriverCustomSlot(Custom0, ...)]).
    /// </summary>
    [FieldOffset(40)]
    public ulong Custom0;

    /// <summary>
    /// Driver custom metric slot 1 (mapped via [DriverCustomSlot(Custom1, ...)]).
    /// </summary>
    [FieldOffset(48)]
    public ulong Custom1;

    /// <summary>
    /// Driver custom metric slot 2 (mapped via [DriverCustomSlot(Custom2, ...)]).
    /// </summary>
    [FieldOffset(56)]
    public ulong Custom2;
}
