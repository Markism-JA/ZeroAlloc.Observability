using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Drivers.Egress.ClickHouse;

/// <summary>
/// Immutable configuration specification governing socket transport boundaries,
/// network buffer tuning, slab-ring partitioning, and asynchronous ingestion for <see cref="ClickHouseStoreDriver"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly record struct ClickHouseDriverOptions()
{
    #region Default Constants

    public const ClickHouseTransportType DefaultTransportType = ClickHouseTransportType.Tcp;
    public const ushort DefaultNodeId = 0;
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 8123;
    public const string DefaultDatabase = "default";
    public const string DefaultUsername = "default";
    public const string DefaultPassword = "";

    public const int DefaultSendTimeoutMs = 3000;
    public const int DefaultReceiveTimeoutMs = 3000;
    public const int DefaultSocketBufferSize = 256 * 1024; // 256 KiB OS socket buffer

    public const int DefaultQueueCapacity = 1024; // 1,024 batch tickets in NativeSpscRing
    public const int DefaultSlabCapacityBytes = 64 * 1024; // 64 KiB payload capacity per slab
    public const int DefaultFlushThresholdBytes = 48 * 1024; // 48 KiB threshold to trigger rotation
    public const int DefaultFlushTimeoutMs = 50; // 50 ms max flush latency
    public const int DefaultSlabsPerTable = 4; // 4-slab rotation ring per active table
    public const bool DefaultAsyncInsert = true;
    public const bool DefaultWaitForAsyncInsert = true;

    #endregion

    #region Topology & Identification

    /// <summary>
    /// Gets the logical cluster node identifier for this egress host instance.
    /// Defaults to <c>0</c>.
    /// </summary>
    public ushort NodeId { get; init; } = DefaultNodeId;

    #endregion


    #region Transport & Addressing

    /// <summary>
    /// The physical socket transport type. Hardwired to <see cref="ClickHouseTransportType.Tcp"/>.
    /// </summary>
    public ClickHouseTransportType TransportType { get; init; } = DefaultTransportType;

    /// <summary>
    /// Target host IP address or hostname for TCP egress.
    /// Defaults to <c>"127.0.0.1"</c>.
    /// </summary>
    public string Host { get; init; } = DefaultHost;

    /// <summary>
    /// Target HTTP listening port on the ClickHouse server for TCP egress.
    /// Defaults to <c>8123</c>.
    /// </summary>
    public int Port { get; init; } = DefaultPort;

    #endregion

    #region Authentication & Target Database

    /// <summary>
    /// The target ClickHouse database for ingestion.
    /// Defaults to <c>"default"</c>.
    /// </summary>
    public string Database { get; init; } = DefaultDatabase;

    /// <summary>
    /// Username used for ClickHouse HTTP authentication.
    /// Defaults to <c>"default"</c>.
    /// </summary>
    public string Username { get; init; } = DefaultUsername;

    /// <summary>
    /// Password used for ClickHouse HTTP authentication.
    /// Defaults to <c>""</c>.
    /// </summary>
    public string Password { get; init; } = DefaultPassword;

    #endregion

    #region Socket & Network Tuning

    /// <summary>
    /// Socket send timeout in milliseconds.
    /// Defaults to <c>3000</c> ms.
    /// </summary>
    public int SendTimeoutMs { get; init; } = DefaultSendTimeoutMs;

    /// <summary>
    /// Socket receive timeout in milliseconds for reading HTTP acknowledgments.
    /// Defaults to <c>3000</c> ms.
    /// </summary>
    public int ReceiveTimeoutMs { get; init; } = DefaultReceiveTimeoutMs;

    /// <summary>
    /// Operating system transmission buffer size in bytes allocated for the stream socket.
    /// Defaults to <c>262,144</c> bytes (256 KiB).
    /// </summary>
    public int SocketBufferSize { get; init; } = DefaultSocketBufferSize;

    #endregion

    #region Ingestion & Slab Buffering

    /// <summary>
    /// Structural capacity of the lock-free unmanaged <c>NativeSpscRing&lt;BatchTicket&gt;</c>.
    /// Must be a positive power of 2. Defaults to <c>1024</c> batch tickets.
    /// </summary>
    public int QueueCapacity { get; init; } = DefaultQueueCapacity;

    /// <summary>
    /// Byte capacity of each pre-allocated partition slab buffer (excluding reserved HTTP headroom).
    /// Defaults to <c>65,536</c> bytes (64 KiB).
    /// </summary>
    public int SlabCapacityBytes { get; init; } = DefaultSlabCapacityBytes;

    /// <summary>
    /// Byte fill threshold at which an active slab seals and enqueues to the SPSC ring.
    /// Must be greater than 0 and less than or equal to <see cref="SlabCapacityBytes"/>.
    /// Defaults to <c>49,152</c> bytes (48 KiB).
    /// </summary>
    public int FlushThresholdBytes { get; init; } = DefaultFlushThresholdBytes;

    /// <summary>
    /// Maximum duration in milliseconds partially filled slabs can sit idle before force-rotating.
    /// Defaults to <c>50</c> ms.
    /// </summary>
    public int FlushTimeoutMs { get; init; } = DefaultFlushTimeoutMs;

    /// <summary>
    /// Number of pre-allocated rotating slabs per active destination table.
    /// Must be a positive power of 2 between 2 and 64. Defaults to <c>4</c>.
    /// </summary>
    public int SlabsPerTable { get; init; } = DefaultSlabsPerTable;

    /// <summary>
    /// Enables ClickHouse server-side asynchronous buffering and deduplication tokens (<c>async_insert=1</c>).
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool AsyncInsert { get; init; } = DefaultAsyncInsert;

    /// <summary>
    /// Controls whether ClickHouse blocks the HTTP response until buffered records commit to disk.
    /// <para>
    /// When <see langword="true"/> (<c>wait_for_async_insert=1</c>), ClickHouse halts response generation until the buffer flushes to storage.<br/>
    /// When <see langword="false"/> (<c>wait_for_async_insert=0</c>), ClickHouse returns <c>200 OK</c> immediately upon receiving data into in-memory queue buffers.
    /// </para>
    /// Ignored if <see cref="AsyncInsert"/> is <see langword="false"/>. Defaults to <see langword="true"/>.
    /// </summary>
    public bool WaitForAsyncInsert { get; init; } = DefaultWaitForAsyncInsert;

    #endregion

    /// <summary>
    /// Default pre-configured <see cref="ClickHouseDriverOptions"/> instance.
    /// </summary>
    public static readonly ClickHouseDriverOptions Default = new();

    #region EndPoint Resolution

    /// <summary>
    /// Resolves the concrete <see cref="IPEndPoint"/> configured by this options' specification.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public EndPoint ResolveEndPoint() => new IPEndPoint(IPAddress.Parse(Host), Port);

    #endregion

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (TransportType != ClickHouseTransportType.Tcp)
        {
            ThrowUnsupportedTransport(TransportType);
        }

        if (string.IsNullOrWhiteSpace(Host))
        {
            ThrowArgumentNullOrEmpty(
                nameof(Host),
                "Host must not be null or whitespace when TCP transport is selected."
            );
        }

        if (Port is <= 0 or > 65535)
        {
            ThrowOutOfRange(nameof(Port), "TCP port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(Database))
        {
            ThrowArgumentNullOrEmpty(nameof(Database), "Database must not be null or whitespace.");
        }

        if (string.IsNullOrWhiteSpace(Username))
        {
            ThrowArgumentNullOrEmpty(nameof(Username), "Username must not be null or whitespace.");
        }

        if (SendTimeoutMs <= 0)
        {
            ThrowOutOfRange(nameof(SendTimeoutMs), "Send timeout must be greater than 0 ms.");
        }

        if (ReceiveTimeoutMs <= 0)
        {
            ThrowOutOfRange(nameof(ReceiveTimeoutMs), "Receive timeout must be greater than 0 ms.");
        }

        if (SocketBufferSize <= 0)
        {
            ThrowOutOfRange(
                nameof(SocketBufferSize),
                "Socket buffer size must be greater than 0 bytes."
            );
        }

        if (QueueCapacity <= 0)
        {
            ThrowOutOfRange(nameof(QueueCapacity), "Queue capacity must be greater than 0.");
        }

        if (SlabCapacityBytes <= 0)
        {
            ThrowOutOfRange(
                nameof(SlabCapacityBytes),
                "Slab capacity must be greater than 0 bytes."
            );
        }

        if (FlushThresholdBytes <= 0 || FlushThresholdBytes > SlabCapacityBytes)
        {
            ThrowOutOfRange(
                nameof(FlushThresholdBytes),
                "Flush threshold must be greater than 0 and less than or equal to SlabCapacityBytes."
            );
        }

        if (FlushTimeoutMs <= 0)
        {
            ThrowOutOfRange(nameof(FlushTimeoutMs), "Flush timeout must be greater than 0 ms.");
        }

        if (SlabsPerTable is < 2 or > 64 || (SlabsPerTable & (SlabsPerTable - 1)) != 0)
        {
            ThrowOutOfRange(
                nameof(SlabsPerTable),
                "Slabs per table must be a power of 2 between 2 and 64 (e.g. 2, 4, 8, 16)."
            );
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowArgumentNullOrEmpty(string name, string message) =>
        throw new ArgumentException(message, name);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static EndPoint ThrowUnsupportedTransport(ClickHouseTransportType transport) =>
        throw new NotSupportedException(
            $"Transport '{transport}' is not supported. ClickHouse RowBinary HTTP egress requires TCP."
        );

    #endregion
}
