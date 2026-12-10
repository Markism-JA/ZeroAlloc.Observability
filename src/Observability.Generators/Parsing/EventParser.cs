using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Observability.Generators.Diagnostics;
using Observability.Generators.Models;

namespace Observability.Generators.Parsing;

public static class EventParser
{
    private static readonly Regex IdentifierRegex = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.Compiled
    );

    private static readonly Regex FormatTokenRegex = new(
        @"(?<!\{)\{([A-Za-z_][A-Za-z0-9_]*)(?::[^}]+)?\}(?!\})",
        RegexOptions.Compiled
    );

    public static EventDefinitionModel? Parse(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken ct
    )
    {
        if (ctx.TargetSymbol is not IMethodSymbol methodSymbol)
            return null;

        var location = ctx.TargetNode.GetLocation();
        var diagnostics = new List<DiagnosticInfo>();

        var containingType = methodSymbol.ContainingType;

        // OBS027: Event containing class cannot be nested (CS1109 forbids extension methods in nested classes)
        if (containingType.ContainingType != null)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.EventClassCannotBeNested,
                    location,
                    containingType.Name
                )
            );
        }

        // OBS007: Containing class must be static and non-generic
        if (!containingType.IsStatic || containingType.IsGenericType)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.InvalidContainingType,
                    location,
                    containingType.Name
                )
            );
        }

        string methodAccessibility = GetAccessibilityKeyword(methodSymbol.DeclaredAccessibility);
        string classAccessibility = GetAccessibilityKeyword(containingType.DeclaredAccessibility);

        if (diagnostics.Count > 0)
        {
            return new EventDefinitionModel(
                containingType.ContainingNamespace.ToDisplayString(),
                containingType.Name,
                methodSymbol.Name,
                0,
                0,
                "",
                "",
                0,
                EquatableArray<BitFieldModel>.Empty,
                diagnostics.ToEquatableArray(),
                ProbeBandKind.None,
                "ctx",
                "void",
                false,
                methodAccessibility,
                classAccessibility,
                new EquatableArray<string>([containingType.Name]),
                ""
            );
        }

        ct.ThrowIfCancellationRequested();

        AttributeData? eventAttr = ctx.Attributes.FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString()
                == "Observability.Core.Attributes.TelemetryEventAttribute"
            || a.AttributeClass?.Name is "TelemetryEventAttribute" or "TelemetryEvent"
        );

        if (eventAttr == null)
            return null;

        uint explicitTemplateId = 0;
        uint overrideId = 0;
        byte level = 4; // DiagnosticLevel.Info
        string rawFormat = "";

        if (eventAttr.ConstructorArguments.Length > 0)
        {
            var firstArg = eventAttr.ConstructorArguments[0];
            if (firstArg.Value is string fmt)
            {
                rawFormat = fmt;
            }
            else if (firstArg.Value is byte or ushort or uint or int)
            {
                if (
                    firstArg.Type?.Name == "DiagnosticLevel"
                    || firstArg.Type?.ToDisplayString() == "Observability.Core.DiagnosticLevel"
                )
                {
                    level = Convert.ToByte(firstArg.Value);
                }
                else
                {
                    explicitTemplateId = Convert.ToUInt32(firstArg.Value);
                }
            }

            for (int i = 1; i < eventAttr.ConstructorArguments.Length; i++)
            {
                var arg = eventAttr.ConstructorArguments[i];
                if (arg.Value is string s)
                {
                    rawFormat = s;
                }
                else if (
                    arg.Type?.Name == "DiagnosticLevel"
                    || arg.Type?.ToDisplayString() == "Observability.Core.DiagnosticLevel"
                )
                {
                    level = Convert.ToByte(arg.Value);
                }
            }
        }

        foreach (var named in eventAttr.NamedArguments)
        {
            if (named.Key == "Level" && named.Value.Value != null)
                level = Convert.ToByte(named.Value.Value);
            else if (named.Key == "Format" && named.Value.Value is string s)
                rawFormat = s;
            else if (named.Key == "OverrideId" && named.Value.Value != null)
                overrideId = Convert.ToUInt32(named.Value.Value);
        }

        string groupName = containingType.Name;
        uint groupId = 0;
        uint groupOverrideId = 0;

        foreach (var attr in containingType.GetAttributes())
        {
            if (
                attr.AttributeClass?.ToDisplayString()
                    == "Observability.Core.Attributes.TelemetryGroupAttribute"
                || attr.AttributeClass?.Name is "TelemetryGroupAttribute" or "TelemetryGroup"
            )
            {
                if (
                    attr.ConstructorArguments.Length > 0
                    && attr.ConstructorArguments[0].Value is string gn
                    && !string.IsNullOrWhiteSpace(gn)
                )
                    groupName = gn;

                if (
                    attr.ConstructorArguments.Length > 1
                    && attr.ConstructorArguments[1].Value != null
                )
                    groupId = Convert.ToUInt32(attr.ConstructorArguments[1].Value);

                foreach (var named in attr.NamedArguments)
                {
                    if (named.Key == "GroupId" && named.Value.Value != null)
                        groupId = Convert.ToUInt32(named.Value.Value);
                    else if (named.Key == "OverrideId" && named.Value.Value != null)
                        groupOverrideId = Convert.ToUInt32(named.Value.Value);
                    else if (
                        named.Key == "Name"
                        && named.Value.Value is string n
                        && !string.IsNullOrWhiteSpace(n)
                    )
                        groupName = n;
                }
                break;
            }
        }

        uint effectiveGroupId =
            groupOverrideId != 0
                ? groupOverrideId
                : (groupId != 0 ? groupId : TelemetryHasher.Hash32(groupName));

        uint effectiveTemplateId =
            overrideId != 0
                ? overrideId
                : (
                    explicitTemplateId != 0
                        ? explicitTemplateId
                        : TelemetryHasher.Hash32($"{groupName}.{methodSymbol.Name}")
                );

        var bandKind = ProbeBandKind.None;
        string contextParamName = "ctx";
        string contextTypeName = "";
        bool isExtension = false;
        int payloadStartIndex = 0;

        var methodSyntax = ctx.TargetNode as MethodDeclarationSyntax;

        if (methodSymbol.Parameters.Length > 0)
        {
            var firstParam = methodSymbol.Parameters[0];
            string typeName = firstParam.Type.Name;
            string syntaxTypeText =
                methodSyntax?.ParameterList.Parameters.Count > 0
                    ? methodSyntax.ParameterList.Parameters[0].Type?.ToString() ?? ""
                    : "";

            bool isNativeHighway =
                typeName == "NativeHighwayProbeContext"
                || syntaxTypeText.Contains("NativeHighwayProbeContext");
            bool isManagedHighway =
                typeName == "HighwayProbeContext"
                || (syntaxTypeText.Contains("HighwayProbeContext") && !isNativeHighway);

            bool isNativeOob =
                typeName == "NativeOutOfBandProbeContext"
                || syntaxTypeText.Contains("NativeOutOfBandProbeContext");
            bool isManagedOob =
                typeName == "OutOfBandProbeContext"
                || (syntaxTypeText.Contains("OutOfBandProbeContext") && !isNativeOob);

            bool isHighway = isNativeHighway || isManagedHighway;
            bool isOutOfBand = isNativeOob || isManagedOob;
            bool isNativeContext = isNativeHighway || isNativeOob;

            if (isHighway || isOutOfBand)
            {
                bandKind = isHighway ? ProbeBandKind.Highway : ProbeBandKind.OutOfBand;
                contextParamName = firstParam.Name;
                contextTypeName = typeName;
                payloadStartIndex = 1;

                bool hasBitField = firstParam
                    .GetAttributes()
                    .Any(a =>
                        a.AttributeClass?.ToDisplayString()
                            == "Observability.Core.Attributes.BitFieldAttribute"
                        || a.AttributeClass?.Name is "BitFieldAttribute" or "BitField"
                    );

                if (hasBitField)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.BitFieldOnContextParameter,
                            firstParam.Locations[0],
                            firstParam.Name,
                            methodSymbol.Name
                        )
                    );
                }

                bool hasThis =
                    methodSymbol.IsExtensionMethod
                    || (
                        methodSyntax?.ParameterList.Parameters.Count > 0
                        && methodSyntax
                            .ParameterList.Parameters[0]
                            .Modifiers.Any(m => m.IsKind(SyntaxKind.ThisKeyword))
                    );

                bool hasIn =
                    firstParam.RefKind == RefKind.In
                    || (
                        methodSyntax?.ParameterList.Parameters.Count > 0
                        && methodSyntax
                            .ParameterList.Parameters[0]
                            .Modifiers.Any(m => m.IsKind(SyntaxKind.InKeyword))
                    );

                // Native structs REQUIRE 'this in'. Managed classes REQUIRE 'this'.
                bool validModifiers = isNativeContext ? (hasThis && hasIn) : hasThis;

                if (!validModifiers)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.InvalidBandContextParameter,
                            firstParam.Locations[0],
                            firstParam.Name,
                            methodSymbol.Name
                        )
                    );
                }
                else
                {
                    isExtension = true;
                }

                if (bandKind == ProbeBandKind.Highway && !methodSymbol.ReturnsVoid)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.InvalidReturnTypeForBand,
                            location,
                            methodSymbol.Name,
                            "Highway",
                            "void",
                            methodSymbol.ReturnType.ToDisplayString()
                        )
                    );
                }
                else if (
                    bandKind == ProbeBandKind.OutOfBand
                    && (
                        methodSymbol.ReturnsVoid
                        || methodSymbol.ReturnType.SpecialType != SpecialType.System_Boolean
                    )
                )
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.InvalidReturnTypeForBand,
                            location,
                            methodSymbol.Name,
                            "OutOfBand",
                            "bool",
                            methodSymbol.ReturnType.ToDisplayString()
                        )
                    );
                }
            }
        }

        string returnType = methodSymbol.ReturnsVoid
            ? "void"
            : (
                methodSymbol.ReturnType.SpecialType == SpecialType.System_Boolean
                    ? "bool"
                    : methodSymbol.ReturnType.ToDisplayString()
            );

        var parameters = new List<BitFieldModel>();
        var arg0Allocs = new List<(byte Offset, byte Width, string Name)>();
        var arg1Allocs = new List<(byte Offset, byte Width, string Name)>();

        bool hasManualBitField = false;
        bool hasAutomaticBitField = false;

        for (int pIdx = payloadStartIndex; pIdx < methodSymbol.Parameters.Length; pIdx++)
        {
            var param = methodSymbol.Parameters[pIdx];
            AttributeData? bitAttr = param
                .GetAttributes()
                .FirstOrDefault(a =>
                    a.AttributeClass?.ToDisplayString()
                        == "Observability.Core.Attributes.BitFieldAttribute"
                    || a.AttributeClass?.Name is "BitFieldAttribute" or "BitField"
                );

            if (bitAttr != null && bitAttr.ConstructorArguments.Length >= 2)
            {
                hasManualBitField = true;
            }
            else
            {
                hasAutomaticBitField = true;
            }
        }

        if (hasManualBitField && hasAutomaticBitField)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.MixedPackingModesForbidden,
                    location,
                    methodSymbol.Name
                )
            );
        }

        byte autoArg = 0;
        byte autoOffset = 0;

        for (int pIdx = payloadStartIndex; pIdx < methodSymbol.Parameters.Length; pIdx++)
        {
            var param = methodSymbol.Parameters[pIdx];
            ct.ThrowIfCancellationRequested();

            AttributeData? bitAttr = param
                .GetAttributes()
                .FirstOrDefault(a =>
                    a.AttributeClass?.ToDisplayString()
                        == "Observability.Core.Attributes.BitFieldAttribute"
                    || a.AttributeClass?.Name is "BitFieldAttribute" or "BitField"
                );

            string? customCol = null;
            byte argIndex = 0;
            byte offset = 0;
            byte width = 0;

            if (bitAttr != null)
            {
                foreach (var named in bitAttr.NamedArguments)
                {
                    if (named.Key == "ColumnName" && named.Value.Value is string cn)
                        customCol = cn;
                    else if (named.Key == "ArgIndex" && named.Value.Value != null)
                        argIndex = Convert.ToByte(named.Value.Value);
                }
            }

            string columnName = customCol ?? param.Name;

            if (!IdentifierRegex.IsMatch(columnName))
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.InvalidIdentifier,
                        param.Locations[0],
                        columnName
                    )
                );
            }

            ITypeSymbol paramType = param.Type;
            bool isEnum = paramType.TypeKind == TypeKind.Enum;
            bool isFlags = false;
            var enumMembers = new List<EnumMemberModel>();

            ITypeSymbol resolutionType = paramType;
            if (isEnum && paramType is INamedTypeSymbol namedType)
            {
                if (namedType.EnumUnderlyingType != null)
                {
                    resolutionType = namedType.EnumUnderlyingType;
                }

                isFlags = namedType
                    .GetAttributes()
                    .Any(a =>
                        a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"
                        || a.AttributeClass?.Name == "FlagsAttribute"
                    );

                foreach (var member in namedType.GetMembers().OfType<IFieldSymbol>())
                {
                    if (member.IsConst && member.HasConstantValue && member.ConstantValue != null)
                    {
                        long val = member.ConstantValue switch
                        {
                            byte b => b,
                            sbyte sb => sb,
                            short s => s,
                            ushort us => us,
                            int i => i,
                            uint ui => ui,
                            long l => l,
                            ulong ul => unchecked((long)ul),
                            _ => Convert.ToInt64(member.ConstantValue),
                        };

                        enumMembers.Add(new EnumMemberModel(member.Name, val));
                    }
                }
            }

            if (
                !TelemetryTypeDescriptor.TryResolve(
                    resolutionType.ToDisplayString(),
                    out var typeDesc
                )
            )
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.UnsupportedType,
                        param.Locations[0],
                        param.Type.ToDisplayString(),
                        param.Name
                    )
                );
                continue;
            }

            if (isEnum)
            {
                typeDesc = typeDesc with { CsharpKeyword = paramType.ToDisplayString() };
            }

            byte nativeWidth = typeDesc.NativeWidth;

            if (hasManualBitField && bitAttr != null && bitAttr.ConstructorArguments.Length >= 2)
            {
                offset = Convert.ToByte(bitAttr.ConstructorArguments[0].Value);
                width = Convert.ToByte(bitAttr.ConstructorArguments[1].Value);

                if (
                    argIndex > 1
                    || width == 0
                    || width > 64
                    || offset >= 64
                    || (width > (64 - offset))
                    || width > nativeWidth
                )
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.InvalidBitFieldBounds,
                            param.Locations[0],
                            param.Name,
                            offset.ToString(),
                            width.ToString(),
                            argIndex.ToString()
                        )
                    );
                    continue;
                }

                if (typeDesc.Kind == TelemetryTypeKind.Float && width != 32)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.FloatingPointWidthMismatch,
                            param.Locations[0],
                            param.Name,
                            "float",
                            "32",
                            width.ToString()
                        )
                    );
                }
                else if (typeDesc.Kind == TelemetryTypeKind.Double && width != 64)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.FloatingPointWidthMismatch,
                            param.Locations[0],
                            param.Name,
                            "double",
                            "64",
                            width.ToString()
                        )
                    );
                }

                var allocTarget = argIndex == 0 ? arg0Allocs : arg1Allocs;
                allocTarget.Add((offset, width, param.Name));
            }
            // Mode A: Sequential placement (Untagged or [BitField(width)])
            else
            {
                byte targetWidth = nativeWidth;

                // Handle semi-automatic explicit width constraint [BitField(width)]
                if (bitAttr != null && bitAttr.ConstructorArguments.Length == 1)
                {
                    byte requestedWidth = Convert.ToByte(bitAttr.ConstructorArguments[0].Value);

                    if (requestedWidth == 0 || requestedWidth > nativeWidth)
                    {
                        diagnostics.Add(
                            DiagnosticInfo.Create(
                                ObservabilityDiagnostics.InvalidBitFieldBounds,
                                param.Locations[0],
                                param.Name,
                                autoOffset.ToString(),
                                requestedWidth.ToString(),
                                autoArg.ToString()
                            )
                        );
                        continue;
                    }

                    if (typeDesc.Kind == TelemetryTypeKind.Float && requestedWidth != 32)
                    {
                        diagnostics.Add(
                            DiagnosticInfo.Create(
                                ObservabilityDiagnostics.FloatingPointWidthMismatch,
                                param.Locations[0],
                                param.Name,
                                "float",
                                "32",
                                requestedWidth.ToString()
                            )
                        );
                    }
                    else if (typeDesc.Kind == TelemetryTypeKind.Double && requestedWidth != 64)
                    {
                        diagnostics.Add(
                            DiagnosticInfo.Create(
                                ObservabilityDiagnostics.FloatingPointWidthMismatch,
                                param.Locations[0],
                                param.Name,
                                "double",
                                "64",
                                requestedWidth.ToString()
                            )
                        );
                    }

                    targetWidth = requestedWidth;
                }

                width = targetWidth;

                // Clean Rollover Rule: If it doesn't fit in remaining Arg0, roll over to Arg1 bit 0
                if (autoArg == 0 && (autoOffset + width > 64))
                {
                    autoArg = 1;
                    autoOffset = 0;
                }

                // Capacity Check: If it doesn't fit in Arg1, 128-bit envelope capacity is exceeded
                if (autoArg == 1 && (autoOffset + width > 64))
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.PayloadExceedsEnvelopeCapacity,
                            param.Locations[0],
                            methodSymbol.Name,
                            (64 + autoOffset + width).ToString()
                        )
                    );
                    continue;
                }

                offset = autoOffset;
                argIndex = autoArg;
                autoOffset += width;
            }

            parameters.Add(
                new BitFieldModel(
                    param.Name,
                    typeDesc,
                    argIndex,
                    offset,
                    width,
                    columnName,
                    isEnum,
                    isFlags,
                    new EquatableArray<EnumMemberModel>(enumMembers.ToArray())
                )
            );
        }

        if (hasManualBitField)
        {
            CheckOverlaps(arg0Allocs, 0, location, diagnostics);
            CheckOverlaps(arg1Allocs, 1, location, diagnostics);
        }

        if (!string.IsNullOrWhiteSpace(rawFormat))
        {
            var matches = FormatTokenRegex.Matches(rawFormat);
            var matchedParams = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match match in matches)
            {
                string placeholder = match.Groups[1].Value;
                var matched = parameters.FirstOrDefault(p =>
                    p.ParameterName == placeholder || p.ColumnName == placeholder
                );

                if (matched.ParameterName == null)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.InvalidFormatPlaceholder,
                            location,
                            placeholder,
                            methodSymbol.Name
                        )
                    );
                }
                else
                {
                    matchedParams.Add(matched.ParameterName);
                }
            }

            foreach (var p in parameters)
            {
                if (!matchedParams.Contains(p.ParameterName))
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.UnreferencedBitFieldInFormat,
                            location,
                            p.ParameterName,
                            methodSymbol.Name,
                            rawFormat
                        )
                    );
                }
            }
        }

        return new EventDefinitionModel(
            containingType.ContainingNamespace.ToDisplayString(),
            containingType.Name,
            methodSymbol.Name,
            effectiveTemplateId,
            level,
            rawFormat,
            groupName,
            effectiveGroupId,
            parameters.ToEquatableArray(),
            diagnostics.ToEquatableArray(),
            bandKind,
            contextParamName,
            returnType,
            isExtension,
            methodAccessibility,
            classAccessibility,
            new EquatableArray<string>([containingType.Name]),
            contextTypeName
        );
    }

    private static void CheckOverlaps(
        List<(byte Offset, byte Width, string Name)> allocs,
        byte argIndex,
        Location location,
        List<DiagnosticInfo> diagnostics
    )
    {
        allocs.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        for (int i = 0; i < allocs.Count - 1; i++)
        {
            var cur = allocs[i];
            var next = allocs[i + 1];

            if (cur.Offset + cur.Width > next.Offset)
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.OverlappingBitFields,
                        location,
                        cur.Name,
                        cur.Offset.ToString(),
                        (cur.Offset + cur.Width - 1).ToString(),
                        next.Name,
                        next.Offset.ToString(),
                        (next.Offset + next.Width - 1).ToString(),
                        argIndex.ToString()
                    )
                );
            }
        }
    }

    private static string GetAccessibilityKeyword(Accessibility acc) =>
        acc switch
        {
            Accessibility.Public => "public",
            Accessibility.Internal => "internal",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.Private => "private",
            _ => "public",
        };
}
