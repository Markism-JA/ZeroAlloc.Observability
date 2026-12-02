using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Observability.Control.Client;
using Observability.Control.Client.Abstractions;
using Observability.Control.Hosting.AspNetCore.Builder;
using Observability.Control.Hosting.AspNetCore.Lifecycle;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.Bridge.Control;
using UltraGate.Cluster.Hosting.AspNetCore.Builder;
using UltraGate.DataPlane.Cluster.Hosting;

namespace Observability.Control.Hosting.AspNetCore.Extensions;

public static class ObservabilityControlServiceCollectionExtensions
{
    public static IUltraGateBuilder AddObservabilityControl(
        this IUltraGateBuilder clusterBuilder,
        Action<IObservabilityControlBuilder>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(clusterBuilder);

        var builder = new ObservabilityControlBuilder(
            clusterBuilder.Services,
            ControlOptions.Default,
            UltraGateControlOptions.Default
        );
        configure?.Invoke(builder);

        // Singletons (Constructed without ClusterHost -> zero circular dependency)
        if (builder.IsHostEnabled)
        {
            clusterBuilder.Services.AddSingleton(new ControlDriverRegistry());

            clusterBuilder.Services.AddSingleton(sp =>
            {
                if (builder.CustomEnvironmentFactory != null)
                {
                    return builder.CustomEnvironmentFactory(sp);
                }

                var driverRegistry = sp.GetRequiredService<ControlDriverRegistry>();
                UnmanagedCommandSink cmdSink =
                    builder.CommandSinkFactory?.Invoke(sp) ?? UnmanagedCommandSink.Null;

                return new ControlHostEnvironment(
                    driverRegistry: driverRegistry,
                    commandSink: in cmdSink,
                    egressContext: default,
                    controlOptions: builder.ControlOptions,
                    transportOptions: builder.TransportOptions
                );
            });

            clusterBuilder.Services.AddSingleton(sp =>
                sp.GetRequiredService<ControlHostEnvironment>().Router
            );
            clusterBuilder.Services.AddSingleton(sp =>
                sp.GetRequiredService<ControlHostEnvironment>().Bridge
            );
        }

        if (builder.IsClientEnabled)
        {
            clusterBuilder.Services.AddSingleton(sp => new UltraGateControlChannel(
                egressContext: default,
                targetNodeId: builder.DefaultTargetNodeId,
                options: builder.TransportOptions
            ));

            clusterBuilder.Services.AddSingleton<IDiagnosticControlClient>(sp =>
            {
                var channel = sp.GetRequiredService<UltraGateControlChannel>();
                return new DiagnosticControlClient(channel);
            });
        }

        // Assembly Phase Route Registration (Zero DI re-entry)
        clusterBuilder.ConfigureRoutes(
            (protocolBuilder, _, sp) =>
            {
                if (builder.IsHostEnabled)
                {
                    var hostEnv = sp.GetRequiredService<ControlHostEnvironment>();
                    hostEnv.BindIngress(protocolBuilder);
                }

                if (builder.IsClientEnabled)
                {
                    var clientChannel = sp.GetRequiredService<UltraGateControlChannel>();
                    clientChannel.BindIngress(protocolBuilder);
                }
            }
        );

        // Hosted Service (Injects ClusterHost to perform Phase 2 Late-Binding)
        clusterBuilder.Services.AddHostedService(sp =>
        {
            var hostEnv = builder.IsHostEnabled ? sp.GetService<ControlHostEnvironment>() : null;
            var clientChannel = builder.IsClientEnabled
                ? sp.GetService<UltraGateControlChannel>()
                : null;
            var clusterHost = sp.GetService<ClusterHost>();
            var logger = sp.GetService<ILogger<ObservabilityControlHostedService>>();
            return new ObservabilityControlHostedService(
                hostEnv,
                clientChannel,
                clusterHost,
                builder.ManagedHandlerLifetime,
                logger
            );
        });

        return clusterBuilder;
    }
}
