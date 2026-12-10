using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using Observability.Runtime.Control.Uds;

namespace Observability.Runtime.Control;

/// <summary>
/// Root composition orchestrator for the synchronous control-plane RPC mesh.
/// Coordinates the router data plane, unmanaged command/ACK sinks, and transport driver lifecycles.
/// </summary>
public sealed class ControlBootstrapper : IDisposable
{
    private int _isDisposed;
    private readonly UdsControlDriver? _udsTransport;

    /// <summary>
    /// Gets the logical cluster node identifier for this control instance.
    /// </summary>
    public ushort NodeId => Router.NodeId;

    /// <summary>
    /// Gets the underlying synchronous control router runtime.
    /// </summary>
    public ControlRouter Router { get; }

    /// <summary>
    /// Gets the unmanaged ACK egress sink that the engine adapter uses to emit responses back to drivers.
    /// </summary>
    public UnmanagedAckSink AckSink { get; }

    /// <summary>
    /// Gets the active transport driver registry managing external listeners.
    /// </summary>
    public ControlDriverRegistry Drivers => Router.Drivers;

    /// <summary>
    /// Gets the active configuration options governing this control runtime.
    /// </summary>
    public ControlOptions Options => Router.Options;

    /// <summary>
    /// Gets the active UDS transport instance, or <c>null</c> if UDS was disabled.
    /// </summary>
    public UdsControlDriver? UdsTransport => _udsTransport;

    /// <summary>
    /// Indicates whether the control plane has been activated and transport listeners are open.
    /// </summary>
    public bool IsRunning => Router.IsRunning;

    private ControlBootstrapper(
        ControlRouter router,
        in UnmanagedAckSink ackSink,
        UdsControlDriver? udsTransport
    )
    {
        Router = router;
        AckSink = ackSink;
        _udsTransport = udsTransport;
    }

    /// <summary>
    /// Boots the control plane with explicit command ingress and UDS transport options.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        in ControlOptions options,
        in UdsControlDriverOptions udsOptions
    )
    {
        ArgumentNullException.ThrowIfNull(driverRegistry);
        options.Validate();
        udsOptions.Validate();

        var router = new ControlRouter(driverRegistry, options);

        // Acquire the ACK sink for the engine adapter before opening listener ports
        ackSink = router.AcquireAckSink();

        // Bind the engine adapter's command ingress sink to the router
        router.BindCommandSink(commandSink);

        // Conditionally construct and register UDS transport into the driver registry
        UdsControlDriver? uds = null;
        if (udsOptions.Enabled)
        {
            uds = new UdsControlDriver(router, in udsOptions);
        }

        // Start all registered drivers via registry (including UDS via its registered VTable)
        router.Start();

        return new ControlBootstrapper(router, in ackSink, uds);
    }

    /// <summary>
    /// Boots the control plane with explicit command ingress, options, and default UDS settings.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        in ControlOptions options
    ) => Boot(driverRegistry, commandSink, out ackSink, options, UdsControlDriverOptions.Default);

    /// <summary>
    /// Boots the control plane with explicit command ingress and options, exposing the ACK sink on <see cref="AckSink"/>.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        in ControlOptions options,
        in UdsControlDriverOptions udsOptions
    ) => Boot(driverRegistry, commandSink, out _, options, udsOptions);

    /// <summary>
    /// Boots the control plane with explicit command ingress, router options, and default UDS settings.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        in ControlOptions options
    ) => Boot(driverRegistry, commandSink, out _, options, UdsControlDriverOptions.Default);

    /// <summary>
    /// Boots the control plane for a specific node ID with default baseline options.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        ushort nodeId = ControlOptions.DefaultNodeId
    ) =>
        Boot(
            driverRegistry,
            commandSink,
            out _,
            ControlOptions.Default with
            {
                NodeId = nodeId,
            },
            UdsControlDriverOptions.Default
        );

    /// <summary>
    /// Boots the control plane for a specific node ID, returning the ACK sink via out parameter.
    /// </summary>
    public static ControlBootstrapper Boot(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        ushort nodeId = ControlOptions.DefaultNodeId
    ) =>
        Boot(
            driverRegistry,
            commandSink,
            out ackSink,
            ControlOptions.Default with
            {
                NodeId = nodeId,
            },
            UdsControlDriverOptions.Default
        );

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Shutdown order: disconnect clients and unregister socket drivers before freeing router memory
        _udsTransport?.Dispose();
        Router.Dispose();
    }
}
