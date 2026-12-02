using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Observability.Generators.Diagnostics;
using Observability.Generators.Models;

namespace Observability.Generators.Parsing;

public static class DriverParser
{
    public static DriverDefinitionModel? Parse(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken ct
    )
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol typeSymbol)
            return null;

        var location = ctx.TargetNode.GetLocation();
        var diagnostics = new List<DiagnosticInfo>();

        ct.ThrowIfCancellationRequested();

        AttributeData? driverAttr = null;
        var slotAttrs = new List<AttributeData>();
        var errorAttrs = new List<AttributeData>();

        foreach (var attr in typeSymbol.GetAttributes())
        {
            string fullName = attr.AttributeClass?.ToDisplayString() ?? "";
            string className = attr.AttributeClass?.Name ?? "";

            if (
                fullName
                    is "Observability.Core.Egress.Attributes.EgressDriverAttribute"
                        or "Observability.Core.Egress.Attributes.EgressDriver"
                || className is "EgressDriverAttribute" or "EgressDriver"
            )
            {
                driverAttr = attr;
            }
            else if (
                fullName
                    is "Observability.Core.Egress.Attributes.DriverCustomSlotAttribute"
                        or "Observability.Core.Egress.Attributes.DriverCustomSlot"
                || className is "DriverCustomSlotAttribute" or "DriverCustomSlot"
            )
            {
                slotAttrs.Add(attr);
            }
            else if (
                fullName
                    is "Observability.Core.Egress.Attributes.DriverErrorAttribute"
                        or "Observability.Core.Egress.Attributes.DriverError"
                || className is "DriverErrorAttribute" or "DriverError"
            )
            {
                errorAttrs.Add(attr);
            }
        }

        if (driverAttr == null || driverAttr.ConstructorArguments.Length < 2)
            return null;

        ushort driverTypeId = Convert.ToUInt16(driverAttr.ConstructorArguments[0].Value);
        string name = driverAttr.ConstructorArguments[1].Value?.ToString() ?? typeSymbol.Name;
        string description =
            driverAttr.ConstructorArguments.Length > 2
                ? driverAttr.ConstructorArguments[2].Value?.ToString() ?? ""
                : "";

        // 1. Parse Slots
        var slots = new List<DriverSlotModel>();
        var seenSlots = new HashSet<byte>();

        foreach (var slotAttr in slotAttrs)
        {
            ct.ThrowIfCancellationRequested();

            // Allow 2 or more constructor arguments (slot, name, [unit], [description])
            if (slotAttr.ConstructorArguments.Length < 2)
                continue;

            byte slotIdx = Convert.ToByte(slotAttr.ConstructorArguments[0].Value);
            string slotName =
                slotAttr.ConstructorArguments[1].Value?.ToString() ?? $"Custom{slotIdx}";
            string slotUnit =
                slotAttr.ConstructorArguments.Length > 2
                    ? slotAttr.ConstructorArguments[2].Value?.ToString() ?? ""
                    : "";
            string slotDesc =
                slotAttr.ConstructorArguments.Length > 3
                    ? slotAttr.ConstructorArguments[3].Value?.ToString() ?? ""
                    : "";

            if (!seenSlots.Add(slotIdx))
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.DuplicateDriverSlotIndex,
                        slotAttr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation()
                            ?? location,
                        typeSymbol.Name,
                        slotIdx.ToString()
                    )
                );
                continue;
            }

            slots.Add(new DriverSlotModel(slotIdx, slotName, slotUnit, slotDesc));
        }

        // 2. Parse Errors
        var errors = new List<DriverErrorModel>();
        var seenErrors = new HashSet<int>();

        foreach (var errorAttr in errorAttrs)
        {
            ct.ThrowIfCancellationRequested();

            if (errorAttr.ConstructorArguments.Length < 2)
                continue;

            int errorCode = Convert.ToInt32(errorAttr.ConstructorArguments[0].Value);
            string errorName =
                errorAttr.ConstructorArguments[1].Value?.ToString() ?? $"Error_{errorCode}";
            string errorDesc =
                errorAttr.ConstructorArguments.Length > 2
                    ? errorAttr.ConstructorArguments[2].Value?.ToString() ?? ""
                    : "";

            if (!seenErrors.Add(errorCode))
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.DuplicateDriverErrorCode,
                        errorAttr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation()
                            ?? location,
                        typeSymbol.Name,
                        $"0x{errorCode:X4}"
                    )
                );
                continue;
            }

            errors.Add(new DriverErrorModel(errorCode, errorName, errorDesc));
        }

        // Sort for Roslyn cache determinism
        slots.Sort(static (a, b) => a.SlotIndex.CompareTo(b.SlotIndex));
        errors.Sort(static (a, b) => a.Code.CompareTo(b.Code));

        return new DriverDefinitionModel(
            ContainingNamespace: typeSymbol.ContainingNamespace.ToDisplayString(),
            ContainingClass: typeSymbol.Name,
            DriverTypeId: driverTypeId,
            Name: name,
            Description: description,
            Slots: slots.ToEquatableArray(),
            Errors: errors.ToEquatableArray(),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }
}
