using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Observability.Core.Control;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.Bridge.Control;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Control.Hosting.AspNetCore.Builder;

internal sealed class ObservabilityControlBuilder(
    IServiceCollection services,
    ControlOptions defaultControlOptions,
    UltraGateControlOptions defaultTransportOptions
) : IObservabilityControlBuilder
{
    public IServiceCollection Services { get; } = services;
    public ControlOptions ControlOptions { get; private set; } = defaultControlOptions;
    public UltraGateControlOptions TransportOptions { get; private set; } = defaultTransportOptions;
    public IngressBackpressurePolicy BackpressurePolicy { get; private set; } =
        IngressBackpressurePolicy.DropSilently;
    public bool IsHostEnabled { get; private set; } = true;
    public bool IsClientEnabled { get; private set; } = true;
    public ushort DefaultTargetNodeId { get; private set; }

    public Func<IServiceProvider, UnmanagedCommandSink>? CommandSinkFactory { get; private set; }
    public Func<IServiceProvider, ControlHostEnvironment>? CustomEnvironmentFactory
    {
        get;
        private set;
    }
    public IDisposable? ManagedHandlerLifetime { get; private set; }

    public IObservabilityControlBuilder ConfigureControl(
        Func<ControlOptions, ControlOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        ControlOptions = configure(ControlOptions);
        return this;
    }

    public IObservabilityControlBuilder ConfigureTransport(
        Func<UltraGateControlOptions, UltraGateControlOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        TransportOptions = configure(TransportOptions);
        return this;
    }

    public IObservabilityControlBuilder WithCommandSink(in UnmanagedCommandSink commandSink)
    {
        var captured = commandSink;
        CommandSinkFactory = _ => captured;
        return this;
    }

    public IObservabilityControlBuilder WithCommandSink(
        Func<IServiceProvider, UnmanagedCommandSink> factory
    )
    {
        ArgumentNullException.ThrowIfNull(factory);
        CommandSinkFactory = factory;
        return this;
    }

    public IObservabilityControlBuilder WithCommandHandler(
        Action<DiagnosticGateCommandWireFrame, ushort> handler
    )
    {
        ArgumentNullException.ThrowIfNull(handler);
        var adapter = new ManagedCommandHandlerAdapter(handler);
        ManagedHandlerLifetime = adapter;
        CommandSinkFactory = _ => adapter.CreateSink();
        return this;
    }

    public IObservabilityControlBuilder WithBackpressurePolicy(IngressBackpressurePolicy policy)
    {
        BackpressurePolicy = policy;
        return this;
    }

    public IObservabilityControlBuilder EnableHost(bool enable = true)
    {
        IsHostEnabled = enable;
        return this;
    }

    public IObservabilityControlBuilder EnableClient(
        bool enable = true,
        ushort defaultTargetNodeId = 0
    )
    {
        IsClientEnabled = enable;
        DefaultTargetNodeId = defaultTargetNodeId;
        return this;
    }

    public IObservabilityControlBuilder UseCustomEnvironment(
        Func<IServiceProvider, ControlHostEnvironment> factory
    )
    {
        ArgumentNullException.ThrowIfNull(factory);
        CustomEnvironmentFactory = factory;
        return this;
    }

    private sealed unsafe class ManagedCommandHandlerAdapter : IDisposable
    {
        private readonly Action<DiagnosticGateCommandWireFrame, ushort> _handler;
        private GCHandle _gcHandle;
        private int _isDisposed;

        public ManagedCommandHandlerAdapter(Action<DiagnosticGateCommandWireFrame, ushort> handler)
        {
            _handler = handler;
            _gcHandle = GCHandle.Alloc(this);
        }

        public UnmanagedCommandSink CreateSink()
        {
            return new UnmanagedCommandSink(
                context: (void*)GCHandle.ToIntPtr(_gcHandle),
                tryEnqueue: &NativeTryEnqueue
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int NativeTryEnqueue(
            void* context,
            ushort returnRouteToken,
            DiagnosticGateCommandWireFrame* pCmd
        )
        {
            if (context == null || pCmd == null)
                return 0;

            var handle = GCHandle.FromIntPtr((IntPtr)context);
            if (!handle.IsAllocated)
                return 0;

            var adapter = (ManagedCommandHandlerAdapter)handle.Target!;
            if (Volatile.Read(ref adapter._isDisposed) != 0)
                return 0;

            adapter._handler(*pCmd, returnRouteToken);
            return 1;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
                return;

            if (_gcHandle.IsAllocated)
            {
                _gcHandle.Free();
            }
        }
    }
}
