using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Observability.Generators.Diagnostics;
using Observability.Generators.Models;

namespace Observability.Generators.Parsing;

public static class MetricParser
{
    private static readonly Regex _identifierRegex = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.Compiled
    );

    private static readonly HashSet<string> _reservedKeywords = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "SELECT",
        "INSERT",
        "CREATE",
        "TABLE",
        "VIEW",
        "ENGINE",
        "ORDER",
        "BY",
        "WHERE",
        "FORMAT",
        "SETTINGS",
        "FINAL",
        "PARTITION",
        "PRIMARY",
        "KEY",
    };

    public static MetricDefinitionModel? Parse(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken ct
    )
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol structSymbol || !structSymbol.IsValueType)
            return null;

        var structSyntax = ctx.TargetNode as StructDeclarationSyntax;
        var location = structSyntax?.Identifier.GetLocation() ?? ctx.TargetNode.GetLocation();
        var diagnostics = new List<DiagnosticInfo>();

        ct.ThrowIfCancellationRequested();

        // 1. Structural Invariants (OBS019, OBS020, OBS021)
        bool isPartial =
            structSyntax != null && structSyntax.Modifiers.Any(SyntaxKind.PartialKeyword);
        if (!isPartial)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.MetricStructMustBePartial,
                    location,
                    structSymbol.Name
                )
            );
        }

        if (structSymbol.IsGenericType)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.MetricStructCannotBeGeneric,
                    location,
                    structSymbol.Name
                )
            );
        }

        if (structSymbol.ContainingType != null)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.MetricStructCannotBeNested,
                    location,
                    structSymbol.Name
                )
            );
        }

        // 2. StructLayout(LayoutKind.Sequential, Pack = 1) Enforcement (OBS011)
        if (!HasPackOneSequentialLayout(structSymbol))
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.MetricStructNotPacked,
                    location,
                    structSymbol.Name
                )
            );
        }

        // 3. Extract [TelemetryMetric] Attribute Data
        AttributeData? metricAttr = ctx.Attributes.FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString()
                == "Observability.Core.Attributes.TelemetryMetricAttribute"
            || a.AttributeClass?.Name is "TelemetryMetricAttribute" or "TelemetryMetric"
        );

        // Allow parameterless or named-property-only attribute usages
        if (metricAttr == null)
            return null;

        uint explicitMetricTypeId = 0;
        uint overrideId = 0;
        string tableName = structSymbol.Name.ToLowerInvariant();

        if (metricAttr.ConstructorArguments.Length == 1)
        {
            if (
                metricAttr.ConstructorArguments[0].Value is string tbl
                && !string.IsNullOrWhiteSpace(tbl)
            )
                tableName = tbl;
        }
        else if (metricAttr.ConstructorArguments.Length >= 2)
        {
            explicitMetricTypeId = Convert.ToUInt32(metricAttr.ConstructorArguments[0].Value);
            tableName =
                metricAttr.ConstructorArguments[1].Value?.ToString()
                ?? structSymbol.Name.ToLowerInvariant();
        }

        foreach (var named in metricAttr.NamedArguments)
        {
            if (named is { Key: "OverrideId", Value.Value: not null })
                overrideId = Convert.ToUInt32(named.Value.Value);
            else if (
                named is { Key: "TableName", Value.Value: string tbl }
                && !string.IsNullOrWhiteSpace(tbl)
            )
                tableName = tbl;
        }

        // 4. Resolve 32-bit MetricTypeId: OverrideId -> Explicit -> Hash(TableName)
        uint effectiveMetricTypeId =
            overrideId != 0
                ? overrideId
                : (
                    explicitMetricTypeId != 0
                        ? explicitMetricTypeId
                        : TelemetryHasher.Hash32(tableName)
                );

        if (!_identifierRegex.IsMatch(tableName))
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.InvalidIdentifier,
                    location,
                    tableName
                )
            );
        }
        else if (_reservedKeywords.Contains(tableName))
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.ReservedClickHouseKeyword,
                    location,
                    tableName
                )
            );
        }

        // 5. Inspect Unmanaged Blittable Fields
        var fields = new List<MetricFieldModel>();
        int currentOffset = 0;

        foreach (var member in structSymbol.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: false } field)
            {
                var fieldLocation = field.Locations.FirstOrDefault() ?? location;

                // Managed reference check (OBS012)
                if (!field.Type.IsUnmanagedType)
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.StructContainsManagedReferences,
                            fieldLocation,
                            structSymbol.Name,
                            field.Name,
                            field.Type.ToDisplayString()
                        )
                    );
                    continue;
                }

                // Supported primitive resolution (OBS005)
                if (
                    !TelemetryTypeDescriptor.TryResolve(
                        field.Type.ToDisplayString(),
                        out var typeDesc
                    )
                )
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.UnsupportedType,
                            fieldLocation,
                            field.Type.ToDisplayString(),
                            field.Name
                        )
                    );
                    continue;
                }

                if (_reservedKeywords.Contains(field.Name))
                {
                    diagnostics.Add(
                        DiagnosticInfo.Create(
                            ObservabilityDiagnostics.ReservedClickHouseKeyword,
                            fieldLocation,
                            field.Name
                        )
                    );
                }

                int fieldSize =
                    field.Type.SpecialType == SpecialType.System_Boolean
                        ? 1
                        : Math.Max(1, typeDesc.NativeWidth / 8);

                fields.Add(new MetricFieldModel(field.Name, typeDesc, currentOffset));
                currentOffset += fieldSize;
            }
        }

        // 6. Cache Line 1 Capacity Guard (Max 64 bytes)
        if (currentOffset > 64)
        {
            diagnostics.Add(
                DiagnosticInfo.Create(
                    ObservabilityDiagnostics.PayloadTooLarge,
                    location,
                    structSymbol.Name,
                    currentOffset.ToString()
                )
            );
        }

        // Normalize global namespace so it outputs string.Empty rather than "<global namespace>"
        string containingNamespace = structSymbol.ContainingNamespace
            is { IsGlobalNamespace: false } ns
            ? ns.ToDisplayString()
            : string.Empty;

        return new MetricDefinitionModel(
            containingNamespace,
            structSymbol.Name,
            effectiveMetricTypeId,
            tableName,
            currentOffset,
            fields.ToEquatableArray(),
            diagnostics.ToEquatableArray()
        );
    }

    private static bool HasPackOneSequentialLayout(INamedTypeSymbol structSymbol)
    {
        foreach (var attr in structSymbol.GetAttributes())
        {
            if (
                attr.AttributeClass?.ToDisplayString()
                    == "System.Runtime.InteropServices.StructLayoutAttribute"
                || attr.AttributeClass?.Name is "StructLayoutAttribute" or "StructLayout"
            )
            {
                if (attr.ConstructorArguments.Length == 0)
                    return false;

                int layoutKind = Convert.ToInt32(attr.ConstructorArguments[0].Value);
                if (layoutKind != (int)LayoutKind.Sequential)
                    return false;

                foreach (var named in attr.NamedArguments)
                {
                    if (named.Key == "Pack" && Convert.ToInt32(named.Value.Value) == 1)
                        return true;
                }

                return false;
            }
        }

        return false;
    }
}
