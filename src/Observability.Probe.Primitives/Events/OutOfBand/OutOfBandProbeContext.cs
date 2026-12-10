using System.Runtime.CompilerServices;
using Memory.Collections.BoundedMpsc;
using Observability.Core;
using Observability.Core.Events;

namespace Observability.Probe.Primitives.Events.OutOfBand;

/// <summary>
/// Managed OOP wrapper over <see cref="NativeOutOfBandProbeContext"/>.
/// Provides lifetime tracking, dependency injection ergonomics, and native handle extraction.
/// </summary>
public sealed unsafe class OutOfBandProbeContext(
    DiagnosticGate* gate,
    ushort nodeId,
    BoundedMpscRing<EventEnvelope> ring
)
{
    private readonly BoundedMpscRing<EventEnvelope> _ring =
        ring ?? throw new ArgumentNullException(nameof(ring));
    private readonly NativeOutOfBandProbeContext _native = new(
        gate,
        nodeId,
        ring.DangerousGetNativePointer()
    );

    /// <summary>
    /// Gets a readonly reference to the underlying unmanaged context struct.
    /// Use this to copy the 24-byte context into unmanaged ECS components or systems.
    /// </summary>
    public ref readonly NativeOutOfBandProbeContext Native
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _native;
    }

    public bool IsBound => _native.IsBound;
    public ushort NodeId => _native.NodeId;
    public BoundedMpscRing<EventEnvelope> Ring => _ring;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEmit(DiagnosticLevel level, uint templateId, ulong arg0 = 0, ulong arg1 = 0)
    {
        return _native.TryEmit(level, templateId, arg0, arg1);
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
        return _native.TryEmit(level, templateId, timestampNs, arg0, arg1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator NativeOutOfBandProbeContext(OutOfBandProbeContext wrapper) =>
        wrapper._native;
}
