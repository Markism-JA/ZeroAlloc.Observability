using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Platform.Time;

namespace Observability.Runtime.Egress.Engine;

public sealed unsafe class DaemonDiagnosticLog(
    byte* partitionBase,
    int capacity,
    PlatformClockBlock* clock = null
)
{
    private readonly long* _cursorPtr = (long*)partitionBase;
    private readonly DaemonDiagnosticEvent* _slots = (DaemonDiagnosticEvent*)(partitionBase + 64);
    private readonly int _mask = capacity - 1;

    /// <summary>
    /// Routine logging without tag string (writes 0 to MessageTag[0]).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(
        DaemonEventKind kind,
        ushort driverId = 0,
        uint failures = 0,
        int errorCode = 0,
        uint contextData = 0,
        ulong epoch = 0
    )
    {
        long index = Interlocked.Increment(ref *_cursorPtr) - 1;
        DaemonDiagnosticEvent* slot = _slots + (index & _mask);

        // Absolute UTC nanoseconds for external SRE / TUI / journal correlation
        slot->TimestampTicks = PlatformClock.NowNs(clock);
        slot->CurrentEpoch = epoch;
        slot->Kind = kind;
        slot->DriverId = driverId;
        slot->ConsecutiveFailures = failures;
        slot->LastErrorCode = errorCode;
        slot->ContextData = contextData;
        slot->MessageTag[0] = 0;
    }

    /// <summary>
    /// Rich diagnostic logging with zero-alloc static UTF-8 literal tag.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(
        DaemonEventKind kind,
        ReadOnlySpan<byte> tagUtf8,
        ushort driverId = 0,
        uint failures = 0,
        int errorCode = 0,
        uint contextData = 0,
        ulong epoch = 0
    )
    {
        long index = Interlocked.Increment(ref *_cursorPtr) - 1;
        DaemonDiagnosticEvent* slot = _slots + (index & _mask);

        slot->TimestampTicks = PlatformClock.NowNs(clock);
        slot->CurrentEpoch = epoch;
        slot->Kind = kind;
        slot->DriverId = driverId;
        slot->ConsecutiveFailures = failures;
        slot->LastErrorCode = errorCode;
        slot->ContextData = contextData;
        slot->SetTag(tagUtf8);
    }
}
