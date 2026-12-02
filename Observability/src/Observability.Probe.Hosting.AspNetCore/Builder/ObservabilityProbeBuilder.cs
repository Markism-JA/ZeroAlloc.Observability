using Microsoft.Extensions.DependencyInjection;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Probe;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Probe.Hosting.AspNetCore.Builder;

internal sealed class ObservabilityProbeBuilder(
    IServiceCollection services,
    ProbeHostOptions defaultProbeOptions,
    UltraGateProbeOptions defaultTransportOptions
) : IObservabilityProbeBuilder
{
    public IServiceCollection Services { get; } = services;
    public ProbeHostOptions ProbeOptions { get; private set; } = defaultProbeOptions;
    public UltraGateProbeOptions TransportOptions { get; private set; } = defaultTransportOptions;

    public IngressBackpressurePolicy BackpressurePolicy { get; private set; } =
        IngressBackpressurePolicy.DropSilently;

    public ProbeHighwayRegistry HighwayRegistry { get; } = new();

    public Func<IServiceProvider, ProbeHostEnvironment>? CustomEnvironmentFactory
    {
        get;
        private set;
    }

    public IObservabilityProbeBuilder ConfigureProbe(
        Func<ProbeHostOptions, ProbeHostOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        ProbeOptions = configure(ProbeOptions);
        return this;
    }

    public IObservabilityProbeBuilder ConfigureHighways(Action<ProbeHighwayRegistry> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(HighwayRegistry);
        return this;
    }

    public IObservabilityProbeBuilder DefineHighway(
        string name,
        byte? highwayId = null,
        string? description = null
    )
    {
        HighwayRegistry.DefineHighway(name, highwayId, description);
        return this;
    }

    public IObservabilityProbeBuilder ConfigureTransport(
        Func<UltraGateProbeOptions, UltraGateProbeOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        TransportOptions = configure(TransportOptions);
        return this;
    }

    public IObservabilityProbeBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy)
    {
        BackpressurePolicy = policy;
        return this;
    }

    public IObservabilityProbeBuilder UseCustomEnvironment(
        Func<IServiceProvider, ProbeHostEnvironment> factory
    )
    {
        ArgumentNullException.ThrowIfNull(factory);
        CustomEnvironmentFactory = factory;
        return this;
    }
}
