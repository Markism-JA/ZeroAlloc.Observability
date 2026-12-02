using Microsoft.Extensions.DependencyInjection;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Probe;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Probe.Hosting.AspNetCore.Builder;

public interface IObservabilityProbeBuilder
{
    public IServiceCollection Services { get; }
    public ProbeHostOptions ProbeOptions { get; }
    public UltraGateProbeOptions TransportOptions { get; }
    public IngressBackpressurePolicy BackpressurePolicy { get; }
    public ProbeHighwayRegistry HighwayRegistry { get; }

    /// <summary>
    /// Configures the domain options for the underlying <see cref="ProbeHost"/>.
    /// </summary>
    public IObservabilityProbeBuilder ConfigureProbe(Func<ProbeHostOptions, ProbeHostOptions> configure);

    /// <summary>
    /// Configures SPSC telemetry highways during assembly.
    /// </summary>
    public IObservabilityProbeBuilder ConfigureHighways(Action<ProbeHighwayRegistry> configure);

    /// <summary>
    /// Declares a named SPSC telemetry highway lane with an optional explicit byte ID.
    /// </summary>
    public IObservabilityProbeBuilder DefineHighway(
        string name,
        byte? highwayId = null,
        string? description = null
    );

    /// <summary>
    /// Configures the UltraGate transport and route options for the probe bridge.
    /// </summary>
    public IObservabilityProbeBuilder ConfigureTransport(
        Func<UltraGateProbeOptions, UltraGateProbeOptions> configure
    );

    /// <summary>
    /// Sets the ingress backpressure policy for incoming diagnostic gate command packets.
    /// </summary>
    public IObservabilityProbeBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy);

    /// <summary>
    /// Overrides default ClusterHost resolution with a custom ProbeHostEnvironment factory.
    /// </summary>
    public IObservabilityProbeBuilder UseCustomEnvironment(
        Func<IServiceProvider, ProbeHostEnvironment> factory
    );
}
