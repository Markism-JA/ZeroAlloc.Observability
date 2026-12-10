using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.Spsc;
using Observability.Core;
using Observability.Core.Events;
using Platform.Time;

namespace Observability.Probe.Primitives.Events.Highway;

/// <summary>
/// Pure unmanaged, 24-byte blittable single-producer highway probe context.
/// Safe for unmanaged ECS components, native thread frames, and C-ABI callbacks.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct NativeHighwayProbeContext(
    DiagnosticGate* gate,
    ushort nodeId,
    byte highwayId,
    NativeSpscRing<EventEnvelope>* ring
)
{
    public readonly DiagnosticGate* Gate = gate;
    public readonly NativeSpscRing<EventEnvelope>* Ring = ring;
    public readonly ushort NodeId = nodeId;
    public readonly byte HighwayId = highwayId;
    private readonly byte _padding0 = 0;
    private readonly uint _padding1 = 0;

    public bool IsBound
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Gate != null && Ring != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public EventWriteScope OpenEvent(DiagnosticLevel level)
    {
        if (Gate != null && Ring != null && Gate->IsEnabled(level, HighwayId))
        {
            if (Ring->TryGetWritePointer(out EventEnvelope* slot))
            {
                slot->TimestampNs = PlatformClock.NowNs(&Gate->Clock);
                slot->NodeId = NodeId;
                slot->HighwayId = HighwayId;
                slot->Level = (byte)level;

                return new EventWriteScope(Ring, slot);
            }
        }

        return default;
    }
}
