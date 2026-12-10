using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Text;
using Memory.Collections.MirroredSpsc;
using Observability.Client.Metrics;

namespace Observability.Client.Events;

[InterpolatedStringHandler]
public unsafe ref struct HighwayLogHandler
{
    private const int MaxEstimateHeadroom = 512;

    private readonly Span<byte> _destination;
    private readonly ClientEventWireHeader* _header;
    private int _bytesWritten;
    private readonly bool _isEnabled;
    private readonly NativeClientHighwayContext _context;
    private readonly SpscWriteTicket _ticket;
    private readonly int _reservedPayloadBytes;

    public readonly bool IsEnabled => _isEnabled;
    public readonly int BytesWritten => _bytesWritten;

    #region Constructors

    /// <summary>
    /// Primary constructor matching [InterpolatedStringHandlerArgument("", "level", "channelId")].
    /// </summary>
    public HighwayLogHandler(
        int literalLength,
        int formattedCount,
        NativeClientHighwayContext context,
        DiagnosticLevel level,
        uint channelId,
        out bool shouldAppend
    )
    {
        _context = context;
        _bytesWritten = 0;

        if (!context.IsEnabled(level, channelId))
        {
            _destination = default;
            _header = null;
            _isEnabled = false;
            _ticket = default;
            _reservedPayloadBytes = 0;
            shouldAppend = false;
            return;
        }

        int estimatedSize = Math.Min(literalLength + (formattedCount * 32), MaxEstimateHeadroom);
        _reservedPayloadBytes = estimatedSize;

        int totalBytesNeeded = sizeof(ClientEventWireHeader) + estimatedSize;

        if (
            context.Ring != null
            && context.Ring->TryReserve(totalBytesNeeded, out byte* buffer, out _ticket)
        )
        {
            _header = (ClientEventWireHeader*)buffer;
            *_header = new ClientEventWireHeader(
                timestampNs: MetricSnapshotSlot.GetTimestampNs(),
                channelId: channelId,
                clientId: context.ClientId,
                highwayId: context.HighwayId,
                level: level,
                payloadLength: (ushort)estimatedSize
            );

            _destination = new Span<byte>(buffer + sizeof(ClientEventWireHeader), estimatedSize);
            _isEnabled = true;
            shouldAppend = true;
        }
        else
        {
            _destination = default;
            _header = null;
            _isEnabled = false;
            _ticket = default;
            _reservedPayloadBytes = 0;
            shouldAppend = false;
        }
    }

    /// <summary>
    /// Default-channel constructor matching [InterpolatedStringHandlerArgument("", "level")].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HighwayLogHandler(
        int literalLength,
        int formattedCount,
        NativeClientHighwayContext context,
        DiagnosticLevel level,
        out bool shouldAppend
    )
        : this(literalLength, formattedCount, context, level, 0, out shouldAppend) { }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<byte> GetAvailableSlice()
    {
        int remaining = _destination.Length - _bytesWritten;
        return remaining > 0 ? _destination.Slice(_bytesWritten) : default;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AppendLiteral(string s)
    {
        if (!_isEnabled)
            return false;

        ReadOnlySpan<char> chars = s.AsSpan();
        int remaining = _destination.Length - _bytesWritten;
        if (remaining <= 0)
            return false;

        _bytesWritten += Encoding.UTF8.GetBytes(chars, _destination.Slice(_bytesWritten));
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
        return str != null && AppendFormatted(str.AsSpan());
    }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Commit()
    {
        if (_isEnabled && _context.Ring != null && _header != null)
        {
            _header->PayloadLength = (ushort)_bytesWritten;

            int totalOriginal = sizeof(ClientEventWireHeader) + _reservedPayloadBytes;
            int totalActual = sizeof(ClientEventWireHeader) + _bytesWritten;

            _context.Ring->CommitWriteAdjusted(_ticket, totalOriginal, totalActual);
        }
    }
}
