using System.Runtime.InteropServices;

namespace Observability.Runtime.Control.Driver;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct SlotEntry
{
    public int IsActive;
    public uint ConsecutiveFailures;
    public ControlDriverSlot Slot;
}
