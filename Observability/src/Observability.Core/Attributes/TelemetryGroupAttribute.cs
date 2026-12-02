namespace Observability.Core.Attributes;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class TelemetryGroupAttribute : Attribute
{
    /// <summary>
    /// Logical group or domain namespace (e.g., "Cluster.Tcp", "World.Sim", "Physics.RigidBody").
    /// Used for schema categorization, ClickHouse table tags, and Grafana dashboard folders.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 32-bit numerical group identifier.
    /// If 0, the Source Generator automatically derives a deterministic 32-bit hash from <see cref="Name"/>.
    /// </summary>
    public uint GroupId { get; set; }

    /// <summary>
    /// Explicit override identifier used to resolve cross-assembly group hash collisions
    /// detected by the Schema Exporter without requiring namespace renames.
    /// </summary>
    public uint OverrideId { get; set; }

    /// <summary>
    /// Auto-hashed constructor: GroupId is derived automatically at compile time by the Source Generator.
    /// </summary>
    public TelemetryGroupAttribute(string name)
    {
        Name = name;
        GroupId = 0;
    }

    /// <summary>
    /// Explicit constructor for manual group numbering or fixed schema contracts.
    /// </summary>
    public TelemetryGroupAttribute(string name, uint groupId)
    {
        Name = name;
        GroupId = groupId;
    }
}
