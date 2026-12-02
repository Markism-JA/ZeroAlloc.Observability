using System.Runtime.InteropServices;
using Observability.Runtime.Control.Driver;

namespace Observability.Runtime.Control.Router;

[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct ControlAckContext
{
    [FieldOffset(0)]
    public SlotEntry* Slots;

    [FieldOffset(8)]
    public int MaxDrivers;

    [FieldOffset(12)]
    public int IsActive; // 1 = Active, 0 = Disposed

    [FieldOffset(16)]
    public int ActiveOperations; // In-flight FastEmitAck callers

    [FieldOffset(20)]
    public int RefCount; // Atomic lifecycle counter
}
