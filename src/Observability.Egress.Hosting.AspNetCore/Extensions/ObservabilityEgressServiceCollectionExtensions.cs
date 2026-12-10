using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Egress.Hosting.AspNetCore.Builder;
using Observability.Egress.Hosting.AspNetCore.Lifecycle;
using Observability.Runtime.Egress.Hosting;
using UltraGate.Bridge.Egress;
using UltraGate.Cluster.Hosting.AspNetCore.Builder;
using UltraGate.DataPlane.Cluster.Hosting;

namespace Observability.Egress.Hosting.AspNetCore.Extensions;

public static class ObservabilityEgressServiceCollectionExtensions
{
    public static IServiceCollection AddObservabilityEgress(
        this IServiceCollection services,
        Action<IObservabilityEgressBuilder>? configure = null
    )
    {
        var defaultEgressOptions = EgressHostOptions.Default;
        var defaultTransportOptions = UltraGateEgressOptions.Default;

        var builder = new ObservabilityEgressBuilder(
            services,
            defaultEgressOptions,
            defaultTransportOptions
        );
        configure?.Invoke(builder);

        // Register root EgressHostEnvironment singleton (owns unmanaged lifecycles)
        services.AddSingleton(sp =>
        {
            if (builder.CustomEnvironmentFactory != null)
            {
                return builder.CustomEnvironmentFactory(sp);
            }

            var clusterHost = sp.GetRequiredService<ClusterHost>();

            var env = EgressHostEnvironment.Create(
                host: clusterHost,
                driverBuilder: builder.DriverBuilder,
                egressOptions: builder.EgressOptions,
                transportOptions: builder.TransportOptions,
                portIndex: builder.PortIndex,
                backpressurePolicy: builder.BackpressurePolicy
            );

            // Apply DI-aware custom drivers
            foreach (var diFactory in builder.DiDriverFactories)
            {
                var lifetime = diFactory(sp, env.Host);
                if (lifetime != null)
                {
                    env.LifetimeTracker.Track(lifetime);
                }
            }

            return env;
        });

        // Register subcomponents as singletons forwarded from EgressHostEnvironment
        services.AddSingleton(sp => sp.GetRequiredService<EgressHostEnvironment>().Host);
        services.AddSingleton(sp => sp.GetRequiredService<EgressHostEnvironment>().Bridge);
        services.AddSingleton(sp => sp.GetRequiredService<EgressHostEnvironment>().Host.Registry);
        services.AddSingleton(sp => sp.GetRequiredService<EgressHostEnvironment>().LifetimeTracker);

        if (builder.DriverBuilder.EnableClickHouse)
        {
            services.AddSingleton(sp =>
            {
                var driver = sp.GetRequiredService<EgressHostEnvironment>().ClickHouseDriver;
                return driver ?? throw new InvalidOperationException("ClickHouseStoreDriver was not enabled or materialized.");
            });
        }

        // Register HostedService for clean startup and shutdown
        services.AddHostedService(sp =>
        {
            var env = sp.GetRequiredService<EgressHostEnvironment>();
            var logger = sp.GetService<ILogger<ObservabilityEgressHostedService>>();
            return new ObservabilityEgressHostedService(env, logger);
        });

        return services;
    }

    /// <summary>
    /// Configures Observability Egress integration directly from the UltraGate cluster builder.
    /// </summary>
    public static IUltraGateBuilder AddObservabilityEgress(
        this IUltraGateBuilder builder,
        Action<IObservabilityEgressBuilder>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddObservabilityEgress(configure);
        return builder;
    }
}
