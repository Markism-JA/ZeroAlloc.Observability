namespace Observability.Core.Egress.Attributes;

[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = false
)]
public sealed class EgressDriverAttribute(ushort driverTypeId, string name, string description = "")
    : Attribute
{
    public ushort DriverTypeId { get; } = driverTypeId;
    public string Name { get; } = name;
    public string Description { get; } = description;
}
