using Microsoft.Extensions.DependencyInjection;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Runtime.Egress.Hosting;
using UltraGate.Bridge.Egress;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Egress.Hosting.AspNetCore.Builder;

internal sealed class ObservabilityEgressBuilder(
    IServiceCollection services,
    EgressHostOptions defaultEgressOptions,
    UltraGateEgressOptions defaultTransportOptions
) : IObservabilityEgressBuilder
{
    public IServiceCollection Services { get; } = services;
    public EgressHostOptions EgressOptions { get; private set; } = defaultEgressOptions;
    public UltraGateEgressOptions TransportOptions { get; private set; } = defaultTransportOptions;
    public int PortIndex { get; private set; } = 0;
    public IngressBackpressurePolicy BackpressurePolicy { get; private set; } =
        IngressBackpressurePolicy.DropSilently;
    public EgressDriverBuilder DriverBuilder { get; } = new();

    public readonly List<Func<IServiceProvider, EgressHost, IDisposable?>> DiDriverFactories = new();

    public Func<IServiceProvider, EgressHostEnvironment>? CustomEnvironmentFactory { get; private set; }

    public IObservabilityEgressBuilder ConfigureEgress(Func<EgressHostOptions, EgressHostOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EgressOptions = configure(EgressOptions);
        return this;
    }

    public IObservabilityEgressBuilder ConfigureTransport(
        Func<UltraGateEgressOptions, UltraGateEgressOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        TransportOptions = configure(TransportOptions);
        return this;
    }

    public IObservabilityEgressBuilder WithPortIndex(int portIndex)
    {
        PortIndex = portIndex;
        return this;
    }

    public IObservabilityEgressBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy)
    {
        BackpressurePolicy = policy;
        return this;
    }

    public IObservabilityEgressBuilder ConfigureDrivers(Action<EgressDriverBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(DriverBuilder);
        return this;
    }

    public IObservabilityEgressBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure
    )
    {
        DriverBuilder.WithClickHouse(configure);
        return this;
    }

    public unsafe IObservabilityEgressBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    )
    {
        DriverBuilder.WithClickHouse(configure, populateAction);
        return this;
    }

    public IObservabilityEgressBuilder WithClickHouse(in ClickHouseDriverOptions options)
    {
        DriverBuilder.WithClickHouse(in options);
        return this;
    }

    public unsafe IObservabilityEgressBuilder WithClickHouse(
        in ClickHouseDriverOptions options,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    )
    {
        DriverBuilder.WithClickHouse(in options, populateAction);
        return this;
    }

    public IObservabilityEgressBuilder WithoutClickHouse()
    {
        DriverBuilder.WithoutClickHouse();
        return this;
    }

    public IObservabilityEgressBuilder RegisterDriver(
        Func<IServiceProvider, EgressHost, IDisposable?> factory
    )
    {
        ArgumentNullException.ThrowIfNull(factory);
        DiDriverFactories.Add(factory);
        return this;
    }

    public IObservabilityEgressBuilder UseCustomEnvironment(
        Func<IServiceProvider, EgressHostEnvironment> factory
    )
    {
        ArgumentNullException.ThrowIfNull(factory);
        CustomEnvironmentFactory = factory;
        return this;
    }
}
