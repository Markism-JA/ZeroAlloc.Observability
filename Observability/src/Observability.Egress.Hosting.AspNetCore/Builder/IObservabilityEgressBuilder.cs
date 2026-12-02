using Microsoft.Extensions.DependencyInjection;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Runtime.Egress.Hosting;
using UltraGate.Bridge.Egress;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Egress.Hosting.AspNetCore.Builder;

public interface IObservabilityEgressBuilder
{
    public IServiceCollection Services { get; }
    public EgressHostOptions EgressOptions { get; }
    public UltraGateEgressOptions TransportOptions { get; }
    public int PortIndex { get; }
    public IngressBackpressurePolicy BackpressurePolicy { get; }
    public EgressDriverBuilder DriverBuilder { get; }

    public IObservabilityEgressBuilder ConfigureEgress(Func<EgressHostOptions, EgressHostOptions> configure);
    public IObservabilityEgressBuilder ConfigureTransport(
        Func<UltraGateEgressOptions, UltraGateEgressOptions> configure
    );
    public IObservabilityEgressBuilder WithPortIndex(int portIndex);
    public IObservabilityEgressBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy);

    /// <summary>
    /// Configures egress storage drivers (ClickHouse, custom sinks).
    /// </summary>
    public IObservabilityEgressBuilder ConfigureDrivers(Action<EgressDriverBuilder> configure);

    /// <summary>
    /// Configures the built-in ClickHouse storage driver using record struct 'with' syntax.
    /// </summary>
    public IObservabilityEgressBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure
    );

    /// <summary>
    /// Configures the built-in ClickHouse storage driver with a generated metric schema population action.
    /// </summary>
    public unsafe IObservabilityEgressBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    );

    /// <summary>
    /// Configures the built-in ClickHouse storage driver with explicit options.
    /// </summary>
    public IObservabilityEgressBuilder WithClickHouse(in ClickHouseDriverOptions options);

    /// <summary>
    /// Configures the built-in ClickHouse storage driver with explicit options and schema population action.
    /// </summary>
    public unsafe IObservabilityEgressBuilder WithClickHouse(
        in ClickHouseDriverOptions options,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    );

    /// <summary>
    /// Disables the built-in ClickHouse storage driver.
    /// </summary>
    public IObservabilityEgressBuilder WithoutClickHouse();

    /// <summary>
    /// Registers a custom egress driver with DI container access.
    /// </summary>
    public IObservabilityEgressBuilder RegisterDriver(
        Func<IServiceProvider, EgressHost, IDisposable?> factory
    );

    public IObservabilityEgressBuilder UseCustomEnvironment(
        Func<IServiceProvider, EgressHostEnvironment> factory
    );
}
