using System.Runtime.CompilerServices;
using Memory.Collections.Spsc;
using Observability.Core;
using Observability.Core.Events;

namespace Observability.Probe.Primitives.Events.Highway;

/// <summary>
/// Managed OOP wrapper over <see cref="NativeHighwayProbeContext"/>.
/// Provides lifetime tracking, dependency injection ergonomics, and native handle extraction.
/// </summary>
public sealed unsafe class HighwayProbeContext(
    DiagnosticGate* gate,
    ushort nodeId,
    byte highwayId,
    SpscRing<EventEnvelope> ring
)
{
    private readonly SpscRing<EventEnvelope> _ring =
        ring ?? throw new ArgumentNullException(nameof(ring));
    private readonly NativeHighwayProbeContext _native = new(
        gate,
        nodeId,
        highwayId,
        ring.DangerousGetNativePointer()
    );

    /// <summary>
    /// Gets a readonly reference to the underlying unmanaged context struct.
    /// Use this to copy the 24-byte context into unmanaged ECS components or systems.
    /// </summary>
    public ref readonly NativeHighwayProbeContext Native
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _native;
    }

    public bool IsBound => _native.IsBound;
    public ushort NodeId => _native.NodeId;
    public byte HighwayId => _native.HighwayId;
    public SpscRing<EventEnvelope> Ring => _ring;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public EventWriteScope OpenEvent(DiagnosticLevel level) => _native.OpenEvent(level);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator NativeHighwayProbeContext(HighwayProbeContext wrapper) =>
        wrapper._native;
}
