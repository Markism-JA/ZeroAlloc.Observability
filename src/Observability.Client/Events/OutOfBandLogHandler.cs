using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Observability.Client.Metrics;

namespace Observability.Client.Events;

[InterpolatedStringHandler]
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe ref struct OutOfBandLogHandler
{
    public const int ScratchpadSize = 512;

    private fixed byte _scratchpadBuffer[ScratchpadSize];
    private int _bytesWritten;
    private readonly bool _isEnabled;
    private readonly NativeClientOutOfBandContext _context;
    private readonly DiagnosticLevel _level;
    private readonly uint _channelId;

    public readonly bool IsEnabled => _isEnabled;
    public readonly int BytesWritten => _bytesWritten;

    #region Constructors

    /// <summary>
    /// Native context primary constructor with explicit level and channel.
    /// </summary>
    public OutOfBandLogHandler(
        int literalLength,
        int formattedCount,
        NativeClientOutOfBandContext context,
        DiagnosticLevel level,
        uint channelId,
        out bool shouldAppend
    )
    {
        _context = context;
        _level = level;
        _channelId = channelId;
        _bytesWritten = 0;

        _isEnabled = context.IsEnabled(level, channelId);
        shouldAppend = _isEnabled;
    }

    /// <summary>
    /// Native context overload defaulting channelId to 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OutOfBandLogHandler(
        int literalLength,
        int formattedCount,
        NativeClientOutOfBandContext context,
        DiagnosticLevel level,
        out bool shouldAppend
    )
        : this(literalLength, formattedCount, context, level, 0, out shouldAppend) { }

    /// <summary>
    /// Managed context constructor with explicit level and channel.
    /// Matches [InterpolatedStringHandlerArgument("", "level", "channelId")].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OutOfBandLogHandler(
        int literalLength,
        int formattedCount,
        OutOfBandProbeContext context,
        DiagnosticLevel level,
        uint channelId,
        out bool shouldAppend
    )
        : this(
            literalLength,
            formattedCount,
            context != null ? context.Native : default,
            level,
            channelId,
            out shouldAppend
        ) { }

    /// <summary>
    /// Managed context overload defaulting channelId to 0.
    /// Matches [InterpolatedStringHandlerArgument("", "level")].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OutOfBandLogHandler(
        int literalLength,
        int formattedCount,
        OutOfBandProbeContext context,
        DiagnosticLevel level,
        out bool shouldAppend
    )
        : this(
            literalLength,
            formattedCount,
            context != null ? context.Native : default,
            level,
            0,
            out shouldAppend
        ) { }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<byte> GetAvailableSlice()
    {
        int remaining = ScratchpadSize - _bytesWritten;
        if (remaining <= 0)
            return default;

        fixed (byte* pBuf = _scratchpadBuffer)
        {
            return new Span<byte>(pBuf + _bytesWritten, remaining);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s)
    {
        if (!_isEnabled)
            return false;

        ReadOnlySpan<char> chars = s.AsSpan();
        int remaining = ScratchpadSize - _bytesWritten;
        if (remaining <= 0)
            return false;

        fixed (byte* pBuf = _scratchpadBuffer)
        {
            Span<byte> slice = new Span<byte>(pBuf + _bytesWritten, remaining);
            _bytesWritten += Encoding.UTF8.GetBytes(chars, slice);
        }

        return true;
    }

    #region Primitive Fast-Path Overloads

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(int value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(uint value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(long value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ulong value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(float value, string? format = null)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        StandardFormat stdFormat = default;
        if (!string.IsNullOrEmpty(format))
            StandardFormat.TryParse(format.AsSpan(), out stdFormat);

        if (Utf8Formatter.TryFormat(value, slice, out int written, stdFormat))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(double value, string? format = null)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        StandardFormat stdFormat = default;
        if (!string.IsNullOrEmpty(format))
            StandardFormat.TryParse(format.AsSpan(), out stdFormat);

        if (Utf8Formatter.TryFormat(value, slice, out int written, stdFormat))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(bool value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(byte value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(sbyte value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(short value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ushort value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (Utf8Formatter.TryFormat(value, slice, out int written))
        {
            _bytesWritten += written;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(string? value)
    {
        if (!_isEnabled || value == null)
            return false;

        return AppendFormatted(value.AsSpan());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<char> value)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (slice.IsEmpty)
            return false;

        int written = Encoding.UTF8.GetBytes(value, slice);
        _bytesWritten += written;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted(ReadOnlySpan<byte> utf8Bytes)
    {
        if (!_isEnabled)
            return false;

        Span<byte> slice = GetAvailableSlice();
        if (utf8Bytes.Length > slice.Length)
            return false;

        utf8Bytes.CopyTo(slice);
        _bytesWritten += utf8Bytes.Length;
        return true;
    }

    #endregion

    #region Generic Fallback

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendFormatted<T>(T value, string? format = null)
    {
        if (!_isEnabled)
            return false;

        string? str = value?.ToString();
        if (str != null)
        {
            return AppendFormatted(str.AsSpan());
        }

        return false;
    }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit()
    {
        if (!_isEnabled || _context.Ring == null)
            return;

        var header = new ClientEventWireHeader(
            timestampNs: MetricSnapshotSlot.GetTimestampNs(),
            channelId: _channelId,
            clientId: _context.ClientId,
            highwayId: NativeClientOutOfBandContext.OutOfBandHighwayId,
            level: _level,
            payloadLength: (ushort)_bytesWritten
        );

        fixed (byte* pPayload = _scratchpadBuffer)
        {
            _context.Ring->TryWrite(
                segment1Src: (byte*)&header,
                segment1Length: sizeof(ClientEventWireHeader),
                segment2Src: pPayload,
                segment2Length: _bytesWritten
            );
        }
    }
}
