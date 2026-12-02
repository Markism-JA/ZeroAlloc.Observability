using System.Runtime.CompilerServices;
using Memory.Collections.MirroredMpsc;
using Observability.Client.Gating;

#pragma warning disable CS8947

namespace Observability.Client.Events;

public sealed unsafe class OutOfBandProbeContext
{
    private readonly MirroredMpscRing _ring;
    private readonly NativeClientOutOfBandContext _native;

    public OutOfBandProbeContext(ushort clientId, MirroredMpscRing ring, ClientDiagnosticGate* gate)
    {
        _ring = ring ?? throw new ArgumentNullException(nameof(ring));
        if (gate == null)
            throw new ArgumentNullException(nameof(gate));

        _native = new NativeClientOutOfBandContext(
            clientId,
            ring.DangerousGetNativePointer(),
            gate
        );
    }

    public ref readonly NativeClientOutOfBandContext Native
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _native;
    }

    public ushort ClientId => _native.ClientId;
    public MirroredMpscRing Ring => _ring;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled(DiagnosticLevel level, uint channelId = 0) =>
        _native.IsEnabled(level, channelId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWriteUtf8(
        DiagnosticLevel level,
        uint channelId,
        ReadOnlySpan<byte> utf8Message
    ) => _native.TryWriteUtf8(level, channelId, utf8Message);

    #region Dynamic Level Log Dispatchers

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Log(
        DiagnosticLevel level,
        [InterpolatedStringHandlerArgument("", "level")] ref OutOfBandLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Log(
        DiagnosticLevel level,
        uint channelId,
        [InterpolatedStringHandlerArgument("", "level", "channelId")]
            ref OutOfBandLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Standard Log Methods (Default Channel = 0)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogTrace(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogDebug(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogInfo(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogWarning(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogError(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogCritical(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Standard Log Methods (Explicit Channel First)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogTrace(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogDebug(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogInfo(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogWarning(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogError(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogCritical(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Shorthand Aliases

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Trace(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Trace(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Debug(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Debug(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Info([InterpolatedStringHandlerArgument("")] ref OutOfBandInfoLogHandler handler) =>
        handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Info(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Warning(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Warning(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Error(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Error(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Critical(
        [InterpolatedStringHandlerArgument("")] ref OutOfBandCriticalLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Critical(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref OutOfBandCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator NativeClientOutOfBandContext(OutOfBandProbeContext wrapper) =>
        wrapper._native;
}
