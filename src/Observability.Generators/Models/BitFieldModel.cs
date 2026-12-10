namespace Observability.Generators.Models;

public readonly record struct BitFieldModel(
    string ParameterName,
    TelemetryTypeDescriptor TypeDescriptor,
    byte ArgIndex,
    byte Offset,
    byte Width,
    string ColumnName,
    bool IsEnum = false,
    bool IsFlags = false,
    EquatableArray<EnumMemberModel> EnumMembers = default
);
