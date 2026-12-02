using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Attributes;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Events.OutOfBand;

namespace Observability.Sample.Definitions;

/// <summary>
/// Network and session transport events.
/// GroupId is auto-hashed from "Network" into a deterministic 32-bit domain partition.
/// </summary>
[TelemetryGroup("Network")]
public static partial class NetworkTelemetryEvents
{
    #region Highway

    /// <summary>
    /// Emitted on worker execution highways when a peer connection is established.
    /// TemplateId is auto-hashed at compile time from "Network.PeerConnected".
    /// Arg0 packing:
    /// - peerId:       16 bits (offsets 0..15)
    /// - channelId:     8 bits (offsets 16..23)
    /// - isEncrypted:   1 bit  (offset 24)
    /// - protocolVer:   7 bits (offsets 25..31)
    /// Total Arg0 occupancy: 32 bits (fits within 64-bit Arg0 register).
    /// </summary>
    [TelemetryEvent(
        "Peer {peerId} connected on ch {channelId} (Encrypted: {isEncrypted}, Proto: v{protocolVer})",
        Level = DiagnosticLevel.Info
    )]
    public static partial void PeerConnected(
        this HighwayProbeContext ctx,
        [BitField(0, 16, ArgIndex = 0)] ushort peerId,
        [BitField(16, 8, ArgIndex = 0)] byte channelId,
        [BitField(24, 1, ArgIndex = 0)] bool isEncrypted,
        [BitField(25, 7, ArgIndex = 0)] byte protocolVer
    );

    /// <summary>
    /// Dual-register event emitted on the highway during combat simulation ticks:
    /// - Arg0: entityId (32 bits, 0..31) + targetId (32 bits, 32..63) = 64 bits.
    /// - Arg1: damage (float via BitConverter, 32 bits, 0..31) + signed pingDelta (-128..127, 8 bits, 32..39).
    /// TemplateId is auto-hashed at compile time from "Network.CombatHit".
    /// </summary>
    [TelemetryEvent(
        "Entity {entityId} hit target {targetId} for {damage} dmg (Ping delta: {pingDelta}ms)",
        Level = DiagnosticLevel.Debug
    )]
    public static partial void CombatHit(
        this HighwayProbeContext ctx,
        [BitField(0, 32, ArgIndex = 0)] uint entityId,
        [BitField(32, 32, ArgIndex = 0)] uint targetId,
        [BitField(0, 32, ArgIndex = 1)] float damage,
        [BitField(32, 8, ArgIndex = 1)] sbyte pingDelta
    );

    #endregion

    #region Out-Of-Band

    /// <summary>
    /// Non-highway event written across the MirroredMpsc ring with a full 64-bit argument slot:
    /// - Arg0: transactionId (64 bits, offset 0, width 64).
    /// - Arg1: itemId (32 bits, 0..31) + quantity (16 bits, 32..47) + status (8 bits, 48..55).
    /// TemplateId is auto-hashed at compile time from "Network.TryItemTransacted".
    /// Returns bool to indicate if write succeeded or if ring was saturated.
    /// </summary>
    [TelemetryEvent(
        "Tx {transactionId}: item {itemId} x{quantity} completed with status {status}",
        Level = DiagnosticLevel.Warning
    )]
    public static partial bool TryItemTransacted(
        this OutOfBandProbeContext ctx,
        [BitField(0, 64, ArgIndex = 0)] ulong transactionId,
        [BitField(0, 32, ArgIndex = 1)] uint itemId,
        [BitField(32, 16, ArgIndex = 1)] ushort quantity,
        [BitField(48, 8, ArgIndex = 1)] byte status
    );

    #endregion
}

#region Metric Definitions

/// <summary>
/// World simulation performance metric sampled per tick.
/// Size: 4 + 4 + 8 + 8 = 24 bytes (well within the 64B Cache Line 1 limit).
/// MetricTypeId is auto-hashed at compile time from "table_metrics_world_sim".
/// </summary>
[TelemetryMetric("table_metrics_world_sim")]
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public partial struct WorldSimulationMetric
{
    public uint ActiveEntities;
    public uint ActiveChunks;
    public ulong TickExecutionNs;
    public double FrameDeltaMs;
}

/// <summary>
/// Transport highway queue throughput metric.
/// Size: 8 + 8 + 4 + 4 = 24 bytes (well within 64B Cache Line 1 limit).
/// MetricTypeId is auto-hashed at compile time from "table_metrics_highway_throughput".
/// </summary>
[TelemetryMetric("table_metrics_highway_throughput")]
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public partial struct HighwayThroughputMetric
{
    public ulong MessagesProcessed;
    public ulong DroppedMessages;
    public float SaturationRatio;
    public uint QueueDepth;
}

#endregion
