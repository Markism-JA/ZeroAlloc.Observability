using System.Diagnostics;
using System.Reflection;
using Observability.Core.Egress;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Reader.Tests.Fixtures;

namespace Observability.Reader.Tests;

public unsafe class ClusterTopologyTrackerTests
{
    [Fact]
    public void PollTopology_LivenessStateMachine_TransitionsActiveToStaleAndDead()
    {
        var options = CreateDiscoveryOptions(
            maxNodes: 1,
            staleSec: 2,
            deadSec: 5,
            autoDetach: true
        );
        using var tracker = new ClusterTopologyTracker(in options);
        using var fixture = new ShmTelemetryFixture(options.SegmentPrefix, nodeId: 1);

        Span<NodeTransition> transitions = stackalloc NodeTransition[4];

        // 1. Initial poll discovers segment in /dev/shm and attaches slot
        fixture.Session.BeatHeartbeat();
        int count = tracker.PollTopology(transitions);
        Assert.Equal(1, count);
        Assert.Equal(1, transitions[0].NodeId);
        Assert.Equal(NodeTransitionType.Attached, transitions[0].Transition);
        Assert.Equal(NodeLivenessState.Active, tracker.GetSlotRef(0).Liveness);

        // Steady-state poll with fresh heartbeat -> 0 transitions
        count = tracker.PollTopology(transitions);
        Assert.Equal(0, count);

        // 2. Simulate time passing past StaleThresholdSeconds (e.g., 3s elapsed > 2s)
        long staleDeltaTicks = (options.StaleThresholdSeconds + 1) * Stopwatch.Frequency;
        fixture.Superblock->HeartbeatTicks = Stopwatch.GetTimestamp() - staleDeltaTicks;

        count = tracker.PollTopology(transitions);
        Assert.True(count >= 1);
        Assert.Equal(1, transitions[0].NodeId);
        Assert.Equal(NodeTransitionType.BecameStale, transitions[0].Transition);
        Assert.Equal(NodeLivenessState.Stale, tracker.GetSlotRef(0).Liveness);

        // 3. Advance past DeadThresholdSeconds (e.g., 6s elapsed > 5s)
        long deadDeltaTicks = (options.DeadThresholdSeconds + 1) * Stopwatch.Frequency;
        fixture.Superblock->HeartbeatTicks = Stopwatch.GetTimestamp() - deadDeltaTicks;

        count = tracker.PollTopology(transitions);
        Assert.True(count >= 1);
        Assert.Equal(1, transitions[0].NodeId);
        Assert.Equal(NodeTransitionType.BecameDead, transitions[0].Transition);

        // AutoDetachDeadNodes was configured to true -> slot mapping must be detached
        ref readonly var slot = ref tracker.GetSlotRef(0);
        Assert.False(slot.IsOccupied);
    }

    [Fact]
    public void PollTopology_ProducerGenerationRestart_DetachesOldAndAttachesNew()
    {
        var options = CreateDiscoveryOptions(maxNodes: 1);
        using var tracker = new ClusterTopologyTracker(in options);

        // 1. Initially attached with generation 1000
        using (var fixture1 = new ShmTelemetryFixture(options.SegmentPrefix, nodeId: 1))
        {
            fixture1.Superblock->CreatedTimestampTicks = 1000;
            fixture1.Session.BeatHeartbeat();

            Span<NodeTransition> transitions = stackalloc NodeTransition[4];
            int initialCount = tracker.PollTopology(transitions);
            Assert.Equal(1, initialCount);
            Assert.Equal(1, transitions[0].NodeId);
            Assert.Equal(NodeTransitionType.Attached, transitions[0].Transition);

            // Steady-state verification
            Assert.Equal(0, tracker.PollTopology(transitions));
        } // fixture1 disposes and unlinks /dev/shm

        // 2. Producer reboots with identical NodeId but new generation timestamp 2000
        using (var fixture2 = new ShmTelemetryFixture(options.SegmentPrefix, nodeId: 1))
        {
            fixture2.Superblock->CreatedTimestampTicks = 2000;
            fixture2.Session.BeatHeartbeat();

            // 3. Next sweep detects generation mismatch, detaches old slot, and attaches new generation
            Span<NodeTransition> transitions = stackalloc NodeTransition[4];
            int count = tracker.PollTopology(transitions);
            Assert.True(count >= 1);
            Assert.Equal(1, transitions[0].NodeId);
            Assert.Equal(NodeTransitionType.Attached, transitions[0].Transition);

            ref readonly var slot = ref tracker.GetSlotRef(0);
            Assert.True(slot.IsOccupied);
            Assert.NotNull((IntPtr)slot.Superblock);
            Assert.Equal(2000, slot.Superblock->CreatedTimestampTicks);
            Assert.Equal(2000, slot.CreatedTimestampTicks);
            Assert.Equal(NodeLivenessState.Active, slot.Liveness);
        }
    }

    [Fact]
    public void ReadDaemonEvents_CursorPersistence_AdvancesAndPersistsAcrossPolls()
    {
        var options = CreateDiscoveryOptions(maxNodes: 1);
        using var session = new ClusterReaderSession(in options);
        using var fixture = new ShmTelemetryFixture(
            options.SegmentPrefix,
            nodeId: 1,
            devtCapacity: 64
        );

        // Initial poll discovers file in /dev/shm and registers NodeId -> SlotIndex mapping
        Span<NodeTransition> initialTransitions = stackalloc NodeTransition[4];
        int attachedCount = session.PollTopology(initialTransitions);
        Assert.Equal(1, attachedCount);
        Assert.Equal(NodeTransitionType.Attached, initialTransitions[0].Transition);

        // 1. Write 10 diagnostic events into the DEVT partition
        WriteDaemonEvents(fixture, count: 10);

        Span<DaemonDiagnosticEvent> destination = stackalloc DaemonDiagnosticEvent[16];
        var filter = DaemonEventFilterDescriptor.CreateDefault();

        // 2. Drain events via high-level session facade
        int read = session.ReadDaemonEvents(nodeId: 1, destination, in filter, out long dropped);

        Assert.Equal(10, read);
        Assert.Equal(0, dropped);

        // Verify slot cursor persisted in-place
        var tracker = GetTracker(session);
        ref readonly var slot = ref tracker.GetSlotRef(0);
        Assert.Equal(10, slot.DaemonEventReadCursor);

        // 3. Run topology sweep; verify polling passes do not reset or corrupt cursor
        Span<NodeTransition> transitions = stackalloc NodeTransition[4];
        int pollCount = session.PollTopology(transitions);
        Assert.Equal(0, pollCount); // Steady state: 0 transitions

        ref readonly var slotAfterPoll = ref tracker.GetSlotRef(0);
        Assert.Equal(10, slotAfterPoll.DaemonEventReadCursor);

        // 4. Subsequent read without new producer events must return 0
        int secondRead = session.ReadDaemonEvents(nodeId: 1, destination, in filter, out dropped);
        Assert.Equal(0, secondRead);
        Assert.Equal(10, tracker.GetSlotRef(0).DaemonEventReadCursor);

        // 5. Append 5 more events; verify drain continues from cursor index 10 -> 15
        WriteDaemonEvents(fixture, count: 5);
        int thirdRead = session.ReadDaemonEvents(nodeId: 1, destination, in filter, out dropped);
        Assert.Equal(5, thirdRead);
        Assert.Equal(15, tracker.GetSlotRef(0).DaemonEventReadCursor);
    }

    private static void WriteDaemonEvents(ShmTelemetryFixture fixture, int count)
    {
        var devtRegion = fixture.GetRegion(SharedMemSegments.DaemonEvents);
        byte* devtPtr = devtRegion.Pointer;
        long* writeCursor = (long*)devtPtr;
        DaemonDiagnosticEvent* slots = (DaemonDiagnosticEvent*)(devtPtr + 64);
        int mask = fixture.DevtCapacity - 1;

        for (int i = 0; i < count; i++)
        {
            long cursor = *writeCursor;
            int idx = (int)(cursor & mask);
            slots[idx] = new DaemonDiagnosticEvent
            {
                TimestampTicks = (i + 1) * 1000,
                CurrentEpoch = 1,
                Kind = default,
                DriverId = 1,
                ConsecutiveFailures = 0,
                LastErrorCode = 100 + i,
                ContextData = (uint)(100 + i),
            };
            *writeCursor = cursor + 1;
        }
    }

    private static ClusterTopologyTracker GetTracker(ClusterReaderSession session)
    {
        var field = typeof(ClusterReaderSession).GetField(
            "_tracker",
            BindingFlags.NonPublic | BindingFlags.Instance
        );
        Assert.NotNull(field);
        return (ClusterTopologyTracker)field.GetValue(session)!;
    }

    private static ClusterDiscoveryOptions CreateDiscoveryOptions(
        int maxNodes,
        int staleSec = 3,
        int deadSec = 10,
        bool autoDetach = false
    ) =>
        new()
        {
            SegmentPrefix = "mock_telemetry_test",
            ExpectedMagic = MemDefaults.DefaultExpectedMagic,
            ExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion,
            MaxDiscoveredNodes = maxNodes,
            StaleThresholdSeconds = staleSec,
            DeadThresholdSeconds = deadSec,
            AutoDetachDeadNodes = autoDetach,
        };
}
