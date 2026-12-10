using System.Runtime.InteropServices;
using Observability.Runtime.Probe.Sinks;

namespace Observability.Runtime.Probe.Hosting;

/// <summary>
/// Unmanaged bundle of pre-composed dispatch and notification sinks consumed by the Probe pipeline.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ProbeSinks(
    UnmanagedObservabilityBatchSink EventSink,
    UnmanagedObservabilityBatchSink MetricSink,
    UnmanagedFlushSink FlushSink,
    UnmanagedGateSink GateSink = default,
    UnmanagedGateResponseSink GateResponseSink = default
);
