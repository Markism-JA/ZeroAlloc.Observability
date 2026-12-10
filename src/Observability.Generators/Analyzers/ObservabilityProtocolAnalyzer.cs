using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Observability.Generators.Diagnostics;

namespace Observability.Generators.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ObservabilityProtocolAnalyzer : DiagnosticAnalyzer
{
    private static readonly Regex _identifierRegex = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.Compiled
    );

    private static readonly ImmutableArray<DiagnosticDescriptor> _supportedDescriptors =
        ImmutableArray.Create(
            ObservabilityDiagnostics.DuplicateTemplateId,
            ObservabilityDiagnostics.DuplicateMetricTypeId,
            ObservabilityDiagnostics.InvalidBitFieldBounds,
            ObservabilityDiagnostics.OverlappingBitFields,
            ObservabilityDiagnostics.UnsupportedType,
            ObservabilityDiagnostics.FloatingPointWidthMismatch,
            ObservabilityDiagnostics.InvalidContainingType,
            ObservabilityDiagnostics.InvalidIdentifier,
            ObservabilityDiagnostics.PayloadTooLarge,
            ObservabilityDiagnostics.MetricStructNotPacked,
            ObservabilityDiagnostics.StructContainsManagedReferences,
            ObservabilityDiagnostics.InvalidBandContextParameter,
            ObservabilityDiagnostics.InvalidReturnTypeForBand,
            ObservabilityDiagnostics.BitFieldOnContextParameter,
            ObservabilityDiagnostics.MetricStructMustBePartial,
            ObservabilityDiagnostics.MetricStructCannotBeGeneric,
            ObservabilityDiagnostics.MetricStructCannotBeNested,
            ObservabilityDiagnostics.PayloadExceedsEnvelopeCapacity,
            ObservabilityDiagnostics.MixedPackingModesForbidden,
            ObservabilityDiagnostics.EventClassCannotBeNested
        );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        _supportedDescriptors;

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            var templateIdMap = new ConcurrentDictionary<uint, (string Name, Location Location)>();
            var metricTypeIdMap =
                new ConcurrentDictionary<uint, (string Name, Location Location)>();

            // -----------------------------------------------------------------
            // 1. EVENT ANALYSIS (Methods)
            // -----------------------------------------------------------------
            compilationContext.RegisterSymbolAction(
                symbolContext =>
                {
                    var method = (IMethodSymbol)symbolContext.Symbol;

                    var eventAttr = method
                        .GetAttributes()
                        .FirstOrDefault(a =>
                            a.AttributeClass?.Name is "TelemetryEventAttribute" or "TelemetryEvent"
                        );

                    if (eventAttr is null)
                        return;

                    var syntaxRef = method.DeclaringSyntaxReferences.FirstOrDefault();
                    var methodSyntax =
                        syntaxRef?.GetSyntax(symbolContext.CancellationToken)
                        as MethodDeclarationSyntax;
                    var location =
                        methodSyntax?.Identifier.GetLocation()
                        ?? method.Locations.FirstOrDefault()
                        ?? Location.None;

                    // OBS007 & OBS027: Containing Class Invariants
                    var containingType = method.ContainingType;
                    if (containingType != null)
                    {
                        // OBS027: Event containing class cannot be nested
                        if (containingType.ContainingType != null)
                        {
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.EventClassCannotBeNested,
                                    location,
                                    containingType.Name
                                )
                            );
                        }

                        // OBS007: Must be static, non-generic, and partial
                        var syntax =
                            containingType.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                            as TypeDeclarationSyntax;
                        bool isPartial =
                            syntax != null
                            && syntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword));

                        if (!containingType.IsStatic || containingType.IsGenericType || !isPartial)
                        {
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.InvalidContainingType,
                                    location,
                                    containingType.Name
                                )
                            );
                        }
                    }

                    // OBS008: Method Name Identifier Check
                    if (!_identifierRegex.IsMatch(method.Name))
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidIdentifier,
                                location,
                                method.Name
                            )
                        );
                    }

                    // OBS014, OBS015, OBS016: Band Context Checks
                    if (method.Parameters.Length == 0)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidBandContextParameter,
                                location,
                                method.Name
                            )
                        );
                        return;
                    }

                    var firstParam = method.Parameters[0];
                    var firstParamSyntax = methodSyntax?.ParameterList.Parameters.FirstOrDefault();
                    var firstParamLoc =
                        firstParamSyntax?.GetLocation()
                        ?? firstParam.Locations.FirstOrDefault()
                        ?? location;

                    string contextTypeName = firstParam.Type.Name;
                    bool isNativeHighway = contextTypeName == "NativeHighwayProbeContext";
                    bool isManagedHighway = contextTypeName == "HighwayProbeContext";
                    bool isNativeOob = contextTypeName == "NativeOutOfBandProbeContext";
                    bool isManagedOob = contextTypeName == "OutOfBandProbeContext";

                    bool isHighway = isNativeHighway || isManagedHighway;
                    bool isOutOfBand = isNativeOob || isManagedOob;
                    bool isNative = isNativeHighway || isNativeOob;

                    if (!isHighway && !isOutOfBand)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidBandContextParameter,
                                firstParamLoc,
                                method.Name
                            )
                        );
                        return;
                    }

                    // OBS016: Context Parameter cannot have [BitField]
                    if (
                        firstParam
                            .GetAttributes()
                            .Any(a => a.AttributeClass?.Name is "BitFieldAttribute" or "BitField")
                    )
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.BitFieldOnContextParameter,
                                firstParamLoc,
                                firstParam.Name,
                                method.Name
                            )
                        );
                    }

                    // OBS014: Enforce 'this in' for unmanaged native structs, 'this' for managed classes
                    bool hasThis =
                        method.IsExtensionMethod
                        || (
                            firstParamSyntax?.Modifiers.Any(m => m.IsKind(SyntaxKind.ThisKeyword))
                            ?? false
                        );
                    bool hasIn =
                        firstParam.RefKind == RefKind.In
                        || (
                            firstParamSyntax?.Modifiers.Any(m => m.IsKind(SyntaxKind.InKeyword))
                            ?? false
                        );

                    bool validModifiers = isNative ? (hasThis && hasIn) : hasThis;

                    if (!validModifiers)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidBandContextParameter,
                                firstParamLoc,
                                method.Name
                            )
                        );
                    }

                    // OBS015: Return Type Invariants
                    var retLoc = methodSyntax?.ReturnType.GetLocation() ?? location;
                    if (isHighway && !method.ReturnsVoid)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidReturnTypeForBand,
                                retLoc,
                                method.Name,
                                "Highway",
                                "void",
                                method.ReturnType.ToDisplayString()
                            )
                        );
                    }
                    else if (
                        isOutOfBand
                        && (
                            method.ReturnsVoid
                            || method.ReturnType.SpecialType != SpecialType.System_Boolean
                        )
                    )
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidReturnTypeForBand,
                                retLoc,
                                method.Name,
                                "OutOfBand",
                                "bool",
                                method.ReturnType.ToDisplayString()
                            )
                        );
                    }

                    // OBS001: Template ID Uniqueness
                    uint effectiveTemplateId = ResolveTemplateId(method, containingType, eventAttr);
                    if (effectiveTemplateId != 0)
                    {
                        string currentMethodName = $"{containingType?.Name}.{method.Name}";
                        if (
                            !templateIdMap.TryAdd(
                                effectiveTemplateId,
                                (currentMethodName, location)
                            )
                        )
                        {
                            var existing = templateIdMap[effectiveTemplateId];
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.DuplicateTemplateId,
                                    location,
                                    currentMethodName,
                                    effectiveTemplateId,
                                    existing.Name
                                )
                            );
                        }
                    }

                    // OBS003, OBS004, OBS005, OBS006, OBS008, OBS022, OBS023: Payload Packing Validation
                    ValidatePayloadPacking(symbolContext, method, methodSyntax, location);
                },
                SymbolKind.Method
            );

            // -----------------------------------------------------------------
            // 2. METRIC ANALYSIS (Structs)
            // -----------------------------------------------------------------
            compilationContext.RegisterSymbolAction(
                symbolContext =>
                {
                    var namedType = (INamedTypeSymbol)symbolContext.Symbol;
                    var metricAttr = namedType
                        .GetAttributes()
                        .FirstOrDefault(a =>
                            a.AttributeClass?.Name
                                is "TelemetryMetricAttribute"
                                    or "TelemetryMetric"
                        );

                    if (metricAttr is null)
                        return;

                    var syntaxRef = namedType.DeclaringSyntaxReferences.FirstOrDefault();
                    var structSyntax =
                        syntaxRef?.GetSyntax(symbolContext.CancellationToken)
                        as StructDeclarationSyntax;
                    var location =
                        structSyntax?.Identifier.GetLocation()
                        ?? namedType.Locations.FirstOrDefault()
                        ?? Location.None;

                    // OBS019: Must be partial
                    bool isPartial =
                        structSyntax != null
                        && structSyntax.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword));
                    if (!isPartial)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.MetricStructMustBePartial,
                                location,
                                namedType.Name
                            )
                        );
                    }

                    // OBS020: Cannot be Generic
                    if (namedType.IsGenericType)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.MetricStructCannotBeGeneric,
                                location,
                                namedType.Name
                            )
                        );
                    }

                    // OBS021: Cannot be Nested
                    if (namedType.ContainingType != null)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.MetricStructCannotBeNested,
                                location,
                                namedType.Name
                            )
                        );
                    }

                    // OBS008: Metric Struct Name Identifier Check
                    if (!_identifierRegex.IsMatch(namedType.Name))
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.InvalidIdentifier,
                                location,
                                namedType.Name
                            )
                        );
                    }

                    // OBS002: MetricTypeId Resolution & Collision Check
                    uint effectiveMetricTypeId = ResolveMetricTypeId(namedType, metricAttr);
                    if (effectiveMetricTypeId != 0)
                    {
                        if (
                            !metricTypeIdMap.TryAdd(
                                effectiveMetricTypeId,
                                (namedType.Name, location)
                            )
                        )
                        {
                            var existing = metricTypeIdMap[effectiveMetricTypeId];
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.DuplicateMetricTypeId,
                                    location,
                                    namedType.Name,
                                    effectiveMetricTypeId,
                                    existing.Name
                                )
                            );
                        }
                    }

                    // OBS011: Sequential Layout with Pack = 1
                    var layoutAttr = namedType
                        .GetAttributes()
                        .FirstOrDefault(a =>
                            a.AttributeClass?.Name is "StructLayoutAttribute" or "StructLayout"
                        );
                    bool isSequential = false;
                    bool isPackOne = false;

                    if (layoutAttr != null && layoutAttr.ConstructorArguments.Length > 0)
                    {
                        var kind = layoutAttr.ConstructorArguments[0].Value;
                        if (kind is int kInt && kInt == (int)LayoutKind.Sequential)
                            isSequential = true;
                        else if (kind is short kShort && kShort == (short)LayoutKind.Sequential)
                            isSequential = true;

                        var packNamed = layoutAttr.NamedArguments.FirstOrDefault(n =>
                            n.Key == "Pack"
                        );
                        if (packNamed.Value.Value is int pInt && pInt == 1)
                            isPackOne = true;
                    }

                    if (!isSequential || !isPackOne)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.MetricStructNotPacked,
                                location,
                                namedType.Name
                            )
                        );
                    }

                    // OBS010 & OBS012: Unmanaged primitives and 64-byte payload limit
                    int totalBytes = 0;
                    foreach (
                        var field in namedType
                            .GetMembers()
                            .OfType<IFieldSymbol>()
                            .Where(f => !f.IsStatic)
                    )
                    {
                        var fLoc = field.Locations.FirstOrDefault() ?? location;

                        // OBS008: Field Name Identifier Check
                        if (!_identifierRegex.IsMatch(field.Name))
                        {
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.InvalidIdentifier,
                                    fLoc,
                                    field.Name
                                )
                            );
                        }

                        if (!IsSupportedType(field.Type, out int fSize))
                        {
                            symbolContext.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.StructContainsManagedReferences,
                                    fLoc,
                                    namedType.Name,
                                    field.Name,
                                    field.Type.ToDisplayString()
                                )
                            );
                        }
                        else
                        {
                            totalBytes += fSize;
                        }
                    }

                    if (totalBytes > 64)
                    {
                        symbolContext.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.PayloadTooLarge,
                                location,
                                namedType.Name,
                                totalBytes
                            )
                        );
                    }
                },
                SymbolKind.NamedType
            );
        });
    }

    private static void ValidatePayloadPacking(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax? methodSyntax,
        Location location
    )
    {
        bool hasManual = false;
        bool hasAuto = false;

        // Skip Context parameter at index 0
        for (int i = 1; i < method.Parameters.Length; i++)
        {
            var param = method.Parameters[i];
            var bitAttr = param
                .GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name is "BitFieldAttribute" or "BitField");

            // Explicit manual mode has 2 constructor arguments: [BitField(offset, width)]
            if (bitAttr != null && bitAttr.ConstructorArguments.Length >= 2)
                hasManual = true;
            else
                hasAuto = true; // Untagged or [BitField(width)]
        }

        if (hasManual && hasAuto)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    ObservabilityDiagnostics.MixedPackingModesForbidden,
                    location,
                    method.Name
                )
            );
        }

        if (hasManual)
        {
            ValidateManualPacking(context, method, methodSyntax, location);
        }
        else
        {
            ValidateSequentialPacking(context, method, methodSyntax, location);
        }
    }

    private static void ValidateManualPacking(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax? methodSyntax,
        Location location
    )
    {
        var arg0Allocs = new List<(byte Offset, byte Width, string Name, Location Loc)>();
        var arg1Allocs = new List<(byte Offset, byte Width, string Name, Location Loc)>();

        for (int i = 1; i < method.Parameters.Length; i++)
        {
            var param = method.Parameters[i];
            var pSyntax = methodSyntax?.ParameterList.Parameters[i];
            var pLoc = pSyntax?.GetLocation() ?? param.Locations.FirstOrDefault() ?? location;

            // OBS008: Parameter Name Identifier Check
            if (!_identifierRegex.IsMatch(param.Name))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(ObservabilityDiagnostics.InvalidIdentifier, pLoc, param.Name)
                );
            }

            if (!IsSupportedType(param.Type, out int typeSize))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.UnsupportedType,
                        pLoc,
                        param.Type.ToDisplayString(),
                        param.Name
                    )
                );
                continue;
            }

            byte nativeWidth = (byte)(
                param.Type.SpecialType == SpecialType.System_Boolean ? 1 : typeSize * 8
            );

            var bitAttr = param
                .GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name is "BitFieldAttribute" or "BitField");

            if (bitAttr == null || bitAttr.ConstructorArguments.Length < 2)
                continue;

            byte offset = Convert.ToByte(bitAttr.ConstructorArguments[0].Value);
            byte width = Convert.ToByte(bitAttr.ConstructorArguments[1].Value);
            byte argIndex = 0;

            foreach (var named in bitAttr.NamedArguments)
            {
                if (named.Key == "ArgIndex" && named.Value.Value != null)
                    argIndex = Convert.ToByte(named.Value.Value);
            }

            if (
                argIndex > 1
                || width == 0
                || width > 64
                || offset >= 64
                || (width > (64 - offset))
                || width > nativeWidth
            )
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.InvalidBitFieldBounds,
                        pLoc,
                        param.Name,
                        offset,
                        width,
                        argIndex
                    )
                );
                continue;
            }

            if (param.Type.SpecialType == SpecialType.System_Single && width != 32)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.FloatingPointWidthMismatch,
                        pLoc,
                        param.Name,
                        "float",
                        32,
                        width
                    )
                );
            }
            else if (param.Type.SpecialType == SpecialType.System_Double && width != 64)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.FloatingPointWidthMismatch,
                        pLoc,
                        param.Name,
                        "double",
                        64,
                        width
                    )
                );
            }

            var target = argIndex == 0 ? arg0Allocs : arg1Allocs;
            target.Add((offset, width, param.Name, pLoc));
        }

        CheckOverlaps(context, arg0Allocs, 0);
        CheckOverlaps(context, arg1Allocs, 1);
    }

    private static void ValidateSequentialPacking(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax? methodSyntax,
        Location location
    )
    {
        byte currentArg = 0;
        byte currentOffset = 0;

        for (int i = 1; i < method.Parameters.Length; i++)
        {
            var param = method.Parameters[i];
            var pSyntax = methodSyntax?.ParameterList.Parameters[i];
            var pLoc = pSyntax?.GetLocation() ?? param.Locations.FirstOrDefault() ?? location;

            // OBS008: Parameter Name Identifier Check
            if (!_identifierRegex.IsMatch(param.Name))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(ObservabilityDiagnostics.InvalidIdentifier, pLoc, param.Name)
                );
            }

            if (!IsSupportedType(param.Type, out int typeSize))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.UnsupportedType,
                        pLoc,
                        param.Type.ToDisplayString(),
                        param.Name
                    )
                );
                continue;
            }

            byte nativeWidth = (byte)(
                param.Type.SpecialType == SpecialType.System_Boolean ? 1 : typeSize * 8
            );
            byte width = nativeWidth;

            var bitAttr = param
                .GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name is "BitFieldAttribute" or "BitField");

            // Mode A: Explicit width constraint via [BitField(width)]
            if (bitAttr != null && bitAttr.ConstructorArguments.Length == 1)
            {
                byte requestedWidth = Convert.ToByte(bitAttr.ConstructorArguments[0].Value);

                if (requestedWidth == 0 || requestedWidth > nativeWidth)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            ObservabilityDiagnostics.InvalidBitFieldBounds,
                            pLoc,
                            param.Name,
                            currentOffset,
                            requestedWidth,
                            currentArg
                        )
                    );
                    continue;
                }

                if (param.Type.SpecialType == SpecialType.System_Single && requestedWidth != 32)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            ObservabilityDiagnostics.FloatingPointWidthMismatch,
                            pLoc,
                            param.Name,
                            "float",
                            32,
                            requestedWidth
                        )
                    );
                }
                else if (
                    param.Type.SpecialType == SpecialType.System_Double
                    && requestedWidth != 64
                )
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            ObservabilityDiagnostics.FloatingPointWidthMismatch,
                            pLoc,
                            param.Name,
                            "double",
                            64,
                            requestedWidth
                        )
                    );
                }

                width = requestedWidth;
            }

            // Clean Rollover Rule: If it doesn't fit in remaining Arg0, roll over to Arg1 offset 0
            if (currentArg == 0 && (currentOffset + width > 64))
            {
                currentArg = 1;
                currentOffset = 0;
            }

            // Capacity Check: If it doesn't fit in Arg1, 128-bit envelope is exceeded
            if (currentArg == 1 && (currentOffset + width > 64))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.PayloadExceedsEnvelopeCapacity,
                        pLoc,
                        method.Name,
                        64 + currentOffset + width
                    )
                );
                continue;
            }

            currentOffset += width;
        }
    }

    private static void CheckOverlaps(
        SymbolAnalysisContext context,
        List<(byte Offset, byte Width, string Name, Location Loc)> allocs,
        byte argIndex
    )
    {
        allocs.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        for (int i = 0; i < allocs.Count - 1; i++)
        {
            var cur = allocs[i];
            var next = allocs[i + 1];

            if (cur.Offset + cur.Width > next.Offset)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.OverlappingBitFields,
                        next.Loc,
                        cur.Name,
                        cur.Offset,
                        cur.Offset + cur.Width - 1,
                        next.Name,
                        next.Offset,
                        next.Offset + next.Width - 1,
                        argIndex
                    )
                );
            }
        }
    }

    private static bool IsSupportedType(ITypeSymbol type, out int size)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
                size = 1;
                return true;
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
                size = 2;
                return true;
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Single:
                size = 4;
                return true;
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Double:
                size = 8;
                return true;
            default:
                if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol enumSymbol)
                    return IsSupportedType(enumSymbol.EnumUnderlyingType!, out size);
                size = 0;
                return false;
        }
    }

    private static uint ResolveTemplateId(
        IMethodSymbol method,
        INamedTypeSymbol? containingType,
        AttributeData eventAttr
    )
    {
        uint explicitId = 0;
        uint overrideId = 0;

        if (eventAttr.ConstructorArguments.Length > 0)
        {
            var arg0 = eventAttr.ConstructorArguments[0];
            if (arg0.Value is byte or ushort or uint or int && arg0.Type?.Name != "DiagnosticLevel")
            {
                explicitId = Convert.ToUInt32(arg0.Value);
            }
        }

        foreach (var named in eventAttr.NamedArguments)
        {
            if (named.Key == "OverrideId" && named.Value.Value != null)
                overrideId = Convert.ToUInt32(named.Value.Value);
        }

        if (overrideId != 0)
            return overrideId;
        if (explicitId != 0)
            return explicitId;

        string groupName = containingType?.Name ?? "Global";
        var groupAttr = containingType
            ?.GetAttributes()
            .FirstOrDefault(a =>
                a.AttributeClass?.Name is "TelemetryGroupAttribute" or "TelemetryGroup"
            );

        if (
            groupAttr != null
            && groupAttr.ConstructorArguments.Length > 0
            && groupAttr.ConstructorArguments[0].Value is string gn
            && !string.IsNullOrWhiteSpace(gn)
        )
        {
            groupName = gn;
        }

        return TelemetryHasher.Hash32($"{groupName}.{method.Name}");
    }

    private static uint ResolveMetricTypeId(INamedTypeSymbol namedType, AttributeData metricAttr)
    {
        uint explicitId = 0;
        uint overrideId = 0;
        string tableName = namedType.Name.ToLowerInvariant();

        if (
            metricAttr.ConstructorArguments.Length == 1
            && metricAttr.ConstructorArguments[0].Value is string tbl
        )
        {
            tableName = tbl;
        }
        else if (metricAttr.ConstructorArguments.Length >= 2)
        {
            explicitId = Convert.ToUInt32(metricAttr.ConstructorArguments[0].Value);
            tableName = metricAttr.ConstructorArguments[1].Value?.ToString() ?? tableName;
        }

        foreach (var named in metricAttr.NamedArguments)
        {
            if (named.Key == "OverrideId" && named.Value.Value != null)
                overrideId = Convert.ToUInt32(named.Value.Value);
            else if (named.Key == "TableName" && named.Value.Value is string t)
                tableName = t;
        }

        if (overrideId != 0)
            return overrideId;
        if (explicitId != 0)
            return explicitId;
        return TelemetryHasher.Hash32(tableName);
    }
}
