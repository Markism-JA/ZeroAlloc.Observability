namespace Observability.Generators.Models;

public readonly record struct DriverSlotModel(
    byte SlotIndex,
    string Name,
    string Unit,
    string Description
);
