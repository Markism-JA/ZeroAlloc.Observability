namespace UltraGate.Bridge.Egress;

/// <summary>
/// Tracks egress storage driver instances and custom sinks provisioned during assembly,
/// guaranteeing clean teardown in reverse registration (LIFO) order when <see cref="EgressHostEnvironment"/> is disposed.
/// </summary>
public sealed class EgressDriverLifetimeTracker : IDisposable
{
    private readonly Stack<IDisposable> _disposables = new();
    private int _isDisposed;

    /// <summary>
    /// Tracks an IDisposable resource to be torn down during container disposal.
    /// </summary>
    public void Track(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);

        if (Volatile.Read(ref _isDisposed) != 0)
        {
            disposable.Dispose();
            return;
        }

        lock (_disposables)
        {
            _disposables.Push(disposable);
        }
    }

    /// <summary>
    /// Tears down all tracked egress driver allocations in reverse dependency order.
    /// Fully idempotent.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        lock (_disposables)
        {
            while (_disposables.TryPop(out IDisposable? disposable))
            {
                try
                {
                    disposable.Dispose();
                }
                catch
                {
                    // Suppress teardown exceptions to allow remaining drivers to dispose
                }
            }
        }
    }
}
