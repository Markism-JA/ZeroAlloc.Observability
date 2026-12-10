using System.Runtime.InteropServices;

namespace Observability.Runtime.Control;

[StructLayout(LayoutKind.Sequential, Pack = 2)]
public readonly struct ReturnRoute(byte driverId, ushort clientToken)
{
    public readonly byte DriverId = driverId;
    public readonly byte Reserved = 0;
    public readonly ushort ClientToken = clientToken;

    public static ReturnRoute Create(byte driverId, ushort clientToken) =>
        new(driverId, clientToken);
}
