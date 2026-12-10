using Observability.Generators.Diagnostics;

namespace Observability.Generators.Models;

public sealed record DriverDefinitionModel(
    string ContainingNamespace,
    string ContainingClass,
    ushort DriverTypeId,
    string Name,
    string Description,
    EquatableArray<DriverSlotModel> Slots,
    EquatableArray<DriverErrorModel> Errors,
    EquatableArray<DiagnosticInfo> Diagnostics
);
