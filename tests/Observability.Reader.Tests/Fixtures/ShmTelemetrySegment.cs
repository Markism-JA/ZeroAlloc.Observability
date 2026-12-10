using System.Numerics;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Platform.Memory;
using Platform.Memory.Shared;

namespace Observability.Reader.Tests.Fixtures;

public sealed unsafe class ShmTelemetryFixture : IDisposable
{
    private const nuint RingHeaderSize = 64;
    private const int MaxDrivers = 64;

    private readonly string _shmName;
    private readonly SharedMemorySession _session;
    private int _isDisposed;

    public SharedMemorySession Session => _session;
    public SharedMemorySuperblock* Superblock =>
        (SharedMemorySuperblock*)_session.UnderlyingMap.Pointer;
    public byte* BasePointer => _session.UnderlyingMap.Pointer;
    public nuint TotalByteLength => _session.TotalLength;

    public int DevtCapacity { get; }
    public int EvntCapacity { get; }
    public int MetricSlotCount { get; }
    public int DriverSlotCount => MaxDrivers;

    public EgressDriverMetrics* DriverMetricsSlab =>
        (EgressDriverMetrics*)_session.GetRegion(SharedMemSegments.DriverMetrics).Pointer;

    public ShmTelemetryFixture(
        string segmentPrefix,
        ushort nodeId,
        uint magic = MemDefaults.DefaultExpectedMagic,
        uint abiVersion = MemDefaults.DefaultExpectedAbiVersion,
        int devtCapacity = 64,
        int evntCapacity = 64,
        int metricSlotCount = MetricSlabLayout.MaxMetricTypes
    )
    {
        if (!BitOperations.IsPow2((uint)devtCapacity))
            throw new ArgumentException(
                "DEVT capacity must be a power of two.",
                nameof(devtCapacity)
            );
        if (!BitOperations.IsPow2((uint)evntCapacity))
            throw new ArgumentException(
                "EVNT capacity must be a power of two.",
                nameof(evntCapacity)
            );

        DevtCapacity = devtCapacity;
        EvntCapacity = evntCapacity;
        MetricSlotCount = metricSlotCount;

        _shmName = $"{segmentPrefix}_{nodeId}";

        // Clear any stale POSIX object left behind by an ungraceful shutdown
        NativeMemoryMap.UnlinkShared(_shmName);

        // 1. Build layout specification via SharedMemoryPlan (matching EgressHost)
        var plan = new SharedMemoryPlan();

        nuint daemSize = (nuint)sizeof(EgressDaemonMetrics);
        nuint devtSize = RingHeaderSize + (nuint)(devtCapacity * sizeof(DaemonDiagnosticEvent));
        nuint drvmSize = (nuint)(MaxDrivers * sizeof(EgressDriverMetrics));
        nuint metrSize = MetricSlabLayout.TotalSlabBytes;

        nuint evntSize =
            RingHeaderSize + (nuint)(evntCapacity * sizeof(CircularWindowSlot<EventEnvelope>));

        plan.AddRegion(SharedMemSegments.DaemonMetrics, daemSize, alignment: 64)
            .AddRegion(SharedMemSegments.DaemonEvents, devtSize, alignment: 64)
            .AddRegion(SharedMemSegments.DriverMetrics, drvmSize, alignment: 64)
            .AddRegion(SharedMemSegments.MetricSlab, metrSize, alignment: 64)
            .AddRegion(SharedMemSegments.EventWindow, evntSize, alignment: 64);

        // 2. Allocate, map, format superblock, and publish Ready state
        _session = SharedMemorySession.CreateShared(
            _shmName,
            magic,
            abiVersion,
            nodeId,
            plan,
            protection: MemoryMapProtection.ReadWrite,
            options: MemoryMapOptions.PreFault
        );

        // 3. Format MetricRegistry and initialize slots in shared memory
        SharedMemoryRegion metrRegion = _session.GetRegion(SharedMemSegments.MetricSlab);
        byte* metrBase = metrRegion.Pointer;

        // Zero-format the registry block
        MetricRegistry.Format(metrBase);

        // Initialize DoubleBufferedSlots to default quiescent state
        var slots = (DoubleBufferedSlot*)(metrBase + MetricSlabLayout.RegistryBytes);
        for (int i = 0; i < MetricSlabLayout.MaxMetricTypes; i++)
        {
            slots[i].ActiveIndex = -1;
            slots[i].Sequence = 0;
        }

        // 4. Zero driver metrics slab
        SharedMemoryRegion drvmRegion = _session.GetRegion(SharedMemSegments.DriverMetrics);
        NativeMemory.Clear(drvmRegion.Pointer, drvmSize);

        // 5. Initialize heartbeat
        _session.BeatHeartbeat();
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining
    )]
    public SharedMemoryRegion GetRegion(uint tag) => _session.GetRegion(tag);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        _session.Dispose();
        NativeMemoryMap.UnlinkShared(_shmName);
    }
}
