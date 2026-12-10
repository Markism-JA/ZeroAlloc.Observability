using System.Diagnostics;
using System.Runtime.CompilerServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Platform.Memory;
using Platform.Memory.Scanner;
using Platform.Memory.Shared;

namespace Observability.Reader.Discovery;

public sealed unsafe class ClusterTopologyTracker : IDisposable
{
    private readonly ClusterDiscoveryOptions _options;
    private readonly NodeSlot[] _slots;
    private int _isDisposed;

    public int MaxNodes => _options.MaxDiscoveredNodes;

    public ClusterTopologyTracker(in ClusterDiscoveryOptions options)
    {
        options.Validate();
        _options = options;
        _slots = new NodeSlot[options.MaxDiscoveredNodes];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetSlotIndex(ushort nodeId, out int index)
    {
        index = FindSlotIndex(nodeId);
        return index >= 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref NodeSlot GetSlotRef(int index)
    {
        return ref _slots[index];
    }

    public int PollTopology(Span<NodeTransition> transitions)
    {
        if (_isDisposed != 0 || transitions.IsEmpty)
            return 0;

        int transitionCount = 0;

        Span<DiscoveredSegment> discovered =
            stackalloc DiscoveredSegment[_options.MaxDiscoveredNodes];
        int discoveredCount = SharedMemoryScanner.Scan(
            _options.SegmentPrefix,
            discovered,
            _options.ExpectedMagic,
            _options.ExpectedAbiVersion
        );

        Span<ulong> seenMask = stackalloc ulong[4];

        for (int i = 0; i < discoveredCount; i++)
        {
            ref readonly var seg = ref discovered[i];
            ushort nodeId = seg.Superblock.NodeId;

            int slotIdx = FindSlotIndex(nodeId);
            if (slotIdx >= 0)
            {
                ref var slot = ref _slots[slotIdx];

                // Check for producer generation restart using cached by-value timestamp
                if (slot.CreatedTimestampTicks != seg.Superblock.CreatedTimestampTicks)
                {
                    DetachSlot(slotIdx);
                    if (TryAttachSlot(slotIdx, in seg))
                    {
                        SetBit(seenMask, slotIdx);
                        if (transitionCount < transitions.Length)
                        {
                            transitions[transitionCount++] = new NodeTransition(
                                nodeId,
                                NodeTransitionType.Attached,
                                NodeLivenessState.Active
                            );
                        }
                    }
                    continue;
                }

                SetBit(seenMask, slotIdx);

                NodeLivenessState prevLiveness = slot.Liveness;
                NodeLivenessState currLiveness = EvaluateLiveness(ref slot);

                if (prevLiveness != currLiveness)
                {
                    slot.Liveness = currLiveness;
                    if (transitionCount < transitions.Length)
                    {
                        transitions[transitionCount++] = new NodeTransition(
                            nodeId,
                            currLiveness == NodeLivenessState.Stale
                                ? NodeTransitionType.BecameStale
                                : NodeTransitionType.BecameDead,
                            currLiveness
                        );
                    }
                }
            }
            else
            {
                int emptyIdx = FindEmptySlotIndex();
                if (emptyIdx >= 0 && TryAttachSlot(emptyIdx, in seg))
                {
                    SetBit(seenMask, emptyIdx);
                    if (transitionCount < transitions.Length)
                    {
                        transitions[transitionCount++] = new NodeTransition(
                            nodeId,
                            NodeTransitionType.Attached,
                            NodeLivenessState.Active
                        );
                    }
                }
            }
        }

        // Detect unlinked or dead nodes
        for (int i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (!slot.IsOccupied)
                continue;

            bool wasProbed = IsBitSet(seenMask, i);
            bool isDead = slot.Liveness == NodeLivenessState.Dead;

            if (!wasProbed || (_options.AutoDetachDeadNodes && isDead))
            {
                ushort evictedId = slot.NodeId;
                DetachSlot(i);

                if (transitionCount < transitions.Length)
                {
                    transitions[transitionCount++] = new NodeTransition(
                        evictedId,
                        NodeTransitionType.Detached,
                        NodeLivenessState.Dead
                    );
                }
            }
        }

        return transitionCount;
    }

    public int GetActiveNodeIds(Span<ushort> destination)
    {
        if (destination.IsEmpty)
            return 0;

        int written = 0;
        for (int i = 0; i < _slots.Length && written < destination.Length; i++)
        {
            ref readonly var slot = ref _slots[i];
            if (slot.IsOccupied && slot.Liveness != NodeLivenessState.Dead)
            {
                destination[written++] = slot.NodeId;
            }
        }

        return written;
    }

    public int GetActiveHighways(ushort nodeId, Span<byte> destination)
    {
        if (destination.IsEmpty)
            return 0;

        int slotIdx = FindSlotIndex(nodeId);
        if (slotIdx < 0)
            return 0;

        ref readonly var slot = ref _slots[slotIdx];
        if (!slot.IsOccupied || slot.DaemonMetrics == null)
            return 0;

        uint activeRingCount = Volatile.Read(ref slot.DaemonMetrics->ActiveRingCount);
        int written = 0;

        byte limit = (byte)Math.Min(activeRingCount, 254);
        for (byte h = 0; h < limit && written < destination.Length; h++)
        {
            destination[written++] = h;
        }

        return written;
    }

    private bool TryAttachSlot(int slotIdx, in DiscoveredSegment seg)
    {
        int nullIdx = seg.NameSpan.IndexOf((byte)0);
        ReadOnlySpan<byte> cleanNameSpan = nullIdx >= 0 ? seg.NameSpan[..nullIdx] : seg.NameSpan;
        string segmentName = System.Text.Encoding.UTF8.GetString(cleanNameSpan);
        NativeMemoryMap? map = null;

        try
        {
            map = NativeMemoryMap.OpenExistingShared(
                segmentName,
                seg.Superblock.TotalByteLength,
                protection: MemoryMapProtection.Read,
                options: MemoryMapOptions.None
            );

            var sb = (SharedMemorySuperblock*)map.Pointer;
            SuperblockValidationResult result = NodeSuperblockValidator.Validate(
                sb,
                _options.ExpectedMagic,
                _options.ExpectedAbiVersion,
                seg.Superblock.NodeId,
                out NodePartitionMap partitions
            );

            if (result != SuperblockValidationResult.Valid)
            {
                map.Dispose();
                return false;
            }

            byte* basePtr = map.Pointer;
            ref var slot = ref _slots[slotIdx];

            slot.IsOccupied = true;
            slot.NodeId = seg.Superblock.NodeId;
            slot.CreatedTimestampTicks = seg.Superblock.CreatedTimestampTicks;
            slot.Liveness = NodeLivenessState.Active;
            slot.Partitions = partitions;
            slot.MemoryMap = map;
            slot.Superblock = sb;

            slot.DaemonMetrics = (EgressDaemonMetrics*)(basePtr + partitions.DaemonMetrics.Offset);
            slot.LastObservedSweepTicks = Volatile.Read(
                ref slot.DaemonMetrics->LastSweepTimestampTicks
            );

            byte* devtPtr = basePtr + partitions.DaemonEvents.Offset;
            slot.DaemonEventWriteCursorPtr = (long*)devtPtr;
            slot.DaemonEventSlots = (DaemonDiagnosticEvent*)(devtPtr + 64);
            slot.DaemonEventCapacity = (int)(
                (partitions.DaemonEvents.Length - 64) / (nuint)sizeof(DaemonDiagnosticEvent)
            );
            slot.DaemonEventMask = slot.DaemonEventCapacity - 1;
            slot.DaemonEventReadCursor = Volatile.Read(ref *slot.DaemonEventWriteCursorPtr);

            byte* drvmPtr = basePtr + partitions.DriverMetrics.Offset;
            slot.DriverMetrics = (EgressDriverMetrics*)drvmPtr;
            slot.DriverSlotCount = Math.Min(
                (int)(partitions.DriverMetrics.Length / (nuint)sizeof(EgressDriverMetrics)),
                64
            );

            // [0 .. 65,535] = MetricRegistry (64 KiB flat table)
            // [65,536 ..]   = DoubleBufferedSlot[4096] (768 KiB)
            byte* metrPtr = basePtr + partitions.MetricSlab.Offset;
            slot.MetricRegistry = MetricRegistry.BindReadOnly(metrPtr);
            slot.MetricSlots = (DoubleBufferedSlot*)(metrPtr + MetricSlabLayout.RegistryBytes);
            slot.MetricSlotCount = MetricSlabLayout.MaxMetricTypes;

            byte* evntPtr = basePtr + partitions.EventWindow.Offset;
            slot.EventWriteCursorPtr = (long*)evntPtr;
            slot.EventSlots = (CircularWindowSlot<EventEnvelope>*)(evntPtr + 64);
            slot.EventCapacity = (int)(
                (partitions.EventWindow.Length - 64)
                / (nuint)sizeof(CircularWindowSlot<EventEnvelope>)
            );
            slot.EventMask = slot.EventCapacity - 1;
            slot.EventReadCursor = Volatile.Read(ref *slot.EventWriteCursorPtr);

            return true;
        }
        catch
        {
            map?.Dispose();
            return false;
        }
    }

    private NodeLivenessState EvaluateLiveness(ref NodeSlot slot)
    {
        long lastHeartbeat = 0;

        if (slot.Superblock != null)
        {
            lastHeartbeat = Volatile.Read(ref slot.Superblock->HeartbeatTicks);
        }

        if (slot.DaemonMetrics != null)
        {
            long sweepTicks = Volatile.Read(ref slot.DaemonMetrics->LastSweepTimestampTicks);
            if (sweepTicks > lastHeartbeat)
            {
                lastHeartbeat = sweepTicks;
            }
        }

        if (lastHeartbeat == 0)
            return NodeLivenessState.Dead;

        long elapsedTicks = Stopwatch.GetTimestamp() - lastHeartbeat;
        long staleLimit = checked(_options.StaleThresholdSeconds * Stopwatch.Frequency);
        long deadLimit = checked(_options.DeadThresholdSeconds * Stopwatch.Frequency);

        if (elapsedTicks > deadLimit)
            return NodeLivenessState.Dead;
        if (elapsedTicks > staleLimit)
            return NodeLivenessState.Stale;

        return NodeLivenessState.Active;
    }

    private void DetachSlot(int slotIdx)
    {
        ref var slot = ref _slots[slotIdx];
        slot.MemoryMap?.Dispose();
        slot = default;
    }

    private int FindSlotIndex(uint nodeId)
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].IsOccupied && _slots[i].NodeId == nodeId)
                return i;
        }
        return -1;
    }

    private int FindEmptySlotIndex()
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (!_slots[i].IsOccupied)
                return i;
        }
        return -1;
    }

    private static void SetBit(Span<ulong> mask, int bitIndex) =>
        mask[bitIndex >> 6] |= 1UL << (bitIndex & 63);

    private static bool IsBitSet(Span<ulong> mask, int bitIndex) =>
        (mask[bitIndex >> 6] & (1UL << (bitIndex & 63))) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].IsOccupied)
            {
                DetachSlot(i);
            }
        }
    }
}
