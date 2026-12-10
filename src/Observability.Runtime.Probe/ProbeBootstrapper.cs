using Observability.Runtime.Probe.Hosting;

namespace Observability.Runtime.Probe;

/// <summary>
/// Root lifecycle orchestrator for the telemetry service.
/// </summary>
public sealed class ProbeBootstrapper : IDisposable
{
    private readonly ProbeHost _host;
    private readonly ProbeNodeContext _context;
    private int _isDisposed;

    public ushort NodeId => _host.NodeId;
    public ProbeNodeContext Context => _context;

    private ProbeBootstrapper(ProbeHost host)
    {
        _host = host;
        _context = new ProbeNodeContext(host);
    }

    /// <summary>
    /// Boots an active telemetry probe node with configured SPSC highway lanes,
    /// dynamic metric slabs, and background aggregator daemon.
    /// </summary>
    public static ProbeBootstrapper Boot(in ProbeSinks sinks, ProbeHostOptions options = default)
    {
        var host = new ProbeHost(in sinks, options);

        host.Start();

        return new ProbeBootstrapper(host);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Clean tear down: sets gate to Off -> stops/joins daemon -> frees unmanaged memory
        _host.Dispose();
    }
}
