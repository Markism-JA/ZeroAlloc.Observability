using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Client.Events;

namespace Observability.Client.Sinks;

/// <summary>
/// Unmanaged C-ABI function pointer table (VTable) defining synchronous callback hooks for a client sink driver.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public unsafe struct ClientSinkVTable(
    delegate* <void*, ClientEventWireHeader*, byte*, int, int> pushFrame,
    delegate* <void*, int> flush = null,
    delegate* <void*, int> start = null,
    delegate* <void*, void> stop = null
)
{
    public const int Success = 0;

    /// <summary>
    /// Pushes a single variable-length UTF-8 event frame to the sink.
    /// Parameters: (void* context, ClientEventWireHeader* header, byte* utf8Payload, int payloadLength)
    /// Returns 0 on success; non-zero records a failure.
    /// </summary>
    public delegate* <void*, ClientEventWireHeader*, byte*, int, int> PushFrame = pushFrame;

    /// <summary>
    /// Prompts the driver to flush staging buffers or OS file handles.
    /// </summary>
    public delegate* <void*, int> Flush = flush;

    /// <summary>
    /// Optional lifecycle startup hook.
    /// </summary>
    public delegate* <void*, int> Start = start;

    /// <summary>
    /// Optional lifecycle shutdown hook.
    /// </summary>
    public delegate* <void*, void> Stop = stop;

    public static ClientSinkVTable Empty => default;
}
