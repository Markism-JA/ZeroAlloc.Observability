namespace Observability.Drivers.Egress.ClickHouse;

/// Architectural constants governing HTTP/1.1 framing, socket headers, and slab headroom for ClickHouse RowBinary egress.
public static class ClickHouseHttpConstants
{
    #region Framing Spans & Delimiters

    public static ReadOnlySpan<byte> MethodPost => "POST "u8;
    public static ReadOnlySpan<byte> Http11Protocol => " HTTP/1.1\r\n"u8;
    public static ReadOnlySpan<byte> ContentLengthHeader => "Content-Length: "u8;
    public static ReadOnlySpan<byte> HeaderTerminator => "\r\n\r\n"u8;

    #endregion

    #region Static Header Names & Standard Values

    public const string ConnectionKeepAlive = "Connection: keep-alive\r\n";
    public const string ContentTypeOctetStream = "Content-Type: application/octet-stream\r\n";
    public const string DatabaseHeaderPrefix = "X-ClickHouse-Database: ";
    public const string UserHeaderPrefix = "X-ClickHouse-User: ";
    public const string KeyHeaderPrefix = "X-ClickHouse-Key: ";

    #endregion

    #region Buffer Bounds

    /// <summary>
    /// Scratch memory allocated on the stack to assemble HTTP headers prior to shifting into slab headroom.
    /// </summary>
    public const int MaxHeaderScratchBytes = 1024;

    /// <summary>
    /// Maximum ASCII digits reserved for integer format string buffers (e.g. Content-Length).
    /// </summary>
    public const int MaxIntegerAsciiLength = 16;

    #endregion
}
