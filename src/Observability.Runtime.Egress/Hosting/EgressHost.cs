using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Memory.Collections.Spsc;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Runtime.Egress.Daemon;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.SharedMemory;
using Observability.Runtime.Egress.Sink;
using Platform.Memory;
using Platform.Memory.Shared;
using Platform.Threading;
using Platform.Time;

namespace Observability.Runtime.Egress.Hosting;

public sealed unsafe class EgressHost : IDisposable
{
    private const uint _egressMagic = MemDefaults.DefaultExpectedMagic;
    private const uint _egressAbiVersion = MemDefaults.DefaultExpectedAbiVersion;
    private const nuint _contextAlignment = 64;

    private readonly EgressHostOptions _options;
    private readonly SharedMemorySession _session;
    private readonly EgressDriverRegistry _registry;
    private readonly SpscRing<EgressWireBatch>[] _managedRings;
    private readonly NativeSpscRing<EgressWireBatch>*[] _nativeRings;
    private readonly IngestPortContext* _portContexts;
    private readonly EgressAggregatorDaemon _daemon;
    private readonly SharedMemoryStoreDriver _memStore;

    private int _isStarted;
    private int _isStopped;
    private int _isDisposed;

    public ushort NodeId => _options.NodeId;
    public EgressDriverRegistry Registry => _registry;
    public EgressHostOptions Options => _options;
    public bool IsRunning => _daemon.IsRunning && Volatile.Read(ref _isStopped) == 0;
    public SharedMemorySession Session => _session;

    /// <summary>
    /// Gets the primary ingress sink for single-producer or default usage (Port 0).
    /// </summary>
    public UnmanagedEgressIngestSink IngestSink => AcquireIngestSink(0);

    public EgressHost(EgressHostOptions options, PlatformClockBlock* clock = null)
    {
        options.Validate();
        _options = options;

        // Build the unified shared memory layout
        nuint eventWindowBytes =
            64
            + (
                (nuint)options.TelemetryEventCapacity
                * (nuint)sizeof(CircularWindowSlot<EventEnvelope>)
            );
        nuint daemonEventsBytes = (nuint)(
            64 + (options.DaemonEventCapacity * sizeof(DaemonDiagnosticEvent))
        );
        nuint driverMetricsBytes = (nuint)(
            EgressDriverRegistry.MaxDriverCeiling * sizeof(EgressDriverMetrics)
        );

        nuint metricSlabBytes = MetricSlabLayout.TotalSlabBytes;

        var plan = new SharedMemoryPlan()
            .AddRegion(
                SharedMemSegments.DaemonMetrics,
                (nuint)sizeof(EgressDaemonMetrics),
                alignment: 64
            )
            .AddRegion(SharedMemSegments.DaemonEvents, daemonEventsBytes, alignment: 64)
            .AddRegion(SharedMemSegments.DriverMetrics, driverMetricsBytes, alignment: 64)
            .AddRegion(SharedMemSegments.MetricSlab, metricSlabBytes, alignment: 64)
            .AddRegion(SharedMemSegments.EventWindow, eventWindowBytes, alignment: 64);

        TimeSpan timeout = TimeSpan.FromSeconds(options.ShmTimeoutSeconds);

        if (string.IsNullOrWhiteSpace(_options.PersistentFilePath))
        {
            string shmSegmentName = _options.ResolveSegmentName();
            _session = SharedMemorySession.OpenOrCreateShared(
                shmSegmentName,
                _egressMagic,
                _egressAbiVersion,
                options.NodeId,
                plan,
                timeout: timeout,
                protection: MemoryMapProtection.ReadWrite,
                options: MemoryMapOptions.PreFault
            );
        }
        else
        {
            nuint totalBytes = plan.CalculateTotalBytes();
            var fileMap = NativeMemoryMap.OpenOrCreateFile(
                _options.PersistentFilePath,
                totalBytes,
                MemoryMapProtection.ReadWrite,
                options: MemoryMapOptions.PreFault
            );

            var sb = (SharedMemorySuperblock*)fileMap.Pointer;
            uint state = Volatile.Read(ref sb->State);

            _session =
                state == (uint)SharedMemoryState.Uninitialized
                    ? SharedMemorySession.Create(
                        fileMap,
                        _egressMagic,
                        _egressAbiVersion,
                        options.NodeId,
                        plan
                    )
                    : SharedMemorySession.Attach(fileMap, _egressMagic, _egressAbiVersion, timeout);
        }

        SharedMemoryRegion drvmRegion = _session.GetRegion(SharedMemSegments.DriverMetrics);
        _registry = new EgressDriverRegistry(
            (EgressDriverMetrics*)drvmRegion.Pointer,
            _options.MaxDriverSlots
        );

        _memStore = new SharedMemoryStoreDriver(
            _session,
            options.TelemetryEventCapacity,
            options.DaemonEventCapacity,
            clock
        );
        _memStore.Register(_registry);

        // Initialize inbound SPSC rings
        int portCount = _options.InboundPortCount;
        _managedRings = new SpscRing<EgressWireBatch>[portCount];
        _nativeRings = new NativeSpscRing<EgressWireBatch>*[portCount];

        for (int i = 0; i < portCount; i++)
        {
            _managedRings[i] = new SpscRing<EgressWireBatch>(_options.InboundRingCapacity);
            _nativeRings[i] = _managedRings[i].DangerousGetNativePointer();
        }

        _daemon = new EgressAggregatorDaemon(
            _registry,
            _nativeRings,
            _memStore.DaemonMetrics,
            _memStore.DaemonLog,
            _options,
            clock
        );

        NativeThreadParkerHandle daemonWakeHandle = _daemon.WakeHandle;

        // 3. Allocate 64-byte aligned port contexts and bind the WakeHandle
        nuint contextBytes = (nuint)(portCount * sizeof(IngestPortContext));
        _portContexts = (IngestPortContext*)
            NativeMemory.AlignedAlloc(contextBytes, _contextAlignment);
        NativeMemory.Clear(_portContexts, contextBytes);

        for (int i = 0; i < portCount; i++)
        {
            IngestPortContext* ctx = _portContexts + i;
            ctx->Ring = _nativeRings[i];
            ctx->WakeHandle = daemonWakeHandle;
            ctx->IsActive = 1;
            ctx->PortIndex = i;
        }
    }

    /// <summary>
    /// Starts all registered egress drivers and spins up the aggregator daemon sweeper thread.
    /// </summary>
    public void Start()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            ThrowDisposed();

        if (Volatile.Read(ref _isStopped) != 0)
            throw new InvalidOperationException(
                "Cannot start an EgressHost that has already been stopped."
            );

        // Atomic reentrancy guard
        if (Interlocked.Exchange(ref _isStarted, 1) != 0)
            return;

        // Phase 1: Start driver background workers (e.g., ClickHouse socket loop)
        _registry.StartAll();

        // Phase 2: Start a daemon sweeper thread to begin feeding batches to drivers
        _daemon.Start();
    }

    /// <summary>
    /// Stops the pipeline deterministically: rejects new ingress, drains internal queues,
    /// seals partially filled driver slabs, and joins background worker threads.
    /// Does NOT free unmanaged memory, allowing metrics inspection and state verification.
    /// </summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _isStopped, 1) != 0)
            return;

        // PHASE 1: Circuit-break ingress ports
        if (_portContexts != null)
        {
            for (int i = 0; i < _options.InboundPortCount; i++)
            {
                Volatile.Write(ref (_portContexts + i)->IsActive, 0);
            }
        }

        // PHASE 2: Drain inbound pipeline & stop daemon
        try
        {
            _daemon.Dispose();
        }
        catch { }

        // PHASE 3: Flush and stop egress drivers
        try
        {
            // Force driver staging buffers (e.g. ClickHouse partition slabs) into outbound tickets
            _registry.FlushAll();
        }
        catch { }
        try
        {
            _registry.StopAll();
        }
        catch { }
    }

    /// <summary>
    /// Acquires an isolated 16-byte unmanaged ingestion sink for a dedicated worker thread or lane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnmanagedEgressIngestSink AcquireIngestSink(int portIndex)
    {
        if ((uint)portIndex >= (uint)_options.InboundPortCount)
            ThrowPortOutOfRange(portIndex, _options.InboundPortCount);

        return new UnmanagedEgressIngestSink(
            context: _portContexts + portIndex,
            tryEnqueue: &IngestPortDispatch.FastTryEnqueue
        );
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Ensure a pipeline is stopped and worker threads joined before freeing memory
        Stop();

        // PHASE 4: Teardown unmanaged memory & slabs
        if (_managedRings != null)
        {
            for (int i = 0; i < _managedRings.Length; i++)
            {
                _managedRings[i]?.Dispose();
            }
        }

        if (_portContexts != null)
        {
            NativeMemory.AlignedFree(_portContexts);
        }

        _registry.Dispose();
        _memStore.Dispose();
        _session.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed() => throw new ObjectDisposedException(nameof(EgressHost));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPortOutOfRange(int portIndex, int totalPorts) =>
        throw new ArgumentOutOfRangeException(
            nameof(portIndex),
            portIndex,
            $"Port index {portIndex} is out of range. Total configured ports: {totalPorts}."
        );
}
