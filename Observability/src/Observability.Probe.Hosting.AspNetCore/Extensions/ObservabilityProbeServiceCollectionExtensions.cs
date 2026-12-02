using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Observability.Probe.Hosting.AspNetCore.Builder;
using Observability.Probe.Hosting.AspNetCore.Lifecycle;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Probe;
using UltraGate.Cluster.Hosting;
using UltraGate.Cluster.Hosting.AspNetCore.Builder;
using UltraGate.DataPlane.Cluster.Hosting;

namespace Observability.Probe.Hosting.AspNetCore.Extensions;

public static class ObservabilityProbeServiceCollectionExtensions
{
    public static IServiceCollection AddObservabilityProbe(
        this IServiceCollection services,
        Action<IObservabilityProbeBuilder>? configure = null
    )
    {
        var defaultProbeOptions = ProbeHostOptions.Default;
        var defaultTransportOptions = UltraGateProbeOptions.Default;

        var builder = new ObservabilityProbeBuilder(
            services,
            defaultProbeOptions,
            defaultTransportOptions
        );
        configure?.Invoke(builder);

        // 1. Lazy registration: Materialization runs when ProbeHostEnvironment is first resolved
        services.AddSingleton(sp =>
        {
            if (builder.CustomEnvironmentFactory != null)
            {
                return builder.CustomEnvironmentFactory(sp);
            }

            return ProbeHostEnvironment.CreateStandalone(
                probeOptions: builder.ProbeOptions,
                transportOptions: builder.TransportOptions,
                configureHighways: highways =>
                {
                    foreach (var decl in builder.HighwayRegistry.Declarations)
                    {
                        highways.DefineHighway(decl.Name, decl.HighwayId, decl.Description);
                    }
                }
            );
        });

        // 2. Child singletons forward from the materialized ProbeHostEnvironment
        services.AddSingleton(sp => sp.GetRequiredService<ProbeHostEnvironment>().Host);
        services.AddSingleton(sp => sp.GetRequiredService<ProbeHostEnvironment>().Bridge);
        services.AddSingleton(sp => sp.GetRequiredService<ProbeHostEnvironment>().Highways);
        services.AddSingleton<OutOfBandProbeContext>(sp =>
            sp.GetRequiredService<ProbeHostEnvironment>().Host.OutOfBand
        );
        services.AddSingleton<LeasedMetricSlotRegistry>(sp =>
            sp.GetRequiredService<ProbeHostEnvironment>().Host.MetricRegistry
        );

        // 3. Register Keyed Singletons using builder's HighwayRegistry declarations
        foreach (var decl in builder.HighwayRegistry.Declarations)
        {
            string highwayName = decl.Name;
            services.AddKeyedSingleton<HighwayProbeContext>(
                highwayName,
                (sp, _) =>
                    sp.GetRequiredService<ProbeHostEnvironment>().Highways.GetHighway(highwayName)
            );

            if (decl.HighwayId.HasValue)
            {
                byte highwayId = decl.HighwayId.Value;
                services.AddKeyedSingleton<HighwayProbeContext>(
                    highwayId,
                    (sp, _) =>
                        sp.GetRequiredService<ProbeHostEnvironment>().Highways.GetHighway(highwayId)
                );
            }
        }

        // 4. Hosted service handles late-binding and daemon startup
        services.AddHostedService(sp =>
        {
            var env = sp.GetRequiredService<ProbeHostEnvironment>();
            var clusterEnv = sp.GetService<ClusterHostEnvironment>();
            var clusterHost = sp.GetService<ClusterHost>();
            var logger = sp.GetService<ILogger<ObservabilityProbeHostedService>>();

            return new ObservabilityProbeHostedService(
                env,
                clusterEnv,
                clusterHost,
                builder.BackpressurePolicy,
                logger
            );
        });

        return services;
    }

    /// <summary>
    /// Configures Observability Probe integration directly from the UltraGate cluster builder.
    /// Injects live telemetry into ClusterHostOptions during the Assembly Phase.
    /// </summary>
    public static IUltraGateBuilder AddObservabilityProbe(
        this IUltraGateBuilder builder,
        Action<IObservabilityProbeBuilder>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddObservabilityProbe(configure);

        // Wire telemetry options by resolving from the container provider when building host options
        builder.RegisterPostStartHook(
            (_, _) => {
                // Optional runtime verification or telemetry hook
            }
        );

        builder.ConfigureHost(opts =>
        {
            // Enable telemetry toggles by default; actual contexts bind via HostedService / PostStart
            return opts with
            {
                Telemetry = opts.Telemetry with
                {
                    EnableAggregatorMetrics = true,
                    EnableWorkerMetrics = true,
                    EnableTransportRegistryMetrics = true,
                },
            };
        });

        return builder;
    }
}
