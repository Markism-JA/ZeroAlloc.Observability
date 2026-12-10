using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.BoundedMpsc;
using Observability.Core;
using Observability.Core.Events;
using Platform.Time;

namespace Observability.Probe.Primitives.Events.OutOfBand;

/// <summary>
/// Pure unmanaged, 24-byte blittable multi-producer probe context.
/// Safe for unmanaged ECS components, native thread frames, and C-ABI callbacks.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct NativeOutOfBandProbeContext(
    DiagnosticGate* gate,
    ushort nodeId,
    NativeBoundedMpscRing<EventEnvelope>* ring
)
{
    public readonly DiagnosticGate* Gate = gate;
    public readonly NativeBoundedMpscRing<EventEnvelope>* Ring = ring;
    public readonly ushort NodeId = nodeId;
    private readonly ushort _reserved = 0;
    private readonly uint _padding = 0;

    public bool IsBound
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Gate != null && Ring != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEmit(DiagnosticLevel level, uint templateId, ulong arg0 = 0, ulong arg1 = 0)
    {
        if (
            Gate == null
            || Ring == null
            || !Gate->IsEnabled(level, DiagnosticGate.OutOfBandHighway)
        )
            return false;

        return TryEmit(level, templateId, PlatformClock.NowNs(&Gate->Clock), arg0, arg1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEmit(
        DiagnosticLevel level,
        uint templateId,
        long timestampNs,
        ulong arg0 = 0,
        ulong arg1 = 0
    )
    {
        if (
            Gate == null
            || Ring == null
            || !Gate->IsEnabled(level, DiagnosticGate.OutOfBandHighway)
        )
            return false;

        var envelope = new EventEnvelope(
            timestampNs: timestampNs,
            templateId: templateId,
            nodeId: NodeId,
            highwayId: DiagnosticGate.OutOfBandHighway,
            level: (byte)level,
            arg0: arg0,
            arg1: arg1
        );

        return Ring->TryWrite(in envelope);
    }
}
