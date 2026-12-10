using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Tests.Fixtures;
using Platform.Memory.Shared;

namespace Observability.Reader.Tests;

public unsafe class NodeSuperblockValidatorTests
{
    [Fact]
    public void Validate_ValidLayout_ReturnsValid()
    {
        using var fixture = new MockTelemetrySegment(nodeId: 42);

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: 42,
            out var partitions
        );

        Assert.Equal(SuperblockValidationResult.Valid, result);
        Assert.Equal(SharedMemSegments.DaemonMetrics, partitions.DaemonMetrics.Tag);
        Assert.Equal(SharedMemSegments.DaemonEvents, partitions.DaemonEvents.Tag);
        Assert.Equal(SharedMemSegments.MetricSlab, partitions.MetricSlab.Tag);
        Assert.Equal(SharedMemSegments.EventWindow, partitions.EventWindow.Tag);
    }

    [Fact]
    public void Validate_NullSuperblock_ReturnsNullSuperblock()
    {
        var result = NodeSuperblockValidator.Validate(
            null,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null
        );

        Assert.Equal(SuperblockValidationResult.NullSuperblock, result);
    }

    [Theory]
    [InlineData(SharedMemoryState.Uninitialized, SuperblockValidationResult.NotReady)]
    [InlineData(SharedMemoryState.TornDown, SuperblockValidationResult.TornDown)]
    [InlineData(SharedMemoryState.Faulted, SuperblockValidationResult.Faulted)]
    public void Validate_NonReadyState_RejectsWithoutParsing(
        SharedMemoryState state,
        SuperblockValidationResult expected
    )
    {
        using var fixture = new MockTelemetrySegment();
        fixture.Superblock->State = (uint)state;

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion
        );

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Validate_MagicAndAbiMismatch_RejectsImmediately()
    {
        using var fixture = new MockTelemetrySegment(magic: 0xDEADBEEF);
        var magicResult = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion
        );
        Assert.Equal(SuperblockValidationResult.InvalidMagic, magicResult);

        using var fixture2 = new MockTelemetrySegment(abiVersion: 999);
        var abiResult = NodeSuperblockValidator.Validate(
            fixture2.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion
        );
        Assert.Equal(SuperblockValidationResult.AbiVersionMismatch, abiResult);
    }

    [Fact]
    public void Validate_NodeIdMismatch_RejectsWhenExpectedNodeIdSupplied()
    {
        using var fixture = new MockTelemetrySegment(nodeId: 10);
        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: 11
        );

        Assert.Equal(SuperblockValidationResult.NodeIdMismatch, result);
    }

    [Fact]
    public void Validate_DevtPartitionUnderflow_ReturnsCorruptedPartitions()
    {
        using var fixture = new MockTelemetrySegment();
        SharedMemoryRegionEntry* regions = fixture.Superblock->GetRegionEntries();

        // DEVT requires a 64-byte header + at least 1 DaemonDiagnosticEvent (64 bytes) = 128 bytes.
        // Set Length to 64 to trigger underflow on: (Length - 64) / sizeof(...)
        regions[1].Length = 64;

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out _
        );

        Assert.Equal(SuperblockValidationResult.CorruptedPartitions, result);
    }

    [Fact]
    public void Validate_EvntRingCapacityNotPowerOfTwo_ReturnsCorruptedPartitions()
    {
        using var fixture = new MockTelemetrySegment();
        SharedMemoryRegionEntry* regions = fixture.Superblock->GetRegionEntries();

        // 64-byte header + 1000 slots (1000 is not power of 2)
        nuint slotSize = (nuint)sizeof(CircularWindowSlot<EventEnvelope>);
        regions[3].Length = 64 + (1000 * slotSize);

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out _
        );

        Assert.Equal(SuperblockValidationResult.CorruptedPartitions, result);
    }

    [Fact]
    public void Validate_DuplicatePartitionTags_ReturnsCorruptedPartitions()
    {
        using var fixture = new MockTelemetrySegment();
        SharedMemoryRegionEntry* regions = fixture.Superblock->GetRegionEntries();

        // Duplicate DAEM tag into slot 1
        regions[1].Tag = SharedMemSegments.DaemonMetrics;

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out _
        );

        Assert.Equal(SuperblockValidationResult.CorruptedPartitions, result);
    }

    [Fact]
    public void Validate_OverlappingPartitions_ReturnsCorruptedPartitions()
    {
        using var fixture = new MockTelemetrySegment();
        SharedMemoryRegionEntry* regions = fixture.Superblock->GetRegionEntries();

        // Shift METR offset backward to overlap with DEVT
        regions[2].Offset = regions[1].Offset + 16;

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out _
        );

        Assert.Equal(SuperblockValidationResult.CorruptedPartitions, result);
    }

    [Fact]
    public void Validate_OffsetAdditionOverflow_ReturnsCorruptedPartitions()
    {
        using var fixture = new MockTelemetrySegment();
        SharedMemoryRegionEntry* regions = fixture.Superblock->GetRegionEntries();

        // Length causes nuint wrapping: Offset + Length < Offset
        regions[3].Offset = fixture.TotalByteLength - 16;
        regions[3].Length = nuint.MaxValue;

        var result = NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out _
        );

        Assert.Equal(SuperblockValidationResult.CorruptedPartitions, result);
    }
}
