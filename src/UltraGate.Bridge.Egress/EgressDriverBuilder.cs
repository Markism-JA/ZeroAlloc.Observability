using Observability.Drivers.Egress.ClickHouse;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Hosting;

namespace UltraGate.Bridge.Egress;

/// <summary>
/// Delegate contract for registering a custom egress storage driver into the registry.
/// </summary>
public delegate uint CustomEgressDriverFactory(
    EgressHost host,
    EgressDriverRegistry registry,
    out IDisposable? lifetimeHolder
);

/// <summary>
/// Configures built-in and custom egress storage drivers registered on <see cref="EgressHostEnvironment"/>.
/// Follows the builder pattern established by UltraGate's TieredTransportBuilder.
/// </summary>
public sealed class EgressDriverBuilder
{
    public bool EnableClickHouse { get; set; } = true;
    public ClickHouseDriverOptions ClickHouseOptions { get; set; } = ClickHouseDriverOptions.Default;
    public unsafe delegate* <ClickHouseMetricDescriptor*, bool, bool, void> ClickHousePopulateAction { get; set; }

    private readonly List<CustomEgressDriverFactory> _customDrivers = new();

    public EgressDriverBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnableClickHouse = true;
        ClickHouseOptions = configure(ClickHouseOptions);
        return this;
    }

    public unsafe EgressDriverBuilder WithClickHouse(
        Func<ClickHouseDriverOptions, ClickHouseDriverOptions> configure,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnableClickHouse = true;
        ClickHouseOptions = configure(ClickHouseOptions);
        ClickHousePopulateAction = populateAction;
        return this;
    }

    public EgressDriverBuilder WithClickHouse(in ClickHouseDriverOptions options)
    {
        EnableClickHouse = true;
        ClickHouseOptions = options;
        return this;
    }

    public unsafe EgressDriverBuilder WithClickHouse(
        in ClickHouseDriverOptions options,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    )
    {
        EnableClickHouse = true;
        ClickHouseOptions = options;
        ClickHousePopulateAction = populateAction;
        return this;
    }

    public EgressDriverBuilder WithoutClickHouse()
    {
        EnableClickHouse = false;
        return this;
    }

    public EgressDriverBuilder RegisterCustomDriver(CustomEgressDriverFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _customDrivers.Add(factory);
        return this;
    }

    public unsafe ClickHouseStoreDriver? ApplyDrivers(
        EgressHost host,
        EgressDriverRegistry registry,
        EgressDriverLifetimeTracker tracker
    )
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(tracker);

        ClickHouseStoreDriver? clickHouseDriver = null;

        if (EnableClickHouse)
        {
            var effectiveOpts = ClickHouseOptions.NodeId == 0 && host.NodeId != 0
                ? ClickHouseOptions with { NodeId = host.NodeId }
                : ClickHouseOptions;

            clickHouseDriver = new ClickHouseStoreDriver(
                effectiveOpts,
                ClickHousePopulateAction
            );
            clickHouseDriver.Register(registry);
            tracker.Track(clickHouseDriver);
        }

        foreach (var factory in _customDrivers)
        {
            factory(host, registry, out var lifetimeHolder);
            if (lifetimeHolder != null)
            {
                tracker.Track(lifetimeHolder);
            }
        }

        return clickHouseDriver;
    }
}
