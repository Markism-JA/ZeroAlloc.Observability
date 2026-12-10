using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Observability.Generators.Diagnostics;
using Observability.Generators.Models;

namespace Observability.Generators.Parsing;

public static class FormatStringCompiler
{
    private static readonly Regex PlaceholderRegex = new(
        @"\{([A-Za-z_][A-Za-z0-9_]*)(?::([^}]+))?\}",
        RegexOptions.Compiled
    );

    public static string Compile(
        string rawFormat,
        string groupName,
        string methodName,
        EquatableArray<BitFieldModel> parameters,
        Location location,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (string.IsNullOrWhiteSpace(rawFormat))
        {
            var defaultBuilder = new StringBuilder();
            defaultBuilder.Append($"[{groupName}] {methodName}");
            if (parameters.Length > 0)
            {
                defaultBuilder.Append(" (");
                for (int i = 0; i < parameters.Length; i++)
                {
                    defaultBuilder.Append(
                        $"{parameters[i].ParameterName}={{{parameters[i].ParameterName}}}"
                    );
                    if (i < parameters.Length - 1)
                        defaultBuilder.Append(", ");
                }
                defaultBuilder.Append(')');
            }
            return defaultBuilder.ToString();
        }

        var paramMap = new HashSet<string>();
        for (int i = 0; i < parameters.Length; i++)
            paramMap.Add(parameters[i].ParameterName);

        var sb = new StringBuilder();
        sb.Append($"[{groupName}] ");

        int lastIndex = 0;
        foreach (Match match in PlaceholderRegex.Matches(rawFormat))
        {
            string literalPart = rawFormat.Substring(lastIndex, match.Index - lastIndex);
            EscapeLiteralText(sb, literalPart);

            string paramName = match.Groups[1].Value;
            string? formatSpec = match.Groups[2].Success ? match.Groups[2].Value : null;

            if (!paramMap.Contains(paramName))
            {
                diagnostics.Add(
                    DiagnosticInfo.Create(
                        ObservabilityDiagnostics.InvalidFormatPlaceholder,
                        location,
                        paramName,
                        methodName
                    )
                );
            }

            sb.Append('{').Append(paramName);
            if (formatSpec != null)
            {
                sb.Append(':');
                EscapeFormatSpecifier(sb, formatSpec);
            }
            sb.Append('}');

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < rawFormat.Length)
        {
            EscapeLiteralText(sb, rawFormat.Substring(lastIndex));
        }

        return sb.ToString();
    }

    private static void EscapeLiteralText(StringBuilder sb, string text)
    {
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '"':
                    sb.Append(@"\""");
                    break;
                case '{':
                    sb.Append("{{");
                    break;
                case '}':
                    sb.Append("}}");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    private static void EscapeFormatSpecifier(StringBuilder sb, string spec)
    {
        foreach (char c in spec)
        {
            switch (c)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '"':
                    sb.Append(@"\""");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }
}
