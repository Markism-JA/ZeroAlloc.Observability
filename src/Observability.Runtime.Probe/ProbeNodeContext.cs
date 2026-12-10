using System.Runtime.CompilerServices;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Gating;
using Observability.Runtime.Probe.Hosting;

namespace Observability.Runtime.Probe;

/// <summary>
/// Lightweight handle to an active Probe runtime node.
/// Passed to domain managers and subsystem roots to provision telemetry endpoints.
/// </summary>
public readonly unsafe struct ProbeNodeContext
{
    private readonly ProbeHost _host;

    public ushort NodeId => _host.NodeId;
    public DiagnosticGate* Gate => _host.Gate;
    public DiagnosticGateController GateController => _host.GateController;
    public LeasedMetricSlotRegistry MetricRegistry => _host.MetricRegistry;
    public OutOfBandProbeContext OutOfBand => _host.OutOfBand;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ProbeNodeContext(ProbeHost host)
    {
        _host = host;
    }

    /// <summary>
    /// Creates the dedicated SPSC telemetry context for a pinned Highway worker lane.
    /// Must be called only once per highwayId.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HighwayProbeContext CreateHighwayContext(byte highwayId)
    {
        return _host.CreateHighwayContext(highwayId);
    }

    /// <summary>
    /// Leases a dynamic Seqlock metric slot wrapped in an RAII lifecycle handle.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricHandle LeaseMetric(ushort metricTypeId, byte highwayId = 0, byte payloadSize = 64)
    {
        MetricSnapshotSlot* slot = _host.MetricRegistry.LeaseSlot(
            metricTypeId: metricTypeId,
            nodeId: _host.NodeId,
            highwayId: highwayId,
            payloadSize: payloadSize
        );

        return new MetricHandle(_host.MetricRegistry, slot);
    }
}
