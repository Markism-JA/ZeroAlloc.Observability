using Microsoft.Extensions.DependencyInjection;
using Observability.Core.Control;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.Bridge.Control;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Control.Hosting.AspNetCore.Builder;

public interface IObservabilityControlBuilder
{
    public IServiceCollection Services { get; }
    public ControlOptions ControlOptions { get; }
    public UltraGateControlOptions TransportOptions { get; }
    public IngressBackpressurePolicy BackpressurePolicy { get; }
    public bool IsHostEnabled { get; }
    public bool IsClientEnabled { get; }
    public ushort DefaultTargetNodeId { get; }

    /// <summary>
    /// Configures the domain options for the server-side <see cref="ControlRouter"/>.
    /// </summary>
    public IObservabilityControlBuilder ConfigureControl(Func<ControlOptions, ControlOptions> configure);

    /// <summary>
    /// Configures the UltraGate transport options for the control bridge and channel.
    /// </summary>
    public IObservabilityControlBuilder ConfigureTransport(
        Func<UltraGateControlOptions, UltraGateControlOptions> configure
    );

    /// <summary>
    /// Binds an unmanaged command sink for receiving inbound control commands.
    /// </summary>
    public IObservabilityControlBuilder WithCommandSink(in UnmanagedCommandSink commandSink);

    /// <summary>
    /// Binds an unmanaged command sink factory resolved from the service provider.
    /// </summary>
    public IObservabilityControlBuilder WithCommandSink(
        Func<IServiceProvider, UnmanagedCommandSink> factory
    );

    /// <summary>
    /// Binds an ergonomic managed delegate for handling incoming control commands.
    /// </summary>
    public IObservabilityControlBuilder WithCommandHandler(
        Action<DiagnosticGateCommandWireFrame, ushort> handler
    );

    /// <summary>
    /// Sets the ingress backpressure policy for incoming diagnostic gate command packets.
    /// </summary>
    public IObservabilityControlBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy);

    /// <summary>
    /// Enables server-side control host reception on this node.
    /// Defaults to <c>true</c>.
    /// </summary>
    public IObservabilityControlBuilder EnableHost(bool enable = true);

    /// <summary>
    /// Enables client-side actuation channel and registers <see cref="Observability.Control.Client.Abstractions.IDiagnosticControlClient"/>.
    /// Defaults to <c>true</c>.
    /// </summary>
    public IObservabilityControlBuilder EnableClient(bool enable = true, ushort defaultTargetNodeId = 0);

    /// <summary>
    /// Overrides default ClusterHost resolution with a custom ControlHostEnvironment factory.
    /// </summary>
    public IObservabilityControlBuilder UseCustomEnvironment(
        Func<IServiceProvider, ControlHostEnvironment> factory
    );
}
