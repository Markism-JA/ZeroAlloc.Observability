namespace Observability.Core.Egress.Attributes;

[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = true
)]
public sealed class DriverCustomSlotAttribute(
    DriverCustomSlotIndex slot,
    string name,
    string unit = "",
    string description = ""
) : Attribute
{
    public DriverCustomSlotAttribute(
        int slot,
        string name,
        string unit = "",
        string description = ""
    )
        : this((DriverCustomSlotIndex)slot, name, unit, description) { }

    public DriverCustomSlotIndex Slot { get; } = slot;
    public string Name { get; } = name;
    public string Unit { get; } = unit;
    public string Description { get; } = description;
}
