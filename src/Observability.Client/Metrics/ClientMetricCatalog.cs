using System.Runtime.CompilerServices;
using Memory.Collections.FlatMap;

namespace Observability.Client.Metrics;

/// <summary>
/// Unmanaged high-performance registry mapping MetricTypeId to zero-allocation UTF-8 formatting function pointers.
/// Backed by NativeFlatMap to guarantee less than 1.5 probe cache lookups with 0 GC overhead.
/// </summary>
public sealed unsafe class ClientMetricCatalog(int capacity = 64) : IDisposable
{
    private static ClientMetricCatalog? _default;
    public static ClientMetricCatalog Default => _default ??= new ClientMetricCatalog(64);

    private readonly FlatMap<uint, MetricFormatterDescriptor> _map = new(capacity);
    private int _isDisposed;

    /// <summary>
    /// Registers an unmanaged metric type and its formatter thunk.
    /// Thread-safe for the setup phase; zero GC allocations.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Register(
        uint metricTypeId,
        string displayName,
        delegate* <MetricSnapshotSlot*, byte*, int, int> formatter
    )
    {
        var descriptor = new MetricFormatterDescriptor(displayName, formatter);

        // Remove prior entry on reload/re-register to stay idempotent across Unity Play Mode restarts
        _map.Remove(metricTypeId);
        _map.TryAdd(metricTypeId, in descriptor);
    }

    /// <summary>
    /// Registers an unmanaged metric type using a UTF-8 literal string (e.g. "Sim\0"u8).
    /// Pure zero-allocation registration path.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Register(
        uint metricTypeId,
        ReadOnlySpan<byte> displayNameUtf8,
        delegate* <MetricSnapshotSlot*, byte*, int, int> formatter
    )
    {
        var descriptor = new MetricFormatterDescriptor(displayNameUtf8, formatter);
        _map.Remove(metricTypeId);
        _map.TryAdd(metricTypeId, in descriptor);
    }

    /// <summary>
    /// Transcodes any active slot into a UTF-8 destination span with zero GC allocations.
    /// Validates Seqlock consistency around the formatter invocation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryFormatSlot(
        MetricSnapshotSlot* slot,
        Span<byte> destination,
        out ReadOnlySpan<byte> displayNameUtf8,
        out int bytesWritten
    )
    {
        uint typeId = slot->MetricTypeId;
        if (!_map.TryGetValue(typeId, out MetricFormatterDescriptor descriptor))
        {
            displayNameUtf8 = "Unknown"u8;
            bytesWritten = 0;
            return false;
        }

        displayNameUtf8 = descriptor.GetNameSpan();

        // Begin Seqlock Read
        uint seq = slot->BeginRead();
        if (seq < 2 || (seq & 1) != 0)
        {
            bytesWritten = 0;
            return false;
        }

        fixed (byte* pDest = destination)
        {
            bytesWritten = descriptor.Formatter(slot, pDest, destination.Length);
        }

        if (!slot->ValidateRead(seq))
        {
            bytesWritten = 0;
            return false;
        }

        return true;
    }

    public void Clear()
    {
        _map.Clear();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            _map.Dispose();
            if (ReferenceEquals(_default, this))
            {
                _default = null;
            }
        }
    }
}
