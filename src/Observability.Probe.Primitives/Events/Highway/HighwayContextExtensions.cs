using System.Runtime.CompilerServices;
using Observability.Core;
using Platform.Time;

namespace Observability.Probe.Primitives.Events.Highway;

public static class HighwayContextExtensions
{
    #region Scoped RAII Access (Multi-Field / Complex Payload Writing)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope Open(
        this in NativeHighwayProbeContext ctx,
        DiagnosticLevel level
    ) => ctx.OpenEvent(level);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope OpenTrace(this in NativeHighwayProbeContext ctx) =>
        ctx.OpenEvent(DiagnosticLevel.Trace);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope OpenDebug(this in NativeHighwayProbeContext ctx) =>
        ctx.OpenEvent(DiagnosticLevel.Debug);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope Open(this HighwayProbeContext ctx, DiagnosticLevel level) =>
        ctx.Native.OpenEvent(level);

    /// <summary>
    /// Opens an RAII trace scope for high-frequency internal tick details.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope OpenTrace(this HighwayProbeContext ctx) =>
        ctx.Native.OpenEvent(DiagnosticLevel.Trace);

    /// <summary>
    /// Opens an RAII debug scope for diagnostic troubleshooting.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static EventWriteScope OpenDebug(this HighwayProbeContext ctx) =>
        ctx.Native.OpenEvent(DiagnosticLevel.Debug);

    #endregion

    #region Direct Inline Emission - Native Context (Zero Allocation Engine Tier)

    /// <summary>
    /// Emits a raw event envelope directly to the SPSC ring with auto-sampled hardware time.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryEmit(
        this in NativeHighwayProbeContext ctx,
        DiagnosticLevel level,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    )
    {
        unsafe
        {
            using var scope = ctx.OpenEvent(level);
            if (!scope.IsValid)
                return false;

            // Sample unified hardware TSC Unix epoch nanoseconds from the gate's clock
            scope.Slot->TimestampNs = PlatformClock.NowNs(&ctx.Gate->Clock);
            scope.Slot->TemplateId = templateId;
            scope.Slot->NodeId = ctx.NodeId;
            scope.Slot->HighwayId = ctx.HighwayId;
            scope.Slot->Level = (byte)level;
            scope.Slot->Arg0 = arg0;
            scope.Slot->Arg1 = arg1;
            return true;
        }
    }

    /// <summary>
    /// High-throughput overload: Emits an event reusing a pre-sampled frame/tick timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryEmit(
        this in NativeHighwayProbeContext ctx,
        DiagnosticLevel level,
        uint templateId,
        long timestampNs,
        ulong arg0 = 0,
        ulong arg1 = 0
    )
    {
        unsafe
        {
            using var scope = ctx.OpenEvent(level);
            if (!scope.IsValid)
                return false;

            scope.Slot->TimestampNs = timestampNs;
            scope.Slot->TemplateId = templateId;
            scope.Slot->NodeId = ctx.NodeId;
            scope.Slot->HighwayId = ctx.HighwayId;
            scope.Slot->Level = (byte)level;
            scope.Slot->Arg0 = arg0;
            scope.Slot->Arg1 = arg1;
            return true;
        }
    }

    /// <summary>
    /// Fire-and-forget emit for high-frequency lane tracing. Drops silently if ring is full.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Trace(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Trace, templateId, arg0, arg1);

    /// <summary>
    /// Fire-and-forget emit for diagnostic state. Drops silently if ring is full.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Debug(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Debug, templateId, arg0, arg1);

    /// <summary>
    /// Emits an informational event indicating milestone completion or lane state shift.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Info(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Info, templateId, arg0, arg1);

    /// <summary>
    /// Emits a warning event indicating non-fatal degraded execution within the highway.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Warning(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Warning, templateId, arg0, arg1);

    /// <summary>
    /// Emits an error event indicating a processing failure on the highway.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Error(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Error, templateId, arg0, arg1);

    /// <summary>
    /// Emits a critical condition leading to immediate lane halt or fail-stop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Critical(
        this in NativeHighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.TryEmit(DiagnosticLevel.Critical, templateId, arg0, arg1);

    #endregion

    #region Direct Inline Emission - Managed Context (Convenience Facade)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryEmit(
        this HighwayProbeContext ctx,
        DiagnosticLevel level,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.TryEmit(level, templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryEmit(
        this HighwayProbeContext ctx,
        DiagnosticLevel level,
        uint templateId,
        long timestampNs,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.TryEmit(level, templateId, timestampNs, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Trace(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Trace(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Debug(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Debug(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Info(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Info(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Warning(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Warning(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Error(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Error(templateId, arg0, arg1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Critical(
        this HighwayProbeContext ctx,
        uint templateId,
        ulong arg0 = 0,
        ulong arg1 = 0
    ) => ctx.Native.Critical(templateId, arg0, arg1);

    #endregion
}
