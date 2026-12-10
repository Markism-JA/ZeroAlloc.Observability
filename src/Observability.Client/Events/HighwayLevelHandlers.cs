using System.Runtime.CompilerServices;

namespace Observability.Client.Events;

#region Level Handlers for In-Band Highway

[InterpolatedStringHandler]
public ref struct HighwayTraceLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayTraceLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Trace,
            0,
            out shouldAppend
        );

    public HighwayTraceLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
public ref struct HighwayDebugLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayDebugLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Debug,
            0,
            out shouldAppend
        );

    public HighwayDebugLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
public ref struct HighwayInfoLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayInfoLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Info,
            0,
            out shouldAppend
        );

    public HighwayInfoLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
public ref struct HighwayWarningLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayWarningLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Warning,
            0,
            out shouldAppend
        );

    public HighwayWarningLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
public ref struct HighwayErrorLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayErrorLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Error,
            0,
            out shouldAppend
        );

    public HighwayErrorLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
public ref struct HighwayCriticalLogHandler
{
    private HighwayLogHandler _inner;
    public readonly bool IsEnabled => _inner.IsEnabled;

    public HighwayCriticalLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
            litLen,
            fmtCount,
            ctx,
            DiagnosticLevel.Critical,
            0,
            out shouldAppend
        );

    public HighwayCriticalLogHandler(
        int litLen,
        int fmtCount,
        NativeClientHighwayContext ctx,
        uint channelId,
        out bool shouldAppend
    ) =>
        _inner = new HighwayLogHandler(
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
