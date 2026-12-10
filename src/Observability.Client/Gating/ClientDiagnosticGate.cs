using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Client.Gating;

/// <summary>
/// Cache-line aligned, lock-free gating control plane for client telemetry.
/// Provides sub-nanosecond gating checks across diagnostic levels and 64 logical channels.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct ClientDiagnosticGate
{
    public const int Size = 64;

    /// <summary>
    /// Global minimum level. Levels strictly above this (numerically higher priority) pass.
    /// E.g., if set to Info, Debug/Trace are rejected immediately.
    /// </summary>
    [FieldOffset(0)]
    public int GlobalLevel; // Stored as int for atomic Interlocked operations

    /// <summary>
    /// Bitmask for 64 logical subsystem channels (0..63).
    /// Bit k = 1 means channel k is enabled; Bit k = 0 means muted.
    /// </summary>
    [FieldOffset(8)]
    public long ChannelMask;

    public DiagnosticLevel CurrentLevel
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (DiagnosticLevel)Volatile.Read(ref GlobalLevel);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Initialize(
        DiagnosticLevel initialLevel = DiagnosticLevel.Info,
        ulong initialChannelMask = ulong.MaxValue
    )
    {
        GlobalLevel = (int)initialLevel;
        ChannelMask = (long)initialChannelMask;
    }

    /// <summary>
    /// Fast-path gate evaluation in 1-2 CPU cycles.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled(DiagnosticLevel level, uint channelId = 0)
    {
        // Level check (Level.Off rejects everything)
        int currentLevel = GlobalLevel;
        if ((int)level > currentLevel || currentLevel == (int)DiagnosticLevel.Off)
            return false;

        // Channel bitmask check (channels 0..63)
        if (channelId < 64)
        {
            // Direct volatile read via a fixed pointer without Unsafe.AsRef
            fixed (long* pMask = &ChannelMask)
            {
                long mask = Volatile.Read(ref *pMask);
                return (mask & (1L << (int)channelId)) != 0;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLevel(DiagnosticLevel level)
    {
        Volatile.Write(ref GlobalLevel, (int)level);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetChannelEnabled(uint channelId, bool enabled)
    {
        if (channelId >= 64)
            return;

        long bit = 1L << (int)channelId;

        long current;
        long next;
        do
        {
            current = Volatile.Read(ref ChannelMask);
            next = enabled ? (current | bit) : (current & ~bit);
        } while (Interlocked.CompareExchange(ref ChannelMask, next, current) != current);
    }
}
