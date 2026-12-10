using System;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Observability.Generators.Workspaces.CodeFixes;

[
    ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TelemetryEventFormatCodeFixProvider)),
    Shared
]
public sealed class TelemetryEventFormatCodeFixProvider : CodeFixProvider
{
    private const string OBS009_InvalidFormatPlaceholder = "OBS009";
    private const string OBS022_CapacityOverflow = "OBS022";
    private const string OBS024_UnreferencedBitField = "OBS024";

    private static readonly Regex PlaceholderRegex = new(
        @"\{([A-Za-z0-9_]+)(?::([^}]+))?\}",
        RegexOptions.Compiled
    );

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(
            OBS009_InvalidFormatPlaceholder,
            OBS022_CapacityOverflow,
            OBS024_UnreferencedBitField
        );

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context
            .Document.GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null)
            return;

        var token = root.FindToken(context.Span.Start);
        var methodDeclaration = token.Parent?.FirstAncestorOrSelf<MethodDeclarationSyntax>();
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
            .Select(p => p.Name)
            .ToList();

        var attrSyntax = methodDeclaration
            .AttributeLists.SelectMany(al => al.Attributes)
            .FirstOrDefault(a => a.Name.ToString().Contains("TelemetryEvent"));

        var formatArg =
            attrSyntax?.ArgumentList?.Arguments.FirstOrDefault()?.Expression
            as LiteralExpressionSyntax;

        foreach (var diagnostic in context.Diagnostics)
        {
            // OBS009: Typo or invalid placeholder
            if (diagnostic.Id == OBS009_InvalidFormatPlaceholder && formatArg != null)
            {
                foreach (var validName in payloadParams)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            title: $"Replace with valid parameter '{{{validName}}}'",
                            createChangedDocument: c =>
                                ReplaceTokenAsync(
                                    context.Document,
                                    root,
                                    formatArg,
                                    context.Span,
                                    validName,
                                    c
                                ),
                            equivalenceKey: $"Replace_{validName}"
                        ),
                        diagnostic
                    );
                }
            }
            // OBS024: Parameter packed into the payload but omitted from the format template
            else if (diagnostic.Id == OBS024_UnreferencedBitField && formatArg != null)
            {
                var paramSyntax = token.Parent?.FirstAncestorOrSelf<ParameterSyntax>();
                string? missingParam = paramSyntax?.Identifier.ValueText;

                var presentParams = PlaceholderRegex
                    .Matches(formatArg.Token.ValueText)
                    .Cast<Match>()
                    .Select(m => m.Groups[1].Value)
                    .ToImmutableHashSet();

                var targets =
                    missingParam != null
                        ? new[] { missingParam }
                        : payloadParams.Where(p => !presentParams.Contains(p)).ToArray();

                foreach (var paramToAppend in targets)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            title: $"Append '{{{paramToAppend}}}' to format string",
                            createChangedDocument: c =>
                                AppendParameterAsync(
                                    context.Document,
                                    root,
                                    formatArg,
                                    paramToAppend,
                                    c
                                ),
                            equivalenceKey: $"Append_{paramToAppend}"
                        ),
                        diagnostic
                    );
                }
            }
            // OBS022: Exceeded 128 bits -> Offer downcasting 64-bit parameters to uint
            else if (diagnostic.Id == OBS022_CapacityOverflow)
            {
                var ulongParams = methodDeclaration
                    .ParameterList.Parameters.Where(p => p.Type?.ToString() == "ulong")
                    .ToList();

                foreach (var p in ulongParams)
                {
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            title: $"Downcast parameter '{p.Identifier.Text}' from ulong to uint (32-bit)",
                            createChangedDocument: _ =>
                            {
                                var newType = SyntaxFactory
                                    .ParseTypeName("uint")
                                    .WithTriviaFrom(p.Type!);
                                var newParam = p.WithType(newType);
                                var newRoot = root.ReplaceNode(p, newParam);
                                return Task.FromResult(context.Document.WithSyntaxRoot(newRoot));
                            },
                            equivalenceKey: $"Downcast_{p.Identifier.Text}"
                        ),
                        diagnostic
                    );
                }
            }
        }
    }

    private static Task<Document> ReplaceTokenAsync(
        Document doc,
        SyntaxNode root,
        LiteralExpressionSyntax literal,
        Microsoft.CodeAnalysis.Text.TextSpan span,
        string newName,
        CancellationToken ct
    )
    {
        string fullText = literal.Token.ValueText;
        int quoteOffset = literal.Token.Text.StartsWith("@", StringComparison.Ordinal) ? 2 : 1;
        int relativeStart = span.Start - (literal.SpanStart + quoteOffset);
        int length = span.Length;

        if (relativeStart < 0 || relativeStart + length > fullText.Length)
            return Task.FromResult(doc);

        // Ensure we don't produce double braces {{validName}} if the diagnostic span omitted braces
        bool spanHasOpenBrace = fullText[relativeStart] == '{';
        string replacement = spanHasOpenBrace ? $"{{{newName}}}" : newName;

        string updated =
            fullText.Substring(0, relativeStart)
            + replacement
            + fullText.Substring(relativeStart + length);
        var newLiteral = SyntaxFactory.LiteralExpression(
            SyntaxKind.StringLiteralExpression,
            SyntaxFactory.Literal(updated)
        );

        return Task.FromResult(doc.WithSyntaxRoot(root.ReplaceNode(literal, newLiteral)));
    }

    private static Task<Document> AppendParameterAsync(
        Document doc,
        SyntaxNode root,
        LiteralExpressionSyntax literal,
        string missingParam,
        CancellationToken ct
    )
    {
        string currentText = literal.Token.ValueText;
        string trimmed = currentText.TrimEnd();

        string updated = trimmed.EndsWith(")", StringComparison.Ordinal)
            ? trimmed.Substring(0, trimmed.Length - 1) + $", {missingParam}: {{{missingParam}}})"
            : currentText + $" ({missingParam}: {{{missingParam}}})";

        var newLiteral = SyntaxFactory.LiteralExpression(
            SyntaxKind.StringLiteralExpression,
            SyntaxFactory.Literal(updated)
        );

        return Task.FromResult(doc.WithSyntaxRoot(root.ReplaceNode(literal, newLiteral)));
    }
}
