using Observability.Generators.Diagnostics;

namespace Observability.Generators.Models;

public readonly record struct EventDefinitionModel(
    string ContainingNamespace,
    string ContainingClass,
    string MethodName,
    uint EffectiveTemplateId,
    byte Level,
    string RawFormat,
    string GroupName,
    uint GroupId,
    EquatableArray<BitFieldModel> Parameters,
    EquatableArray<DiagnosticInfo> Diagnostics,
    ProbeBandKind BandKind,
    string ContextParameterName,
    string ReturnType,
    bool IsExtensionMethod,
    string MethodAccessibility = "public",
    string ClassAccessibility = "public",
    EquatableArray<string> ClassHierarchy = default,
    string ContextTypeName = ""
);
