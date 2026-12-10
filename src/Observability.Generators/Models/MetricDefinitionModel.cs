using Observability.Generators.Diagnostics;

namespace Observability.Generators.Models;

public readonly record struct MetricDefinitionModel(
    string Namespace,
    string StructName,
    uint MetricTypeId,
    string TableName,
    int TotalSizeBytes,
    EquatableArray<MetricFieldModel> Fields,
    EquatableArray<DiagnosticInfo> Diagnostics
);
