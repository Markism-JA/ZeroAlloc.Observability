using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;

namespace Observability.Reader.Filtering;

/// <summary>
/// Blittable hardware filter for daemon lifecycle events, circuit breakers, and driver faults (DEVT).
/// Aligns directly with the binary layout and field definitions of <see cref="DaemonDiagnosticEvent"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct DaemonEventFilterDescriptor
{
    public ushort TargetNodeId; // 0xFFFF = Wildcard (any node)
    public ushort TargetDriverId; // 0xFFFF = Wildcard (any driver)
    public DaemonEventKind TargetKind; // 0 = Wildcard (any event kind)
    public bool OnlyErrors; // Require LastErrorCode != 0 or ConsecutiveFailures > 0

    public long MinTimestampTicks; // Stopwatch ticks lower cutoff (0 = unbounded)
    public long MaxTimestampTicks; // Stopwatch ticks upper cutoff (0 = unbounded)

    public ulong MinEpoch; // Minimum sweeper epoch (0 = unbounded)
    public uint MinConsecutiveFailures; // Minimum failure streak threshold (0 = disable)

    public bool InvertMatch;

    public delegate* <DaemonDiagnosticEvent*, void*, bool> CustomPredicate;
    public void* CustomPredicateContext;

    public static DaemonEventFilterDescriptor CreateDefault() =>
        new()
        {
            TargetNodeId = 0xFFFF,
            TargetDriverId = 0xFFFF,
            TargetKind = 0,
            OnlyErrors = false,
            MinTimestampTicks = 0,
            MaxTimestampTicks = 0,
            MinEpoch = 0,
            MinConsecutiveFailures = 0,
            InvertMatch = false,
            CustomPredicate = null,
            CustomPredicateContext = null,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches(in DaemonDiagnosticEvent evt, ushort currentNodeId)
    {
        bool result = MatchesCore(in evt, currentNodeId);
        return InvertMatch ? !result : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool MatchesCore(in DaemonDiagnosticEvent evt, ushort currentNodeId)
    {
        // Node routing
        if (TargetNodeId != 0xFFFF && TargetNodeId != currentNodeId)
            return false;

        // Event Kind
        if (TargetKind != 0 && evt.Kind != TargetKind)
            return false;

        // Driver routing (DriverId is ushort in DaemonDiagnosticEvent)
        if (TargetDriverId != 0xFFFF && evt.DriverId != TargetDriverId)
            return false;

        // Error gating
        if (OnlyErrors && evt.LastErrorCode == 0 && evt.ConsecutiveFailures == 0)
            return false;

        // Consecutive failure count threshold
        if (MinConsecutiveFailures > 0 && evt.ConsecutiveFailures < MinConsecutiveFailures)
            return false;

        // Sweeper epoch boundary
        if (MinEpoch != 0 && evt.CurrentEpoch < MinEpoch)
            return false;

        // Temporal boundary (Stopwatch ticks)
        if (MinTimestampTicks != 0 && evt.TimestampTicks < MinTimestampTicks)
            return false;
        if (MaxTimestampTicks != 0 && evt.TimestampTicks > MaxTimestampTicks)
            return false;

        // Custom unmanaged function pointer
        if (CustomPredicate != null)
        {
            fixed (DaemonDiagnosticEvent* pEvt = &evt)
            {
                if (!CustomPredicate(pEvt, CustomPredicateContext))
                    return false;
            }
        }

        return true;
    }
}
