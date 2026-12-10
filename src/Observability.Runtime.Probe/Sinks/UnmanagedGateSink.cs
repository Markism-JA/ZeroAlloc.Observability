using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Probe.Primitives;

namespace Observability.Runtime.Probe.Sinks;

/// <summary>
/// Function pointer-based unmanaged C-ABI sink for <see cref="DiagnosticGate"/> state change notifications.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedGateSink(
    delegate* <ushort, DiagnosticLevel, void*, void> onGlobalChanged,
    delegate* <ushort, byte, DiagnosticLevel, void*, void> onHighwayChanged,
    delegate* <ushort, void*, void> onOverridesCleared,
    void* context
)
{
    public readonly delegate* <ushort, DiagnosticLevel, void*, void> OnGlobalChanged =
        onGlobalChanged;
    public readonly delegate* <ushort, byte, DiagnosticLevel, void*, void> OnHighwayChanged =
        onHighwayChanged;
    public readonly delegate* <ushort, void*, void> OnOverridesCleared = onOverridesCleared;
    public readonly void* Context = context;
}
