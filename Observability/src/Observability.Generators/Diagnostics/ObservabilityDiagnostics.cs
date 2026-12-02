using Microsoft.CodeAnalysis;

namespace Observability.Generators.Diagnostics;

public static class ObservabilityDiagnostics
{
    private const string _category = "Observability.Protocol";

    public static readonly DiagnosticDescriptor DuplicateTemplateId = new(
        id: "OBS001",
        title: "Duplicate Event TemplateId",
        messageFormat: "Event '{0}' defines EffectiveTemplateId '0x{1:X8}', which conflicts with '{2}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DuplicateMetricTypeId = new(
        id: "OBS002",
        title: "Duplicate MetricTypeId",
        messageFormat: "Metric '{0}' defines MetricTypeId '0x{1:X8}', which conflicts with '{2}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidBitFieldBounds = new(
        id: "OBS003",
        title: "Invalid BitField Bounds",
        messageFormat: "Parameter '{0}' has invalid bounds (Offset: {1}, Width: {2}, ArgIndex: {3}). Offset + Width must be <= 64 and ArgIndex must be 0 or 1.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor OverlappingBitFields = new(
        id: "OBS004",
        title: "Overlapping BitField Allocation",
        messageFormat: "BitField '{0}' (Range: [{1}..{2}]) overlaps with '{3}' (Range: [{4}..{5}]) in Arg{6}",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor UnsupportedType = new(
        id: "OBS005",
        title: "Unsupported Protocol Type",
        messageFormat: "Type '{0}' on '{1}' is not supported. Only fixed-width primitives (bool, integers, enums, float, double) are permitted.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FloatingPointWidthMismatch = new(
        id: "OBS006",
        title: "Floating Point Width Mismatch",
        messageFormat: "Floating point parameter '{0}' ({1}) must have Width {2}, but declared Width is {3}",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidContainingType = new(
        id: "OBS007",
        title: "Invalid Telemetry Containing Type",
        messageFormat: "Telemetry class '{0}' and all its enclosing classes must be static, non-generic partial classes",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidIdentifier = new(
        id: "OBS008",
        title: "Invalid Identifier Name",
        messageFormat: "Identifier '{0}' contains invalid characters. Names must match '^[A-Za-z_][A-Za-z0-9_]*$'.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidFormatPlaceholder = new(
        id: "OBS009",
        title: "Invalid Format String Placeholder",
        messageFormat: "Format placeholder '{{{0}}}' in event '{1}' does not match any method parameter",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor PayloadTooLarge = new(
        id: "OBS010",
        title: "Metric Payload Exceeds Cache Line Capacity",
        messageFormat: "Metric struct '{0}' size ({1}B) exceeds the 64-byte Cache Line 1 data plane capacity",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MetricStructNotPacked = new(
        id: "OBS011",
        title: "Metric Struct Must Have Pack = 1",
        messageFormat: "Metric struct '{0}' must be decorated with [StructLayout(LayoutKind.Sequential, Pack = 1)]. Unaligned padding corrupts ClickHouse RowBinary deserialization.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor StructContainsManagedReferences = new(
        id: "OBS012",
        title: "Metric Struct Must Be Unmanaged",
        messageFormat: "Metric struct '{0}' contains non-unmanaged field '{1}' of type '{2}'. Only blittable unmanaged primitives are valid for RowBinary wire serialization.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ReservedClickHouseKeyword = new(
        id: "OBS013",
        title: "Identifier Uses ClickHouse Keyword",
        messageFormat: "Identifier '{0}' matches a ClickHouse keyword. While escaped with backticks in generated DDL, choosing an alternative name is recommended.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidBandContextParameter = new(
        id: "OBS014",
        title: "Invalid Band Context Parameter",
        messageFormat: "The first parameter of event method '{0}' must be an extension parameter ('this' for managed contexts, 'this in' for native contexts) and must be 'HighwayProbeContext', 'NativeHighwayProbeContext', 'OutOfBandProbeContext', or 'NativeOutOfBandProbeContext'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor InvalidReturnTypeForBand = new(
        id: "OBS015",
        title: "Invalid Return Type for Band",
        messageFormat: "Event method '{0}' on band '{1}' must return '{2}', but returns '{3}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BitFieldOnContextParameter = new(
        id: "OBS016",
        title: "BitField Attribute Forbidden On Context Parameter",
        messageFormat: "Context parameter '{0}' in event '{1}' cannot be decorated with [BitField]",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DuplicateDriverTypeId = new(
        id: "OBS017",
        title: "Duplicate DriverTypeId",
        messageFormat: "Driver '{0}' defines DriverTypeId '0x{1:X4}', which conflicts with '{2}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DuplicateDriverSlotIndex = new(
        id: "OBS018",
        title: "Duplicate Driver Custom Slot Index",
        messageFormat: "Driver '{0}' defines duplicate custom slot index '{1}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MetricStructMustBePartial = new(
        id: "OBS019",
        title: "Metric Struct Must Be Partial",
        messageFormat: "Metric struct '{0}' is annotated with [TelemetryMetric] and must be declared with the 'partial' modifier to allow compile-time code generation",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MetricStructCannotBeGeneric = new(
        id: "OBS020",
        title: "Metric Struct Cannot Be Generic",
        messageFormat: "Metric struct '{0}' cannot be generic because telemetry metric slots require static memory layouts",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MetricStructCannotBeNested = new(
        id: "OBS021",
        title: "Metric Struct Cannot Be Nested",
        messageFormat: "Metric struct '{0}' must be declared as a top-level struct to ensure clean schema projection",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor PayloadExceedsEnvelopeCapacity = new(
        id: "OBS022",
        title: "Event Payload Exceeds Envelope Capacity",
        messageFormat: "Event '{0}' payload exceeds the 128-bit capacity of Arg0 and Arg1 (attempted to allocate {1} bits)",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MixedPackingModesForbidden = new(
        id: "OBS023",
        title: "Mixed Packing Modes Forbidden",
        messageFormat: "Event '{0}' mixes explicit [BitField(offset, width)] attributes with automatic parameters. An event must use either all explicit bitfields or all automatic packing.",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor UnreferencedBitFieldInFormat = new(
        id: "OBS024",
        title: "Unreferenced Parameter In Format String",
        messageFormat: "Parameter '{0}' in event '{1}' is packed into telemetry payload but omitted from format template '{2}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor IncompatibleFormatSpecifier = new(
        id: "OBS025",
        title: "Incompatible Format Specifier",
        messageFormat: "Format specifier ':{0}' is incompatible with parameter '{1}' of type '{2}'",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor MalformedBooleanToggleSpecifier = new(
        id: "OBS026",
        title: "Malformed Boolean Toggle Specifier",
        messageFormat: "Boolean toggle specifier ':{0}' on parameter '{1}' must have exactly two non-empty branches separated by '/' (e.g. {{flag:on/off}}).",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor EventClassCannotBeNested = new(
        id: "OBS027",
        title: "Telemetry event class cannot be nested",
        messageFormat: "Telemetry event class '{0}' cannot be nested; C# requires extension methods to be declared in top-level static classes",
        category: _category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor DuplicateDriverErrorCode = new(
        id: "OBS0034",
        title: "Duplicate Driver Error Code",
        messageFormat: "Driver '{0}' defines duplicate error code '{1}'",
        category: "Observability.Egress",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
