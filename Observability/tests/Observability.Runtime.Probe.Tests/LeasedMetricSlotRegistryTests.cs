using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.BoundedMpsc;
using Observability.Core;
using Observability.Core.Events;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;

// ReSharper disable AccessToDisposedClosure

namespace Observability.Runtime.Probe.Tests;

public sealed class LeasedMetricSlotRegistryTests
{
    [Theory]
    [InlineData(data: 0)]
    [InlineData(data: -1)]
    [InlineData(data: 3)]
    [InlineData(data: 15)]
    [InlineData(data: 100)]
    public void Constructor_NonPowerOfTwoOrNonPositive_ThrowsArgumentException(int invalidCapacity)
    {
        Assert.Throws<ArgumentException>(testCode: () =>
            new LeasedMetricSlotRegistry(capacity: invalidCapacity)
        );
    }

    [Theory]
    [InlineData(data: 2)]
    [InlineData(data: 16)]
    [InlineData(data: 64)]
    [InlineData(data: 4096)]
    public unsafe void Constructor_ValidPowerOfTwo_InitializesSlabCorrectly(int capacity)
    {
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        Assert.Equal(expected: capacity, actual: registry.Capacity);
        Assert.Equal(expected: 0, actual: registry.HighWaterMark);
        Assert.Equal(expected: 0, actual: registry.ActiveSlots);
        Assert.NotEqual(expected: 0, actual: (nint)registry.BasePointer);

        for (int i = 0; i < capacity; i++)
        {
            MetricSnapshotSlot* slot = registry.BasePointer + i;
            Assert.Equal(expected: 0, actual: slot->Flags);
            Assert.Equal(expected: 0u, actual: slot->Sequence);
        }
    }

    [Fact]
    public unsafe void LeaseSlot_PayloadExceedsCapacity_ThrowsArgumentOutOfRangeExceptionWithoutLeaking()
    {
        using var registry = new LeasedMetricSlotRegistry(capacity: 4);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            registry.LeaseSlot(
                metricTypeId: 1,
                nodeId: 1,
                highwayId: 0,
                payloadSize: MetricSnapshotSlot.PayloadCapacity + 1
            )
        );

        // Verify no slot was consumed from the free list
        for (int i = 0; i < 4; i++)
        {
            MetricSnapshotSlot* slot = registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0);
            Assert.NotEqual(0, (nint)slot);
        }

        Assert.Equal(0, (nint)registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0));
    }

    [Fact]
    public unsafe void LeaseSlot_UntilSaturation_ReturnsNullWhenExhausted()
    {
        const int capacity = 8;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);
        var leasedIndices = new int[capacity];

        for (int i = 0; i < capacity; i++)
        {
            MetricSnapshotSlot* slot = registry.LeaseSlot(
                metricTypeId: (ushort)(100 + i),
                nodeId: 1,
                highwayId: (byte)i,
                payloadSize: 32
            );

            Assert.NotEqual(expected: 0, actual: (nint)slot);
            Assert.Equal(expected: (ushort)(100 + i), actual: slot->MetricTypeId);
            Assert.Equal(expected: 1, actual: slot->NodeId);
            Assert.Equal(expected: (byte)i, actual: slot->HighwayId);
            Assert.Equal(expected: 32, actual: slot->PayloadSize);
            Assert.Equal(expected: (byte)MetricSlotFlags.Active, actual: slot->Flags);
            Assert.Equal(expected: 2u, actual: slot->Sequence); // Seqlock starts at 2 (even, quiescent)

            leasedIndices[i] = (int)(slot - registry.BasePointer);
        }

        Assert.Equal(expected: capacity, actual: registry.ActiveSlots);

        // Registry is saturated; later lease must safely return null
        MetricSnapshotSlot* overflowSlot = registry.LeaseSlot(
            metricTypeId: 999,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );
        Assert.Equal(expected: 0, actual: (nint)overflowSlot);
        Assert.Equal(expected: capacity, actual: registry.HighWaterMark);

        for (int i = 0; i < capacity; i++)
        {
            ReclaimSlot(registry, leasedIndices[i]);
        }

        Assert.Equal(expected: 0, actual: registry.ActiveSlots);
    }

    [Fact]
    public unsafe void ActiveSlots_TracksAllocationsAndReclamationsCorrectly()
    {
        const int capacity = 4;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        Assert.Equal(0, registry.ActiveSlots);

        MetricSnapshotSlot* s0 = registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0);
        Assert.Equal(1, registry.ActiveSlots);

        MetricSnapshotSlot* s1 = registry.LeaseSlot(metricTypeId: 2, nodeId: 1, highwayId: 0);
        Assert.Equal(2, registry.ActiveSlots);

        int idx1 = (int)(s1 - registry.BasePointer);

        // Transition Active -> Draining: slot is still active/tracked until reclaimed
        registry.TryMarkForReclamation(idx1);
        Assert.Equal(2, registry.ActiveSlots);

        // Transition Draining -> Inactive: index recycled, active counter decremented
        registry.FinalizeReclamation(idx1);
        Assert.Equal(1, registry.ActiveSlots);

        ReclaimSlot(registry, (int)(s0 - registry.BasePointer));
        Assert.Equal(0, registry.ActiveSlots);
    }

    [Fact]
    public unsafe void ReclaimedSlot_PreservesLifoRecyclingOrder()
    {
        const int capacity = 4;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        MetricSnapshotSlot* s0 = registry.LeaseSlot(
            metricTypeId: 1,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );
        MetricSnapshotSlot* s1 = registry.LeaseSlot(
            metricTypeId: 2,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );
        MetricSnapshotSlot* s2 = registry.LeaseSlot(
            metricTypeId: 3,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );

        int idx0 = (int)(s0 - registry.BasePointer);
        int idx1 = (int)(s1 - registry.BasePointer);
        int idx2 = (int)(s2 - registry.BasePointer);

        // Reclaim s1 first, then s2
        ReclaimSlot(registry, idx1);
        ReclaimSlot(registry, idx2);

        // LIFO expectation: the next lease gets s2, the following lease gets s1
        MetricSnapshotSlot* reacquired1 = registry.LeaseSlot(
            metricTypeId: 10,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );
        MetricSnapshotSlot* reacquired2 = registry.LeaseSlot(
            metricTypeId: 20,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 16
        );

        Assert.Equal(expected: (nint)s2, actual: (nint)reacquired1);
        Assert.Equal(expected: (nint)s1, actual: (nint)reacquired2);

        ReclaimSlot(registry, idx0);
        ReclaimSlot(registry, (int)(reacquired1 - registry.BasePointer));
        ReclaimSlot(registry, (int)(reacquired2 - registry.BasePointer));
    }

    [Fact]
    public unsafe void HighWaterMark_MonotonicallyIncreases_AndDoesNotDecreaseOnReclamation()
    {
        using var registry = new LeasedMetricSlotRegistry(capacity: 16);

        MetricSnapshotSlot* s0 = registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0);
        int hwm1 = registry.HighWaterMark;
        Assert.True(condition: hwm1 >= 1);

        MetricSnapshotSlot* s1 = registry.LeaseSlot(metricTypeId: 2, nodeId: 1, highwayId: 0);
        int hwm2 = registry.HighWaterMark;
        Assert.True(condition: hwm2 >= hwm1);

        // Reclaiming a slot must not shrink HighWaterMark
        ReclaimSlot(registry, (int)(s1 - registry.BasePointer));
        Assert.Equal(expected: hwm2, actual: registry.HighWaterMark);

        ReclaimSlot(registry, (int)(s0 - registry.BasePointer));
    }

    [Fact]
    public unsafe void MarkForReclamation_IsIdempotent_AndGuardsTransitions()
    {
        using var registry = new LeasedMetricSlotRegistry(capacity: 4);

        MetricSnapshotSlot* slot = registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0);
        int slotIndex = (int)(slot - registry.BasePointer);

        // First mark: Active -> Draining (must succeed)
        Assert.True(registry.TryMarkForReclamation(slotIndex));
        Assert.Equal((byte)MetricSlotFlags.Draining, slot->Flags);

        // Second mark on the already draining slot: must return false (no transition)
        Assert.False(registry.TryMarkForReclamation(slotIndex));
        Assert.Equal((byte)MetricSlotFlags.Draining, slot->Flags);

        // Finalize: Draining -> Inactive
        registry.FinalizeReclamation(slotIndex);
        Assert.Equal((byte)MetricSlotFlags.Inactive, slot->Flags);

        // Mark on inactive slot: must return false
        Assert.False(registry.TryMarkForReclamation(slotIndex));
    }

    [Fact]
    public unsafe void FinalizeReclamation_IsIdempotent_DoesNotDoublePushToFreeList()
    {
        using var registry = new LeasedMetricSlotRegistry(capacity: 2);

        MetricSnapshotSlot* s0 = registry.LeaseSlot(metricTypeId: 1, nodeId: 1, highwayId: 0);
        MetricSnapshotSlot* s1 = registry.LeaseSlot(metricTypeId: 2, nodeId: 1, highwayId: 0);
        Assert.Equal(
            expected: 0,
            actual: (nint)registry.LeaseSlot(metricTypeId: 3, nodeId: 1, highwayId: 0)
        );

        int idx0 = (int)(s0 - registry.BasePointer);
        registry.TryMarkForReclamation(idx0);

        // First finalization returns idx0 to free-list
        registry.FinalizeReclamation(idx0);

        // The second duplicate finalization call must be a no-op
        registry.FinalizeReclamation(idx0);

        // We should only be able to lease exactly one slot back, not two
        MetricSnapshotSlot* reacquired = registry.LeaseSlot(
            metricTypeId: 10,
            nodeId: 1,
            highwayId: 0
        );
        Assert.NotEqual(expected: 0, actual: (nint)reacquired);
        Assert.Equal(expected: (nint)s0, actual: (nint)reacquired);

        // If a duplicate push occurred, the free list would have a duplicate entry and allow another lease
        MetricSnapshotSlot* overflow = registry.LeaseSlot(
            metricTypeId: 20,
            nodeId: 1,
            highwayId: 0
        );
        Assert.Equal(expected: 0, actual: (nint)overflow);

        ReclaimSlot(registry, (int)(reacquired - registry.BasePointer));
        ReclaimSlot(registry, (int)(s1 - registry.BasePointer));
    }

    [Fact]
    public unsafe void CooperativeReclamation_TransitionsThroughDrainingAndInactive()
    {
        const int capacity = 4;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        MetricSnapshotSlot* slot = registry.LeaseSlot(
            metricTypeId: 100,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 64
        );
        Assert.NotEqual(expected: 0, actual: (nint)slot);
        int slotIndex = (int)(slot - registry.BasePointer);

        // Populate the payload with recognizable canary bytes
        byte* payload = slot->GetPayloadPtr();
        Unsafe.InitBlockUnaligned(
            startAddress: payload,
            value: 0xEE,
            byteCount: MetricSnapshotSlot.PayloadCapacity
        );

        // 1. Domain initiates teardown
        bool marked = registry.TryMarkForReclamation(slotIndex);
        Assert.True(condition: marked);
        Assert.Equal(expected: (byte)MetricSlotFlags.Draining, actual: slot->Flags);

        // 2. Harvester daemon finalizes reclamation after reading terminal snapshot
        registry.FinalizeReclamation(slotIndex);

        // Verifications:
        // - Tombstoned sequence and flags
        Assert.Equal(expected: (byte)MetricSlotFlags.Inactive, actual: slot->Flags);
        Assert.Equal(expected: 0u, actual: slot->Sequence);

        // - Payload wiped clean to prevent state leaking across sessions
        for (int b = 0; b < MetricSnapshotSlot.PayloadCapacity; b++)
        {
            Assert.Equal(expected: 0, actual: payload[b]);
        }

        // - Recycled slot index can be re-leased immediately
        MetricSnapshotSlot* reacquired = registry.LeaseSlot(
            metricTypeId: 200,
            nodeId: 1,
            highwayId: 0,
            payloadSize: 64
        );
        Assert.Equal(expected: (nint)slot, actual: (nint)reacquired);
        Assert.Equal(expected: (byte)MetricSlotFlags.Active, actual: reacquired->Flags);
        Assert.Equal(expected: 2u, actual: reacquired->Sequence);

        ReclaimSlot(registry, (int)(reacquired - registry.BasePointer));
    }

    [Fact]
    public async Task ConcurrentLeaseAndReclamation_MaintainsIntegrityAndZeroLeaks()
    {
        const int capacity = 128;
        const int workerThreads = 8;
        const int iterationsPerWorker = 5000;

        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        using var cts = new CancellationTokenSource(delay: TimeSpan.FromSeconds(5));
        CancellationToken token = cts.Token;

        var activeLeases = new ConcurrentDictionary<nint, byte>();
        int duplicateLeaseDetected = 0;

        var workers = new Task[workerThreads];
        for (int i = 0; i < workerThreads; i++)
        {
            byte highwayId = (byte)i;
            workers[i] = Task.Run(() =>
            {
                var localAllocations = new nint[16];
                int localCount = 0;

                for (
                    int iter = 0;
                    iter < iterationsPerWorker && !token.IsCancellationRequested;
                    iter++
                )
                {
                    // Action 1: Lease if local capacity permits
                    if (localCount < localAllocations.Length)
                    {
                        unsafe
                        {
                            MetricSnapshotSlot* slot = registry.LeaseSlot(
                                metricTypeId: 101,
                                nodeId: 1,
                                highwayId: highwayId,
                                payloadSize: 64
                            );
                            if (slot != null)
                            {
                                nint slotAddr = (nint)slot;
                                if (!activeLeases.TryAdd(slotAddr, 1))
                                {
                                    Interlocked.Increment(ref duplicateLeaseDetected);
                                }

                                localAllocations[localCount++] = slotAddr;
                            }
                        }
                    }

                    // Action 2: Reclaim slots cooperatively
                    if (localCount > 0 && (iter & 1) == 0)
                    {
                        int targetIdx = localCount - 1;
                        nint toFree = localAllocations[targetIdx];

                        activeLeases.TryRemove(toFree, out _);
                        unsafe
                        {
                            var slotToFree = (MetricSnapshotSlot*)toFree;
                            int slotIndex = (int)(slotToFree - registry.BasePointer);
                            ReclaimSlot(registry, slotIndex);
                        }

                        localAllocations[targetIdx] = 0;
                        localCount--;
                    }
                }

                // Clean up remaining thread-local allocations
                for (int idx = 0; idx < localCount; idx++)
                {
                    nint toFree = localAllocations[idx];
                    activeLeases.TryRemove(toFree, out _);
                    unsafe
                    {
                        var slotToFree = (MetricSnapshotSlot*)toFree;
                        int slotIndex = (int)(slotToFree - registry.BasePointer);
                        ReclaimSlot(registry, slotIndex);
                    }
                }
            });
        }

        await Task.WhenAll(workers);

        Assert.Equal(0, duplicateLeaseDetected);
        Assert.Empty(activeLeases);

        // Final verification: Registry must be fully recovered
        ValidateFullCapacityReacquisition(registry, capacity);
    }

    [Fact]
    public async Task ConcurrentReclamationRaces_DoNotCorruptStack()
    {
        const int capacity = 64;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);

        // Lease all slots
        var slots = new int[capacity];
        for (int i = 0; i < capacity; i++)
        {
            unsafe
            {
                MetricSnapshotSlot* s = registry.LeaseSlot(
                    metricTypeId: 1,
                    nodeId: 1,
                    highwayId: 0
                );
                Assert.NotEqual(0, (nint)s);
                slots[i] = (int)(s - registry.BasePointer);
            }
        }

        // Concurrently race MarkForReclamation and FinalizeReclamation on the same indices across multiple threads
        var raceTasks = new Task[4];
        for (int t = 0; t < raceTasks.Length; t++)
        {
            raceTasks[t] = Task.Run(() =>
            {
                for (int i = 0; i < capacity; i++)
                {
                    registry.TryMarkForReclamation(slots[i]);
                    registry.FinalizeReclamation(slots[i]);
                }
            });
        }

        await Task.WhenAll(raceTasks);

        // Validate that each index was pushed exactly once and no stack cycles formed
        ValidateFullCapacityReacquisition(registry, capacity);
    }

    [Fact]
    public unsafe void LeaseSlot_WhenSaturatedAndTelemetryBound_EmitsExhaustionEvent()
    {
        const int capacity = 4;
        using var registry = new LeasedMetricSlotRegistry(capacity: capacity);
        using var oobRing = new BoundedMpscRing<EventEnvelope>(elementCapacity: 64);
        DiagnosticGate* gate = AllocGate();

        try
        {
            var oob = new OutOfBandProbeContext(gate, nodeId: 42, ring: oobRing);
            registry.BindTelemetry(oob, nodeId: 42);

            // Saturate all 4 slots
            var leased = new int[capacity];
            for (int i = 0; i < capacity; i++)
            {
                MetricSnapshotSlot* s = registry.LeaseSlot(
                    metricTypeId: 1,
                    nodeId: 42,
                    highwayId: 0
                );
                Assert.True(s != null);
                leased[i] = (int)(s - registry.BasePointer);
            }

            Assert.Equal(capacity, registry.ActiveSlots);

            // 5th attempt must return null AND trigger TryMetricRegistryExhausted
            Assert.True(registry.LeaseSlot(metricTypeId: 1, nodeId: 42, highwayId: 0) == null);

            // Verify OOB ring received the exhaustion event
            var consumer = new SingleEnvelopeConsumer();
            int drained = oobRing.DrainBatch(ref consumer, maxBatchSize: 1);
            Assert.Equal(1, drained);
            Assert.True(consumer.HasEnvelope);
            Assert.Equal(42, consumer.Envelope.NodeId);
            Assert.Equal(DiagnosticGate.OutOfBandHighway, consumer.Envelope.HighwayId);
            Assert.Equal((byte)DiagnosticLevel.Critical, consumer.Envelope.Level);

            // Verify edge-triggering: duplicate failed leases do NOT emit duplicate events
            Assert.True(registry.LeaseSlot(metricTypeId: 1, nodeId: 42, highwayId: 0) == null);
            var duplicateConsumer = new SingleEnvelopeConsumer();
            int duplicateDrained = oobRing.DrainBatch(ref duplicateConsumer, maxBatchSize: 1);
            Assert.Equal(0, duplicateDrained);
            Assert.False(duplicateConsumer.HasEnvelope);

            // Clean up slots
            for (int i = 0; i < capacity; i++)
            {
                ReclaimSlot(registry, leased[i]);
            }

            Assert.Equal(0, registry.ActiveSlots);
        }
        finally
        {
            NativeMemory.AlignedFree(gate);
        }
    }

    #region Helpers & Unmanaged Consumer

    [StructLayout(LayoutKind.Sequential)]
    private struct SingleEnvelopeConsumer : IValueConsumer<EventEnvelope>
    {
        public EventEnvelope Envelope;
        public bool HasEnvelope;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Consume(in EventEnvelope value)
        {
            Envelope = value;
            HasEnvelope = true;
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe DiagnosticGate* AllocGate()
    {
        var ptr = (DiagnosticGate*)NativeMemory.AlignedAlloc((nuint)sizeof(DiagnosticGate), 64);
        NativeMemory.Clear(ptr, (nuint)sizeof(DiagnosticGate));
        ptr->SetGlobalLevel(DiagnosticLevel.Info);
        return ptr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReclaimSlot(LeasedMetricSlotRegistry registry, int slotIndex)
    {
        registry.TryMarkForReclamation(slotIndex);
        registry.FinalizeReclamation(slotIndex);
    }

    private static unsafe void ValidateFullCapacityReacquisition(
        LeasedMetricSlotRegistry registry,
        int capacity
    )
    {
        var finalValidationIndices = new int[capacity];
        for (int i = 0; i < capacity; i++)
        {
            MetricSnapshotSlot* slot = registry.LeaseSlot(
                metricTypeId: 500,
                nodeId: 1,
                highwayId: 0,
                payloadSize: 64
            );
            Assert.NotEqual(0, (nint)slot);
            finalValidationIndices[i] = (int)(slot - registry.BasePointer);
        }

        // Slab must be completely saturated
        Assert.Equal(
            0,
            (nint)registry.LeaseSlot(metricTypeId: 999, nodeId: 1, highwayId: 0, payloadSize: 64)
        );

        for (int i = 0; i < capacity; i++)
        {
            ReclaimSlot(registry, finalValidationIndices[i]);
        }
    }

    #endregion
}
