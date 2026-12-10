using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;

namespace Observability.Reader.Filtering;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct DriverMetricFilterDescriptor
{
    public ushort TargetNodeId; // 0xFFFF = Wildcard
    public ushort TargetDriverId; // 0xFFFF = Wildcard
    public ushort TargetDriverTypeId; // 0 = Wildcard
    public bool OnlyWithTraffic; // Require ItemsProcessed > 0 or BatchesProcessed > 0
    public bool InvertMatch;

    public delegate* <EgressDriverMetrics*, void*, bool> CustomPredicate;
    public void* CustomPredicateContext;

    public static DriverMetricFilterDescriptor CreateDefault() =>
        new()
        {
            TargetNodeId = 0xFFFF,
            TargetDriverId = 0xFFFF,
            TargetDriverTypeId = 0,
            OnlyWithTraffic = false,
            InvertMatch = false,
            CustomPredicate = null,
            CustomPredicateContext = null,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches(in EgressDriverMetrics snapshot, ushort nodeId, ushort driverId)
    {
        bool result = MatchesCore(in snapshot, nodeId, driverId);
        return InvertMatch ? !result : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool MatchesCore(in EgressDriverMetrics m, ushort nodeId, ushort driverId)
    {
        if (TargetNodeId != 0xFFFF && TargetNodeId != nodeId)
            return false;

        if (TargetDriverId != 0xFFFF && TargetDriverId != driverId)
            return false;

        if (TargetDriverTypeId != 0 && m.DriverTypeId != TargetDriverTypeId)
            return false;

        if (OnlyWithTraffic && m is { ItemsProcessed: 0, BatchesProcessed: 0 })
            return false;

        if (CustomPredicate != null)
        {
            fixed (EgressDriverMetrics* p = &m)
            {
                if (!CustomPredicate(p, CustomPredicateContext))
                    return false;
            }
        }

        return true;
    }
}
