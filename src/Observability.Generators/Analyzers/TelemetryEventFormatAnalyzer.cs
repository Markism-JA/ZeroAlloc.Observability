using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Observability.Generators.Diagnostics;

namespace Observability.Generators.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TelemetryEventFormatAnalyzer : DiagnosticAnalyzer
{
    private static readonly Regex _tokenRegex = new(
        @"(?<!\{)\{([A-Za-z_][A-Za-z0-9_]*)(?::([^}]+))?\}(?!\})",
        RegexOptions.Compiled
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            ObservabilityDiagnostics.InvalidFormatPlaceholder,
            ObservabilityDiagnostics.UnreferencedBitFieldInFormat,
            ObservabilityDiagnostics.IncompatibleFormatSpecifier,
            ObservabilityDiagnostics.MalformedBooleanToggleSpecifier
        );

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeMethodDeclaration, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeMethodDeclaration(SyntaxNodeAnalysisContext context)
    {
        var methodDeclaration = (MethodDeclarationSyntax)context.Node;
        if (
            context.SemanticModel.GetDeclaredSymbol(methodDeclaration)
            is not IMethodSymbol methodSymbol
        )
            return;

        AttributeSyntax? eventAttributeSyntax = null;
        AttributeData? eventAttributeData = null;

        foreach (var attrData in methodSymbol.GetAttributes())
        {
            if (attrData.AttributeClass?.Name is "TelemetryEventAttribute" or "TelemetryEvent")
            {
                eventAttributeData = attrData;
                eventAttributeSyntax = methodDeclaration
                    .AttributeLists.SelectMany(al => al.Attributes)
                    .FirstOrDefault(a => a.Name.ToString().Contains("TelemetryEvent"));
                break;
            }
        }

        if (eventAttributeData == null || eventAttributeSyntax == null)
            return;

        var formatArg = eventAttributeSyntax.ArgumentList?.Arguments.FirstOrDefault(a =>
            a.NameColon == null || a.NameColon.Name.Identifier.Text == "format"
        );

        if (
            formatArg?.Expression is not LiteralExpressionSyntax literalExpression
            || !literalExpression.IsKind(SyntaxKind.StringLiteralExpression)
        )
        {
            return;
        }

        string rawFormat = literalExpression.Token.ValueText;
        if (string.IsNullOrWhiteSpace(rawFormat))
            return;

        var payloadParameters = methodSymbol
            .Parameters.Skip(
                methodSymbol.Parameters.Length > 0
                && methodSymbol.Parameters[0].Type.Name.Contains("ProbeContext")
                    ? 1
                    : 0
            )
            .ToDictionary(p => p.Name, p => p, StringComparer.Ordinal);

        var matchedTokens = new HashSet<string>(StringComparer.Ordinal);
        int stringLiteralStart = literalExpression.SpanStart + 1; // Skip opening quote

        var matches = _tokenRegex.Matches(rawFormat);
        foreach (Match match in matches)
        {
            string tokenName = match.Groups[1].Value;
            var tokenGroup = match.Groups[1];
            string? specifier = match.Groups[2].Success ? match.Groups[2].Value : null;

            if (!payloadParameters.TryGetValue(tokenName, out var paramSymbol))
            {
                var tokenLocation = Location.Create(
                    context.SemanticModel.SyntaxTree,
                    new Microsoft.CodeAnalysis.Text.TextSpan(
                        stringLiteralStart + tokenGroup.Index - 1,
                        tokenGroup.Length + 2
                    )
                );

                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.InvalidFormatPlaceholder,
                        tokenLocation,
                        tokenName,
                        methodSymbol.Name
                    )
                );
            }
            else
            {
                matchedTokens.Add(tokenName);

                if (!string.IsNullOrEmpty(specifier))
                {
                    ValidateSpecifier(
                        context,
                        literalExpression,
                        stringLiteralStart,
                        match.Groups[2],
                        paramSymbol
                    );
                }
            }
        }

        foreach (var param in payloadParameters.Values)
        {
            if (!matchedTokens.Contains(param.Name))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.UnreferencedBitFieldInFormat,
                        param.Locations[0],
                        param.Name,
                        methodSymbol.Name,
                        rawFormat
                    )
                );
            }
        }
    }

    private static void ValidateSpecifier(
        SyntaxNodeAnalysisContext context,
        LiteralExpressionSyntax literalExpression,
        int stringLiteralStart,
        Group specifierGroup,
        IParameterSymbol param
    )
    {
        if (literalExpression is null)
        {
            throw new ArgumentNullException(nameof(literalExpression));
        }

        string spec = specifierGroup.Value.Trim();
        string specLower = spec.ToLowerInvariant();
        ITypeSymbol type = param.Type;
        var st = type.SpecialType;
        bool isEnum = type.TypeKind == TypeKind.Enum;

        var specifierLocation = Location.Create(
            context.SemanticModel.SyntaxTree,
            new Microsoft.CodeAnalysis.Text.TextSpan(
                stringLiteralStart + specifierGroup.Index,
                specifierGroup.Length
            )
        );

        // 1. Boolean status toggle branch validation (e.g. {link:UP/DOWN})
        if (spec.Contains('/'))
        {
            if (st != SpecialType.System_Boolean)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                        specifierLocation,
                        spec,
                        param.Name,
                        param.Type.ToDisplayString()
                    )
                );
                return;
            }

            var parts = spec.Split('/');
            if (
                parts.Length != 2
                || string.IsNullOrWhiteSpace(parts[0])
                || string.IsNullOrWhiteSpace(parts[1])
            )
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.MalformedBooleanToggleSpecifier,
                        specifierLocation,
                        spec,
                        param.Name
                    )
                );
            }
            return;
        }

        // 2. Hexadecimal specifiers
        if (specLower is "x" or "x2" or "x4" or "x8" or "x16")
        {
            bool isIntegral =
                isEnum
                || st
                    is SpecialType.System_Byte
                        or SpecialType.System_SByte
                        or SpecialType.System_UInt16
                        or SpecialType.System_Int16
                        or SpecialType.System_UInt32
                        or SpecialType.System_Int32
                        or SpecialType.System_UInt64
                        or SpecialType.System_Int64;

            if (!isIntegral)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                        specifierLocation,
                        spec,
                        param.Name,
                        param.Type.ToDisplayString()
                    )
                );
            }
            return;
        }

        // 3. Human bytes & metric quantity scale
        if (specLower is "size" or "bytes" or "iec" or "qty" or "n0")
        {
            bool is32Or64BitInteger =
                st
                is SpecialType.System_UInt64
                    or SpecialType.System_Int64
                    or SpecialType.System_UInt32
                    or SpecialType.System_Int32;

            if (!is32Or64BitInteger)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                        specifierLocation,
                        spec,
                        param.Name,
                        param.Type.ToDisplayString()
                    )
                );
            }
            return;
        }

        // 4. Nanosecond latency conversions
        if (specLower is "ms" or "us" or "µs")
        {
            bool is32Or64BitInteger =
                st
                is SpecialType.System_UInt64
                    or SpecialType.System_Int64
                    or SpecialType.System_UInt32
                    or SpecialType.System_Int32;

            if (!is32Or64BitInteger)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                        specifierLocation,
                        spec,
                        param.Name,
                        param.Type.ToDisplayString()
                    )
                );
            }
            return;
        }

        // 5. Floating point decimal formatting
        if (specLower is "f2" or "f4" or "n2")
        {
            bool isFloatingPoint = st is SpecialType.System_Single or SpecialType.System_Double;

            if (!isFloatingPoint)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                        specifierLocation,
                        spec,
                        param.Name,
                        param.Type.ToDisplayString()
                    )
                );
            }
            return;
        }

        // 6. On boolean types, any unrecognized specifier missing '/' is a malformed toggle
        if (st == SpecialType.System_Boolean)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    ObservabilityDiagnostics.MalformedBooleanToggleSpecifier,
                    specifierLocation,
                    spec,
                    param.Name
                )
            );
            return;
        }

        // 7. Unknown format specifier for other types
        context.ReportDiagnostic(
            Diagnostic.Create(
                ObservabilityDiagnostics.IncompatibleFormatSpecifier,
                specifierLocation,
                spec,
                param.Name,
                param.Type.ToDisplayString()
            )
        );
    }
}
