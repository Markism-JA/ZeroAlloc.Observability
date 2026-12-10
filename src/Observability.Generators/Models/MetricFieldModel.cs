namespace Observability.Generators.Models;

public readonly record struct MetricFieldModel(
    string FieldName,
    TelemetryTypeDescriptor TypeDescriptor,
    int OffsetBytes
);
