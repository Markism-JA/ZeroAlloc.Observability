using System.Runtime.CompilerServices;
using Memory.Collections.Spsc;
using Observability.Core.Events;

namespace Observability.Probe.Primitives.Events;

/// <summary>
/// Stack-allocated RAII scope for writing multi-argument events into a dedicated highway SPSC ring.
/// Commits the write with a single Store-Release barrier upon disposal.
/// Supports both managed SpscRing and unmanaged NativeSpscRing contexts.
/// </summary>
public ref struct EventWriteScope
{
    private unsafe NativeSpscRing<EventEnvelope>* _ring;
    private unsafe EventEnvelope* _slot;

    /// <summary>
    /// Constructs a scope over a pure unmanaged native SPSC ring pointer.
    /// Used directly by NativeHighwayProbeContext.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe EventWriteScope(NativeSpscRing<EventEnvelope>* ring, EventEnvelope* slot)
    {
        _ring = ring;
        _slot = slot;
    }

    /// <summary>
    /// Constructs a scope from a managed SpscRing wrapper.
    /// Extracts the native ring pointer with zero GC tracking overhead.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe EventWriteScope(SpscRing<EventEnvelope>? ring, EventEnvelope* slot)
    {
        _ring = ring != null ? ring.DangerousGetNativePointer() : null;
        _slot = slot;
    }

    /// <summary>
    /// Indicates whether a slot was successfully leased (false on a backpressure drop or disabled gate).
    /// </summary>
    public readonly unsafe bool IsValid
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null;
    }

    /// <summary>
    /// Direct mutable reference to the claimed ring slot.
    /// </summary>
    public readonly unsafe ref EventEnvelope Envelope
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref *_slot;
    }

    /// <summary>
    /// Direct pointer to the claimed ring slot.
    /// </summary>
    public readonly unsafe EventEnvelope* Slot
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot;
    }

    /// <summary>
    /// Commits the envelope into the slot by value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void Write(in EventEnvelope envelope)
    {
        if (_slot != null)
        {
            *_slot = envelope;
        }
    }

    /// <summary>
    /// Explicitly aborts the write, leaving the tail uncommitted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void Abort()
    {
        _ring = null;
        _slot = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void Dispose()
    {
        if (_ring != null && _slot != null)
        {
            _ring->CommitWrite();
            _ring = null;
            _slot = null;
        }
    }
}
