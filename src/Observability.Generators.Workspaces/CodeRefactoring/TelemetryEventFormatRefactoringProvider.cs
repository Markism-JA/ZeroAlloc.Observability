using System;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Observability.Generators.Workspaces.CodeRefactoring;

[
    ExportCodeRefactoringProvider(
        LanguageNames.CSharp,
        Name = nameof(TelemetryEventFormatRefactoringProvider)
    ),
    Shared
]
public sealed class TelemetryEventFormatRefactoringProvider : CodeRefactoringProvider
{
    private static readonly Regex PlaceholderRegex = new(
        @"\{([A-Za-z0-9_]+)(?::([^}]+))?\}",
        RegexOptions.Compiled
    );

    public override async Task ComputeRefactoringsAsync(CodeRefactoringContext context)
    {
        var root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null)
            return;

        var token = root.FindToken(context.Span.Start);
        if (!token.IsKind(SyntaxKind.StringLiteralToken))
            return;

        var attributeSyntax = token.Parent?.FirstAncestorOrSelf<AttributeSyntax>();
        if (attributeSyntax == null || !attributeSyntax.Name.ToString().Contains("TelemetryEvent"))
            return;

        var methodDeclaration = attributeSyntax.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (methodDeclaration == null)
            return;

        var semanticModel = await context
            .Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (
            semanticModel?.GetDeclaredSymbol(methodDeclaration, context.CancellationToken)
            is not IMethodSymbol methodSymbol
        )
            return;

        var payloadParams = methodSymbol
            .Parameters.Skip(
                methodSymbol.Parameters.Length > 0
                && methodSymbol.Parameters[0].Type.Name.Contains("ProbeContext")
                    ? 1
                    : 0
            )
            .ToArray();

        var literal = (LiteralExpressionSyntax)token.Parent!;
        string currentText = literal.Token.ValueText;
        int quoteOffset = literal.Token.Text.StartsWith("@", StringComparison.Ordinal) ? 2 : 1;
        int caretOffset = Math.Max(
            0,
            Math.Min(context.Span.Start - (literal.SpanStart + quoteOffset), currentText.Length)
        );

        var matches = PlaceholderRegex.Matches(currentText).Cast<Match>().ToList();
        var presentParamNames = matches
            .Select(m => m.Groups[1].Value)
            .ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

        // 1. Proactively offer insertion for missing parameters
        foreach (var param in payloadParams)
        {
            if (!presentParamNames.Contains(param.Name))
            {
                string typeDisplay = param.Type.ToDisplayString(
                    SymbolDisplayFormat.MinimallyQualifiedFormat
                );
                context.RegisterRefactoring(
                    CodeAction.Create(
                        title: $"Telemetry: Insert '{{{param.Name}}}' ({typeDisplay})",
                        createChangedDocument: _ =>
                        {
                            string updated = currentText.Insert(caretOffset, $"{{{param.Name}}}");
                            var newLiteral = SyntaxFactory
                                .LiteralExpression(
                                    SyntaxKind.StringLiteralExpression,
                                    SyntaxFactory.Literal(updated)
                                )
                                .WithTriviaFrom(literal);

                            return Task.FromResult(
                                context.Document.WithSyntaxRoot(
                                    root.ReplaceNode(literal, newLiteral)
                                )
                            );
                        },
                        equivalenceKey: $"Insert_{param.Name}"
                    )
                );
            }
        }

        // 2. Offer semantic format specifiers if caret is on a placeholder
        foreach (var match in matches)
        {
            if (caretOffset >= match.Index && caretOffset <= (match.Index + match.Length))
            {
                string paramName = match.Groups[1].Value;
                var targetParam = payloadParams.FirstOrDefault(p =>
                    string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase)
                );

                if (targetParam != null)
                {
                    RegisterSpecifierActions(
                        context,
                        root,
                        literal,
                        currentText,
                        match,
                        targetParam
                    );
                }
            }
        }
    }

    private static void RegisterSpecifierActions(
        CodeRefactoringContext context,
        SyntaxNode root,
        LiteralExpressionSyntax literal,
        string currentText,
        Match match,
        IParameterSymbol param
    )
    {
        var st = param.Type.SpecialType;
        bool isEnum = param.Type.TypeKind == TypeKind.Enum;

        if (isEnum && param.Type is INamedTypeSymbol named && named.EnumUnderlyingType != null)
        {
            st = named.EnumUnderlyingType.SpecialType;
        }

        // 1. Hexadecimal specifiers mapped to bit-width
        if (st is SpecialType.System_Byte or SpecialType.System_SByte || isEnum)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X",
                "Hex (Raw / Unpadded)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X2",
                "Hex (1 Byte / 2 Digits)"
            );
        }
        else if (st is SpecialType.System_UInt16 or SpecialType.System_Int16)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X",
                "Hex (Raw / Unpadded)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X4",
                "Hex (2 Bytes / 4 Digits)"
            );
        }
        else if (st is SpecialType.System_UInt32 or SpecialType.System_Int32)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X",
                "Hex (Raw / Unpadded)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X8",
                "Hex (4 Bytes / 8 Digits)"
            );
        }
        else if (st is SpecialType.System_UInt64 or SpecialType.System_Int64)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "X",
                "Hex (Raw / Unpadded)"
            );
        }

        // 2. Scale, quantity, and timing specifiers (32-bit & 64-bit integers)
        bool is32Or64BitInteger =
            st
            is SpecialType.System_UInt64
                or SpecialType.System_Int64
                or SpecialType.System_UInt32
                or SpecialType.System_Int32;

        if (is32Or64BitInteger)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "size",
                "Human Bytes (e.g. 1.50 GiB)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "qty",
                "Metric Quantity (e.g. 50.00 M)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "us",
                "Scale to Microseconds (µs)"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "ms",
                "Scale to Milliseconds (ms)"
            );
        }

        // 3. Floating point formatting
        if (st is SpecialType.System_Single or SpecialType.System_Double)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "F2",
                "Fixed 2 Decimals"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "F4",
                "Fixed 4 Decimals"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "N2",
                "Formatted Number"
            );
        }

        // 4. Boolean toggle labels
        if (st == SpecialType.System_Boolean)
        {
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "UP/DOWN",
                "Link Status Toggle"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "on/off",
                "Operational Status Toggle"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "enabled/disabled",
                "Feature Flag Toggle"
            );
            AddSpecifierAction(
                context,
                root,
                literal,
                currentText,
                match,
                param.Name,
                "true/false",
                "Explicit Boolean Toggle"
            );
        }
    }

    private static void AddSpecifierAction(
        CodeRefactoringContext context,
        SyntaxNode root,
        LiteralExpressionSyntax literal,
        string currentText,
        Match match,
        string paramName,
        string specifier,
        string label
    )
    {
        string currentSpecifier = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
        if (string.Equals(currentSpecifier, specifier, StringComparison.Ordinal))
            return;

        string replacement = $"{{{paramName}:{specifier}}}";

        context.RegisterRefactoring(
            CodeAction.Create(
                title: $"Telemetry: Format as ':{specifier}' ({label})",
                createChangedDocument: _ =>
                {
                    string updated = string.Concat(
                        currentText.Substring(0, match.Index),
                        replacement,
                        currentText.Substring(match.Index + match.Length)
                    );

                    var newLiteral = SyntaxFactory
                        .LiteralExpression(
                            SyntaxKind.StringLiteralExpression,
                            SyntaxFactory.Literal(updated)
                        )
                        .WithTriviaFrom(literal);

                    return Task.FromResult(
                        context.Document.WithSyntaxRoot(root.ReplaceNode(literal, newLiteral))
                    );
                },
                equivalenceKey: $"Specifier_{paramName}_{specifier}_{match.Index}"
            )
        );
    }
}
