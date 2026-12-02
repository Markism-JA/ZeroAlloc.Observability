using System.Runtime.InteropServices;

namespace Observability.Runtime.Egress.Engine;

/// <summary>
/// Value representation of an unmanaged or pinned wire-frame slice queued into Egress.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 24)]
public readonly unsafe struct EgressWireBatch(
    byte* ptr,
    int length,
    ulong routeMask = ulong.MaxValue
)
{
    public readonly byte* Ptr = ptr;
    public readonly int Length = length;
    public readonly ulong RouteMask = routeMask;
}
