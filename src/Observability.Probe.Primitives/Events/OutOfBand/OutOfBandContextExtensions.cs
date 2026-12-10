using System.Runtime.CompilerServices;
using Observability.Core;

namespace Observability.Probe.Primitives.Events.OutOfBand;

public static class OutOfBandContextExtensions
{
    #region Native Context Extensions (Zero Allocation Engine Tier)

    /// <summary>
    /// Attempts to emit a trace event into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryTrace(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Trace, templateId, arg0, arg1);

    /// <summary>
    /// Attempts to emit a debug event into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryDebug(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Debug, templateId, arg0, arg1);

    /// <summary>
    /// Attempts to emit an informational event into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryInfo(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Info, templateId, arg0, arg1);

    /// <summary>
    /// Attempts to emit a warning into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryWarning(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Warning, templateId, arg0, arg1);

    /// <summary>
    /// Attempts to emit an error into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryError(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Error, templateId, arg0, arg1);

    /// <summary>
    /// Attempts to emit a critical error into the shared out-of-band MPSC ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryCritical(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.TryEmit(DiagnosticLevel.Critical, templateId, arg0, arg1);

    /// <summary>
    /// Records a system error with an explicit integer status/error code and optional subject identifier.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool RecordFault(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        int errorCode,
        ulong subjectId = 0
    ) => oob.TryEmit(DiagnosticLevel.Error, templateId, (ulong)(uint)errorCode, subjectId);

    /// <summary>
    /// Records an execution checkpoint or lifecycle state transition for background services.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool RecordStateTransition(
        this in NativeOutOfBandProbeContext oob,
        uint templateId,
        byte fromState,
        byte toState,
        ulong entityId = 0
    )
    {
        ulong packedStates = fromState | ((ulong)toState << 8);
        return oob.TryEmit(DiagnosticLevel.Info, templateId, packedStates, entityId);
    }

    #endregion

    #region Managed Context Extensions (Convenience Facade)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryTrace(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryTrace(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryDebug(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryDebug(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryInfo(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryInfo(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryWarning(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryWarning(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryError(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryError(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryCritical(
        this OutOfBandProbeContext oob,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => oob.Native.TryCritical(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool RecordFault(
        this OutOfBandProbeContext oob,
        uint templateId,
        int errorCode,
        ulong subjectId = 0
    ) => oob.Native.RecordFault(templateId, errorCode, subjectId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool RecordStateTransition(
        this OutOfBandProbeContext oob,
        uint templateId,
        byte fromState,
        byte toState,
        ulong entityId = 0
    ) => oob.Native.RecordStateTransition(templateId, fromState, toState, entityId);

    #endregion
}
