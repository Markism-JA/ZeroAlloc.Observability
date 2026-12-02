namespace Observability.Core.Egress.Attributes;

[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = true
)]
public sealed class DriverErrorAttribute(int errorCode, string name, string description = "")
    : Attribute
{
    public int ErrorCode { get; } = errorCode;
    public string Name { get; } = name;
    public string Description { get; } = description;
}
