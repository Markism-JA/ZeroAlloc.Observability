using System.Runtime.CompilerServices;

namespace Observability.Client.Events;

#region Level Handlers for Out-Of-Band MPSC Ring

[InterpolatedStringHandler]
public ref struct OutOfBandTraceLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandTraceLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Trace,
            0,
            out shouldAppend
        );

    public OutOfBandTraceLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Trace,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

[InterpolatedStringHandler]
public ref struct OutOfBandDebugLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandDebugLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Debug,
            0,
            out shouldAppend
        );

    public OutOfBandDebugLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Debug,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

[InterpolatedStringHandler]
public ref struct OutOfBandInfoLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandInfoLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Info,
            0,
            out shouldAppend
        );

    public OutOfBandInfoLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Info,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

[InterpolatedStringHandler]
public ref struct OutOfBandWarningLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandWarningLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Warning,
            0,
            out shouldAppend
        );

    public OutOfBandWarningLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Warning,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

[InterpolatedStringHandler]
public ref struct OutOfBandErrorLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandErrorLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Error,
            0,
            out shouldAppend
        );

    public OutOfBandErrorLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Error,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

[InterpolatedStringHandler]
public ref struct OutOfBandCriticalLogHandler
{
    private OutOfBandLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public OutOfBandCriticalLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Critical,
            0,
            out shouldAppend
        );

    public OutOfBandCriticalLogHandler(
        int litLen,
        int fmtCount,
        NativeClientOutOfBandContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new OutOfBandLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Critical,
            channelId,
            out shouldAppend
        );

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s) => _inner.AppendLiteral(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? val) => _inner.AppendFormatted(val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> s) => _inner.AppendFormatted(s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> b) => _inner.AppendFormatted(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T val, string? format = null) =>
        _inner.AppendFormatted(val, format);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit() => _inner.Commit();
}

#endregion
