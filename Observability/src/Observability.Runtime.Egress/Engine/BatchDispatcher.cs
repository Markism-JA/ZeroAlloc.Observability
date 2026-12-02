using System.Runtime.CompilerServices;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;

namespace Observability.Runtime.Egress.Engine;

public static unsafe class BatchDispatcher
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void IngestWireBatch(
        EgressDriverRegistry registry,
        byte* wireBatchBuffer,
        int totalBytes
    )
    {
        if (totalBytes < ObservabilityBatchHeader.HeaderSize)
            return;

        // 1. Unpack the header in-place
        var header = (ObservabilityBatchHeader*)wireBatchBuffer;

        // 2. Advance the pointer past the 16-byte header to the start of the typed array
        byte* payload = wireBatchBuffer + ObservabilityBatchHeader.HeaderSize;
        int count = header->ItemCount;

        // 3. Demultiplex to the registry based on the batch kind
        if (header->BatchKind == ObservabilityKind.Events)
        {
            registry.DispatchEvents(
                header,
                (EventEnvelope*)payload, // Zero-copy struct reinterpretation
                count
            );
        }
        else if (header->BatchKind == ObservabilityKind.Metrics)
        {
            registry.DispatchMetrics(
                header,
                (MetricSnapshotFrame*)payload, // Zero-copy struct reinterpretation
                count
            );
        }
    }
}
