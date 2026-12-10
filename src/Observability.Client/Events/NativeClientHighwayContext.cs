using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.MirroredSpsc;
using Observability.Client.Gating;
using Observability.Client.Metrics;

#pragma warning disable CS8947

namespace Observability.Client.Events;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly unsafe struct NativeClientHighwayContext(
    ushort clientId,
    byte highwayId,
    NativeMirroredSpscRing* ring,
    ClientDiagnosticGate* gate
)
{
    public readonly ushort ClientId = clientId;
    public readonly byte HighwayId = highwayId;
    public readonly NativeMirroredSpscRing* Ring = ring;
    public readonly ClientDiagnosticGate* Gate = gate;

    public bool IsBound
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Ring != null && Gate != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled(DiagnosticLevel level, uint channelId = 0) =>
        Ring != null && Gate != null && Gate->IsEnabled(level, channelId);

    #region Direct Span / Raw UTF-8 Writing

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWriteUtf8(DiagnosticLevel level, uint channelId, ReadOnlySpan<byte> utf8Message)
    {
        if (!IsEnabled(level, channelId))
            return false;

        var header = new ClientEventWireHeader(
            timestampNs: MetricSnapshotSlot.GetTimestampNs(),
            channelId: channelId,
            clientId: ClientId,
            highwayId: HighwayId,
            level: level,
            payloadLength: (ushort)utf8Message.Length
        );

        fixed (byte* pMessage = utf8Message)
        {
            return Ring->TryWrite(
                segment1Src: (byte*)&header,
                segment1Length: sizeof(ClientEventWireHeader),
                segment2Src: pMessage,
                segment2Length: utf8Message.Length
            );
        }
    }

    #endregion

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
}
