namespace Observability.Reader.Client;

public readonly record struct NodePartitionReport(
    string Tag,
    nuint Offset,
    nuint Length,
    uint Alignment,
    nuint Capacity
);

public readonly record struct NodeInspectionReport(
    ushort NodeId,
    uint Magic,
    uint AbiVersion,
    nuint TotalByteLength,
    long CreatedTimestampTicks,
    long HeartbeatTicks,
    bool IsActive,
    uint ActiveRings,
    NodePartitionReport[] Partitions
);
