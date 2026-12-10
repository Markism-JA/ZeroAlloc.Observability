namespace Observability.Core.Egress;

public static class MemDefaults
{
    public const string DefaultSegmentPrefix = "observability_telemetry_node";
    public const uint DefaultExpectedMagic = 0x45475253; // 'EGRS'
    public const uint DefaultExpectedAbiVersion = 1;
}
