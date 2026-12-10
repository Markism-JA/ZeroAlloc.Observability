namespace Observability.Core.Control;

public static class DiagnosticGateWireOpcode
{
    public const byte SetGlobalLevel = 0x10;
    public const byte SetHighwayLevel = 0x11;
    public const byte ClearOverrides = 0x12;
    public const byte QueryState = 0x13;
}
