using System.Diagnostics;

namespace Observability.Cli.Commands.Top;

public sealed class SenderLivenessInfo(SenderKey key, long nowTicks, long timestampNs)
{
    public SenderKey Key { get; init; } = key;
    public long LastSeenLocalTicks { get; set; } = nowTicks;
    public long LastSeenTimestampNs { get; set; } = timestampNs;
    public double FrequencyHz { get; set; }
    public SenderHealthState State { get; set; } = SenderHealthState.Active;

    private long _windowStartTicks = nowTicks;
    private int _windowSamples = 1;

    public void RecordPulse(long nowTicks, long timestampNs)
    {
        LastSeenLocalTicks = nowTicks;
        LastSeenTimestampNs = timestampNs;
        _windowSamples++;

        long elapsedTicks = nowTicks - _windowStartTicks;
        if (elapsedTicks >= Stopwatch.Frequency)
        {
            FrequencyHz = (_windowSamples * (double)Stopwatch.Frequency) / elapsedTicks;
            _windowStartTicks = nowTicks;
            _windowSamples = 0;
        }
    }

    public void UpdateState(long nowTicks)
    {
        if (State == SenderHealthState.Disconnected)
            return;

        double elapsedSec = (double)(nowTicks - LastSeenLocalTicks) / Stopwatch.Frequency;

        if (elapsedSec >= 5.0)
        {
            State = SenderHealthState.Dead;
            FrequencyHz = 0.0;
        }
        else if (elapsedSec >= 1.0)
        {
            State = SenderHealthState.Stale;
        }
        else
        {
            State = SenderHealthState.Active;
        }
    }
}
