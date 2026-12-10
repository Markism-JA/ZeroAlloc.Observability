using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Synchronization;

namespace Observability.Reader.Client;

/// <summary>
/// High-level, zero-allocation reader session coordinating topology discovery,
/// merged multi-node event streaming, cluster-wide metric sweeps, and driver telemetry.
/// </summary>
public sealed partial class ClusterReaderSession : IDisposable
{
    private readonly ClusterTopologyTracker _tracker;
    private readonly ClusterEventStreamMultiplexer _multiplexer;
    private readonly ClusterEventHistoricalMultiplexer _eventHistoricalMultiplexer;
    private readonly ClusterMetricsAggregator _metricsAggregator;
    private readonly ClusterDriverMetricsAggregator _driverMetricsAggregator;

    private readonly int[] _clusterMetricDeltaCache;
    private readonly uint[] _clusterDriverVersionCache;

    private ushort _metricNodeCursor;
    private ushort _metricSlotCursor;
    private ushort _driverNodeCursor;
    private ushort _driverSlotCursor;
    private int _isDisposed;

    public int MaxNodes => _tracker.MaxNodes;

    public ClusterReaderSession(in ClusterDiscoveryOptions options)
    {
        _tracker = new ClusterTopologyTracker(in options);
        _multiplexer = new ClusterEventStreamMultiplexer(_tracker);
        _eventHistoricalMultiplexer = new ClusterEventHistoricalMultiplexer(_tracker);
        _metricsAggregator = new ClusterMetricsAggregator(_tracker);
        _driverMetricsAggregator = new ClusterDriverMetricsAggregator(_tracker);

        // Pre-allocate flat delta cache: MaxNodes * 4096 slots
        _clusterMetricDeltaCache = new int[
            options.MaxDiscoveredNodes * DoubleBufferReader.MaxSupportedSlots
        ];
        _clusterMetricDeltaCache.AsSpan().Fill(-1);

        // Pre-allocate flat driver version cache: MaxNodes * 64 slots
        _clusterDriverVersionCache = new uint[
            options.MaxDiscoveredNodes * DriverMetricsReader.MaxDrivers
        ];
        _clusterDriverVersionCache.AsSpan().Clear();
    }

    public static ClusterReaderSession CreateDefault() => new(in ClusterDiscoveryOptions.Default);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        _tracker.Dispose();
    }
}
