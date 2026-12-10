using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Platform.Time;

namespace Observability.Probe.Primitives;

[StructLayout(LayoutKind.Explicit, Size = 128)]
public unsafe struct DiagnosticGate
{
    public const byte OutOfBandHighway = ProbeHighways.OutOfBand;

    #region Cache Line 0: Filtering & Diagnostics Control Plane (Bytes 0-63)

    [FieldOffset(0)]
    public byte GlobalLevel;

    [FieldOffset(1)]
    public byte HasOverrides;

    [FieldOffset(2)]
    public fixed byte HighwayLevels[ProbeHighways.PinnedHighwayCapacity];

    #endregion

    #region Cache Line 1: Unified Platform Time Block (Bytes 64-127)

    [FieldOffset(64)]
    public PlatformClockBlock Clock;

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsEnabled(DiagnosticLevel level, byte highwayId)
    {
        byte requested = (byte)level;

        // Fast path: 0 overrides configured across node (~0.5ns, 1 cache read)
        if (HasOverrides == 0)
        {
            return requested <= GlobalLevel;
        }

        // Slow path: Highway specific check
        byte threshold =
            (highwayId < 62 && HighwayLevels[highwayId] != 0)
                ? HighwayLevels[highwayId]
                : GlobalLevel;

        return requested <= threshold;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetGlobalLevel(DiagnosticLevel level)
    {
        fixed (byte* ptr = &GlobalLevel)
        {
            Volatile.Write(ref *ptr, (byte)level);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetHighwayLevel(byte highwayId, DiagnosticLevel level)
    {
        if (highwayId < 62)
        {
            HighwayLevels[highwayId] = (byte)level;

            fixed (byte* flagPtr = &HasOverrides)
            {
                Volatile.Write(ref *flagPtr, 1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearOverrides()
    {
        fixed (byte* ptr = HighwayLevels)
        {
            Unsafe.InitBlockUnaligned(ptr, 0, 62);
        }

        fixed (byte* flagPtr = &HasOverrides)
        {
            Volatile.Write(ref *flagPtr, 0);
        }
    }
}
