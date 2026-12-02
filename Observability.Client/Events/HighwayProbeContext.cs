using System.Runtime.CompilerServices;
using Memory.Collections.MirroredSpsc;
using Observability.Client.Gating;

#pragma warning disable CS8947

namespace Observability.Client.Events;

public sealed unsafe class HighwayProbeContext
{
    private readonly MirroredSpscRing _ring;
    private readonly NativeClientHighwayContext _native;

    public HighwayProbeContext(
        ushort clientId,
        byte highwayId,
        MirroredSpscRing ring,
        ClientDiagnosticGate* gate
    )
    {
        _ring = ring ?? throw new ArgumentNullException(nameof(ring));
        if (gate == null)
            throw new ArgumentNullException(nameof(gate));

        _native = new NativeClientHighwayContext(
            clientId,
            highwayId,
            ring.DangerousGetNativePointer(),
            gate
        );
    }

    public ref readonly NativeClientHighwayContext Native
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _native;
    }

    public ushort ClientId => _native.ClientId;
    public byte HighwayId => _native.HighwayId;
    public MirroredSpscRing Ring => _ring;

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
        [InterpolatedStringHandlerArgument("", "level")] ref HighwayLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Log(
        DiagnosticLevel level,
        uint channelId,
        [InterpolatedStringHandlerArgument("", "level", "channelId")] ref HighwayLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Standard Log Methods (Default Channel = 0)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogTrace(
        [InterpolatedStringHandlerArgument("")] ref HighwayTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogDebug(
        [InterpolatedStringHandlerArgument("")] ref HighwayDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogInfo(
        [InterpolatedStringHandlerArgument("")] ref HighwayInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogWarning(
        [InterpolatedStringHandlerArgument("")] ref HighwayWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogError(
        [InterpolatedStringHandlerArgument("")] ref HighwayErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogCritical(
        [InterpolatedStringHandlerArgument("")] ref HighwayCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Standard Log Methods (Explicit Channel First)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogTrace(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogDebug(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogInfo(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogWarning(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogError(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LogCritical(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    #region Shorthand Aliases

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Trace([InterpolatedStringHandlerArgument("")] ref HighwayTraceLogHandler handler) =>
        handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Trace(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayTraceLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Debug([InterpolatedStringHandlerArgument("")] ref HighwayDebugLogHandler handler) =>
        handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Debug(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayDebugLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Info([InterpolatedStringHandlerArgument("")] ref HighwayInfoLogHandler handler) =>
        handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Info(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayInfoLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Warning(
        [InterpolatedStringHandlerArgument("")] ref HighwayWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Warning(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayWarningLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Error([InterpolatedStringHandlerArgument("")] ref HighwayErrorLogHandler handler) =>
        handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Error(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayErrorLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Critical(
        [InterpolatedStringHandlerArgument("")] ref HighwayCriticalLogHandler handler
    ) => handler.Commit();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Critical(
        uint channelId,
        [InterpolatedStringHandlerArgument("", "channelId")] ref HighwayCriticalLogHandler handler
    ) => handler.Commit();

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator NativeClientHighwayContext(HighwayProbeContext wrapper) =>
        wrapper._native;
}
