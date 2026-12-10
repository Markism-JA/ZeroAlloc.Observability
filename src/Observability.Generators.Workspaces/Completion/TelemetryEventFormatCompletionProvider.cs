using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Options;
using Microsoft.CodeAnalysis.Tags;
using Microsoft.CodeAnalysis.Text;

namespace Observability.Generators.Workspaces.Completion;

[ExportCompletionProvider(nameof(TelemetryEventFormatCompletionProvider), LanguageNames.CSharp)]
public sealed class TelemetryEventFormatCompletionProvider : CompletionProvider
{
    private const string _descriptionProperty = "Observability_Description";

    public override bool ShouldTriggerCompletion(
        SourceText text,
        int caretPosition,
        CompletionTrigger trigger,
        OptionSet options
    )
    {
        if (caretPosition <= 0)
            return false;

        if (trigger.Kind != CompletionTriggerKind.Insertion)
            return false;

        char previousChar = text[caretPosition - 1];
        return previousChar is '{' or ':';
    }

    public override async Task ProvideCompletionsAsync(CompletionContext context)
    {
        var document = context.Document;
        var position = context.Position;
        var ct = context.CancellationToken;

        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null)
            return;

        var token = root.FindToken(position, findInsideTrivia: true);
        if (!token.IsKind(SyntaxKind.StringLiteralToken))
        {
            if (position > 0)
            {
                var prevToken = root.FindToken(position - 1, findInsideTrivia: true);
                if (prevToken.IsKind(SyntaxKind.StringLiteralToken))
                    token = prevToken;
                else
                    return;
            }
            else
            {
                return;
            }
        }

        var attributeSyntax = token.Parent?.FirstAncestorOrSelf<AttributeSyntax>();
        if (attributeSyntax is null || !attributeSyntax.Name.ToString().Contains("TelemetryEvent"))
            return;

        var methodDeclaration = attributeSyntax.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (methodDeclaration is null)
            return;

        var semanticModel = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (semanticModel?.GetDeclaredSymbol(methodDeclaration, ct) is not { } methodSymbol)
            return;

        int offsetInText = position - token.SpanStart;
        if (offsetInText <= 0 || offsetInText > token.Span.Length)
            return;

        string textBeforeCaret = token.Text.Substring(0, offsetInText);
        int lastOpenBrace = textBeforeCaret.LastIndexOf('{');
        int lastCloseBrace = textBeforeCaret.LastIndexOf('}');
        int lastColon = textBeforeCaret.LastIndexOf(':');

        // Outside active format token
        if (lastOpenBrace == -1 || lastCloseBrace > lastOpenBrace)
            return;

        // Ignore escaped literal {{
        if (lastOpenBrace > 0 && textBeforeCaret[lastOpenBrace - 1] == '{')
            return;

        var payloadParameters = methodSymbol
            .Parameters.Skip(
                methodSymbol.Parameters.Length > 0
                && methodSymbol.Parameters[0].Type.Name.Contains("ProbeContext")
                    ? 1
                    : 0
            )
            .ToArray();

        // Mode 1: Caret immediately after '{' -> Parameter name completions
        if (lastOpenBrace > lastColon)
        {
            int replaceStart = token.SpanStart + lastOpenBrace + 1;
            int replaceLength = position - replaceStart;
            context.CompletionListSpan = new TextSpan(replaceStart, replaceLength);

            foreach (var param in payloadParameters)
            {
                string typeDisplay = param.Type.ToDisplayString(
                    SymbolDisplayFormat.MinimallyQualifiedFormat
                );
                string tooltip = $"Telemetry Field: {param.Type.ToDisplayString()} {param.Name}";

                var properties = ImmutableDictionary<string, string>.Empty.Add(
                    _descriptionProperty,
                    tooltip
                );

                var item = CompletionItem.Create(
                    displayText: param.Name,
                    filterText: param.Name,
                    sortText: $"0_{param.Name}",
                    properties: properties,
                    tags: [WellKnownTags.Parameter],
                    inlineDescription: typeDisplay
                );

                context.AddItem(item);
            }
        }
        // Mode 2: Caret immediately after ':' -> Semantic format specifier completions
        else if (lastColon > lastOpenBrace)
        {
            int replaceStart = token.SpanStart + lastColon + 1;
            int replaceLength = position - replaceStart;
            context.CompletionListSpan = new TextSpan(replaceStart, replaceLength);

            string paramName = textBeforeCaret
                .Substring(lastOpenBrace + 1, lastColon - (lastOpenBrace + 1))
                .Trim();
            var targetParam = payloadParameters.FirstOrDefault(p => p.Name == paramName);

            if (targetParam is not null)
            {
                ProvideSpecifierCompletions(context, targetParam.Type);
            }
        }
    }

    public override Task<CompletionDescription?> GetDescriptionAsync(
        Document document,
        CompletionItem item,
        CancellationToken cancellationToken
    )
    {
        if (
            item.Properties.TryGetValue(_descriptionProperty, out var description)
            && !string.IsNullOrEmpty(description)
        )
        {
            var parts = ImmutableArray.Create(new TaggedText(TextTags.Text, description));
            return Task.FromResult<CompletionDescription?>(CompletionDescription.Create(parts));
        }

        return base.GetDescriptionAsync(document, item, cancellationToken);
    }

    private static void ProvideSpecifierCompletions(CompletionContext context, ITypeSymbol type)
    {
        var st = type.SpecialType;
        bool isEnum = type.TypeKind == TypeKind.Enum;

        // 1. Hexadecimal specifiers mapped to byte width
        if (st is SpecialType.System_Byte or SpecialType.System_SByte || isEnum)
        {
            AddSpecifier(
                context,
                "X",
                "Hexadecimal",
                "Hexadecimal formatting (e.g. 0xABCD via hex())"
            );
            AddSpecifier(
                context,
                "X2",
                "Hex (1-byte / 2-digit)",
                "Hexadecimal padded to 2 digits (e.g. 0x0F)"
            );
        }
        else if (st is SpecialType.System_UInt16 or SpecialType.System_Int16)
        {
            AddSpecifier(
                context,
                "X",
                "Hexadecimal",
                "Hexadecimal formatting (e.g. 0xABCD via hex())"
            );
            AddSpecifier(
                context,
                "X4",
                "Hex (2-byte / 4-digit)",
                "Hexadecimal padded to 4 digits (e.g. 0x00FF)"
            );
        }
        else if (st is SpecialType.System_UInt32 or SpecialType.System_Int32)
        {
            AddSpecifier(
                context,
                "X",
                "Hexadecimal",
                "Hexadecimal formatting (e.g. 0xABCD via hex())"
            );
            AddSpecifier(context, "X8", "Hex (4-byte / 8-digit)", "Hexadecimal padded to 8 digits");
        }
        else if (st is SpecialType.System_UInt64 or SpecialType.System_Int64)
        {
            AddSpecifier(
                context,
                "X",
                "Hexadecimal",
                "Hexadecimal formatting (e.g. 0xABCD via hex())"
            );
        }

        // 2. Memory sizing, quantity, and timing specifiers (32-bit & 64-bit integers)
        bool is32Or64BitInteger =
            st
            is SpecialType.System_UInt64
                or SpecialType.System_Int64
                or SpecialType.System_UInt32
                or SpecialType.System_Int32;

        if (is32Or64BitInteger)
        {
            AddSpecifier(
                context,
                "size",
                "Human Bytes",
                "Human-readable byte size (e.g. 1.50 GiB via formatReadableSize)"
            );
            AddSpecifier(
                context,
                "qty",
                "Metric Quantity",
                "Human-readable quantity scale (e.g. 50.00 M via formatReadableQuantity)"
            );
            AddSpecifier(
                context,
                "us",
                "Microseconds",
                "Scale nanoseconds to microseconds (rounded to 2 decimal places)"
            );
            AddSpecifier(
                context,
                "ms",
                "Milliseconds",
                "Scale nanoseconds to milliseconds (rounded to 2 decimal places)"
            );
        }

        // 3. Floating point formatting
        if (st is SpecialType.System_Single or SpecialType.System_Double)
        {
            AddSpecifier(
                context,
                "F2",
                "Fixed 2 Decimals",
                "Fixed-point numeric format with 2 decimal places"
            );
            AddSpecifier(
                context,
                "F4",
                "Fixed 4 Decimals",
                "Fixed-point numeric format with 4 decimal places"
            );
            AddSpecifier(
                context,
                "N2",
                "Formatted Number",
                "Number with thousand grouping separators and 2 decimal places"
            );
        }

        // 4. Boolean toggle branches
        if (st == SpecialType.System_Boolean)
        {
            AddSpecifier(
                context,
                "on/off",
                "Status Toggle",
                "Condition label: 'on' when true, 'off' when false"
            );
            AddSpecifier(
                context,
                "true/false",
                "Boolean Toggle",
                "Explicit condition label: 'true' / 'false'"
            );
            AddSpecifier(
                context,
                "enabled/disabled",
                "Flag Toggle",
                "Feature flag label: 'enabled' / 'disabled'"
            );
            AddSpecifier(
                context,
                "up/down",
                "Link Toggle",
                "Transport interface label: 'up' / 'down'"
            );
        }
    }

    private static void AddSpecifier(
        CompletionContext context,
        string specifier,
        string inlineDescription,
        string documentation
    )
    {
        var properties = ImmutableDictionary<string, string>.Empty.Add(
            _descriptionProperty,
            documentation
        );

        var item = CompletionItem.Create(
            displayText: specifier,
            filterText: specifier,
            sortText: $"1_{specifier}",
            properties: properties,
            tags: [WellKnownTags.Keyword],
            inlineDescription: inlineDescription
        );

        context.AddItem(item);
    }
}
