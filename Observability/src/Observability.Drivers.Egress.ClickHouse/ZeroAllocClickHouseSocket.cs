using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Observability.Drivers.Egress.ClickHouse;

public sealed unsafe class ZeroAllocClickHouseSocket : IDisposable
{
    private const int DrainBufferSize = 4096;

    private readonly ClickHouseDriverOptions _options;
    private readonly EndPoint _endPoint;
    private readonly byte[] _staticHeadersUtf8;
    private readonly byte* _drainBuffer;

    private Socket? _socket;
    private bool _isDisposed;

    public bool IsConnected => _socket != null && _socket.Connected;

    /// <summary>
    /// Last received HTTP status code (e.g. 200, 400, 429, 500).
    /// Defaults to 0 if a socket/network failure prevented receiving an HTTP response.
    /// </summary>
    public int LastStatusCode { get; private set; } = 200;

    public ZeroAllocClickHouseSocket(ClickHouseDriverOptions options)
    {
        _options = options;
        _endPoint = options.ResolveEndPoint();
        _drainBuffer = (byte*)NativeMemory.AlignedAlloc(DrainBufferSize, 64);

        var sb = new StringBuilder();
        sb.Append("Host: ").Append(options.Host).Append(':').Append(options.Port).Append("\r\n");
        sb.Append(ClickHouseHttpConstants.ConnectionKeepAlive);
        sb.Append(ClickHouseHttpConstants.ContentTypeOctetStream);

        if (!string.IsNullOrEmpty(options.Database))
        {
            sb.Append(ClickHouseHttpConstants.DatabaseHeaderPrefix)
                .Append(options.Database)
                .Append("\r\n");
        }
        if (!string.IsNullOrEmpty(options.Username))
        {
            sb.Append(ClickHouseHttpConstants.UserHeaderPrefix)
                .Append(options.Username)
                .Append("\r\n");
        }
        if (!string.IsNullOrEmpty(options.Password))
        {
            sb.Append(ClickHouseHttpConstants.KeyHeaderPrefix)
                .Append(options.Password)
                .Append("\r\n");
        }

        _staticHeadersUtf8 = Encoding.UTF8.GetBytes(sb.ToString());

        try
        {
            EnsureConnected();
        }
        catch (SocketException)
        {
            // Initial connection failure (e.g., endpoint offline during DI bootstrapping or testing).
            // Connection will be retried upon first SendBatch.
        }
    }

    public void EnsureConnected()
    {
        if (IsConnected)
            return;

        _socket?.Dispose();

        _socket = new Socket(_endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        _socket.SendBufferSize = _options.SocketBufferSize;
        _socket.ReceiveBufferSize = 64 * 1024;
        _socket.SendTimeout = _options.SendTimeoutMs;
        _socket.ReceiveTimeout = _options.ReceiveTimeoutMs;

        _socket.Connect(_endPoint);
    }

    public void Reconnect()
    {
        try
        {
            if (_socket != null && _socket.Connected)
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
        }
        catch { }
        finally
        {
            _socket?.Dispose();
            _socket = null;
        }

        EnsureConnected();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SendBatch(
        byte* headroomStart,
        int payloadOffset,
        byte* pathUtf8,
        int pathLength,
        int payloadBytes
    )
    {
        LastStatusCode = 0; // Reset before transmission

        try
        {
            EnsureConnected();

            byte* scratch = stackalloc byte[ClickHouseHttpConstants.MaxHeaderScratchBytes];
            byte* p = scratch;

            ClickHouseHttpConstants.MethodPost.CopyTo(
                new Span<byte>(p, ClickHouseHttpConstants.MethodPost.Length)
            );
            p += ClickHouseHttpConstants.MethodPost.Length;

            if (pathLength > 0 && *pathUtf8 != (byte)'/')
            {
                *p++ = (byte)'/';
            }

            Unsafe.CopyBlockUnaligned(p, pathUtf8, (uint)pathLength);
            p += pathLength;

            ClickHouseHttpConstants.Http11Protocol.CopyTo(
                new Span<byte>(p, ClickHouseHttpConstants.Http11Protocol.Length)
            );
            p += ClickHouseHttpConstants.Http11Protocol.Length;

            fixed (byte* pStatic = _staticHeadersUtf8)
            {
                Unsafe.CopyBlockUnaligned(p, pStatic, (uint)_staticHeadersUtf8.Length);
                p += _staticHeadersUtf8.Length;
            }

            ClickHouseHttpConstants.ContentLengthHeader.CopyTo(
                new Span<byte>(p, ClickHouseHttpConstants.ContentLengthHeader.Length)
            );
            p += ClickHouseHttpConstants.ContentLengthHeader.Length;

            if (
                !Utf8Formatter.TryFormat(
                    payloadBytes,
                    new Span<byte>(p, ClickHouseHttpConstants.MaxIntegerAsciiLength),
                    out int lenWritten
                )
            )
            {
                return false;
            }
            p += lenWritten;

            ClickHouseHttpConstants.HeaderTerminator.CopyTo(
                new Span<byte>(p, ClickHouseHttpConstants.HeaderTerminator.Length)
            );
            p += ClickHouseHttpConstants.HeaderTerminator.Length;

            int headerLen = (int)(p - scratch);
            if (headerLen > payloadOffset)
            {
                return false;
            }

            int headerStartOffset = payloadOffset - headerLen;
            byte* transmissionStart = headroomStart + headerStartOffset;
            Unsafe.CopyBlockUnaligned(transmissionStart, scratch, (uint)headerLen);

            int totalBytesToSend = headerLen + payloadBytes;

            var span = new ReadOnlySpan<byte>(transmissionStart, totalBytesToSend);
            int sent = 0;
            while (sent < span.Length)
            {
                int written = _socket!.Send(span.Slice(sent), SocketFlags.None);
                if (written <= 0)
                {
                    Reconnect();
                    return false;
                }
                sent += written;
            }

            return DrainResponse();
        }
        catch (SocketException)
        {
            LastStatusCode = 0;
            Reconnect();
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool DrainResponse()
    {
        int totalRead = 0;
        var buffer = new Span<byte>(_drainBuffer, DrainBufferSize);

        while (true)
        {
            int read;
            try
            {
                read = _socket!.Receive(buffer.Slice(totalRead), SocketFlags.None);
            }
            catch (SocketException)
            {
                LastStatusCode = 0;
                Reconnect();
                return false;
            }

            if (read <= 0)
            {
                LastStatusCode = 0;
                Reconnect();
                return false;
            }

            totalRead += read;
            var current = buffer.Slice(0, totalRead);

            // Locate HTTP header boundary: \r\n\r\n
            int termIdx = current.IndexOf(ClickHouseHttpConstants.HeaderTerminator);
            if (termIdx < 0)
            {
                if (totalRead >= DrainBufferSize)
                {
                    LastStatusCode = 0;
                    Reconnect();
                    return false;
                }
                continue;
            }

            int headerEnd = termIdx + ClickHouseHttpConstants.HeaderTerminator.Length;
            var headers = current.Slice(0, termIdx);
            var body = current.Slice(headerEnd);

            // Parse HTTP status code from "HTTP/1.1 XXX" or "HTTP/1.0 XXX"
            if (
                headers.Length >= 12
                && (headers.StartsWith("HTTP/1.1 "u8) || headers.StartsWith("HTTP/1.0 "u8))
                && Utf8Parser.TryParse(headers.Slice(9, 3), out int statusCode, out _)
            )
            {
                LastStatusCode = statusCode;
            }
            else
            {
                LastStatusCode = 0;
            }

            if (LastStatusCode != 200)
            {
                Reconnect();
                return false;
            }

            // Verify body consumption for chunked transfer encoding (terminates with "0\r\n\r\n")
            bool isChunked =
                headers.IndexOf("Transfer-Encoding: chunked"u8) >= 0
                || headers.IndexOf("transfer-encoding: chunked"u8) >= 0;

            if (isChunked)
            {
                int chunkTermIdx = body.IndexOf("0\r\n\r\n"u8);
                if (chunkTermIdx < 0)
                {
                    if (totalRead >= DrainBufferSize)
                    {
                        Reconnect();
                        return false;
                    }
                    continue;
                }
            }
            else
            {
                // Verify body consumption for explicit Content-Length
                int clIdx = headers.IndexOf("Content-Length: "u8);
                if (clIdx < 0)
                    clIdx = headers.IndexOf("content-length: "u8);
                if (clIdx >= 0)
                {
                    var clSpan = headers.Slice(clIdx + 16);
                    int lineEnd = clSpan.IndexOf("\r\n"u8);
                    if (lineEnd > 0)
                    {
                        clSpan = clSpan.Slice(0, lineEnd);
                        if (
                            Utf8Parser.TryParse(clSpan, out int contentLength, out _)
                            && contentLength > 0
                        )
                        {
                            if (body.Length < contentLength)
                            {
                                if (totalRead >= DrainBufferSize)
                                {
                                    Reconnect();
                                    return false;
                                }
                                continue;
                            }
                        }
                    }
                }
            }

            if (
                headers.IndexOf("Connection: Close"u8) >= 0
                || headers.IndexOf("Connection: close"u8) >= 0
            )
            {
                Reconnect();
            }

            return true;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;
        _isDisposed = true;

        if (_drainBuffer != null)
        {
            NativeMemory.AlignedFree(_drainBuffer);
        }

        if (_socket != null)
        {
            try
            {
                if (_socket.Connected)
                    _socket.Shutdown(SocketShutdown.Both);
            }
            catch { }
            finally
            {
                _socket?.Dispose();
                _socket = null;
            }
        }
    }
}
