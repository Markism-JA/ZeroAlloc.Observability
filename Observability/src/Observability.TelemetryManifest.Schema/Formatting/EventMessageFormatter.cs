using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Observability.TelemetryManifest.Schema.Decoding;
using Observability.TelemetryManifest.Schema.Models;

namespace Observability.TelemetryManifest.Schema.Formatting;

public static class EventMessageFormatter
{
    private static readonly Regex _tokenRegex = new(
        @"(?<!\{)\{([A-Za-z_][A-Za-z0-9_]*)(?::([^}]+))?\}(?!\})",
        RegexOptions.Compiled
    );

    /// <summary>
    /// Formats an event message using its definition template, parameter metadata, and 128-bit register payload.
    /// </summary>
    public static string Format(EventDefinition evt, ulong arg0, ulong arg1)
    {
        var parameters = evt.Parameters;

        // 1. Fallback default formatting when no format string is specified
        if (string.IsNullOrWhiteSpace(evt.Format))
        {
            string groupName = evt.GroupName ?? "Global";
            string methodName = evt.MethodName ?? $"TID_{evt.TemplateId}";

            if (parameters == null || parameters.Count == 0)
            {
                return $"[{groupName}] {methodName}";
            }

            var defaultSb = new StringBuilder();
            defaultSb.Append($"[{groupName}] {methodName}: ");

            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                ulong reg = p.ArgIndex == 0 ? arg0 : arg1;
                ulong rawBits = BitFieldExtractor.ExtractRaw(reg, p.BitOffset, p.BitWidth);

                string colName = p.ColumnName ?? p.Name;
                defaultSb.Append(colName);
                defaultSb.Append('=');
                defaultSb.Append(FormatSemanticValue(p, rawBits, null));

                if (i < parameters.Count - 1)
                {
                    defaultSb.Append(", ");
                }
            }

            return defaultSb.ToString();
        }

        // 2. Index parameters by name and column name for a quick token lookup
        var paramMap = new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal);
        if (parameters != null)
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                if (!string.IsNullOrEmpty(p.Name))
                    paramMap[p.Name] = p;
                if (!string.IsNullOrEmpty(p.ColumnName))
                    paramMap[p.ColumnName!] = p;
            }
        }

        var matches = _tokenRegex.Matches(evt.Format!);
        if (matches.Count == 0)
        {
            return UnescapeBraces(evt.Format!);
        }

        var sb = new StringBuilder(evt.Format!.Length + 32);
        int lastIndex = 0;

        foreach (Match match in matches)
        {
            // Append the preceding literal text (with {{ and }} unescaped)
            if (match.Index > lastIndex)
            {
                string literal = evt.Format!.Substring(lastIndex, match.Index - lastIndex);
                sb.Append(UnescapeBraces(literal));
            }

            string tokenName = match.Groups[1].Value;
            string? specifier = match.Groups[2].Success ? match.Groups[2].Value : null;

            if (paramMap.TryGetValue(tokenName, out var param))
            {
                ulong reg = param.ArgIndex == 0 ? arg0 : arg1;
                ulong rawBits = BitFieldExtractor.ExtractRaw(reg, param.BitOffset, param.BitWidth);
                sb.Append(FormatSemanticValue(param, rawBits, specifier));
            }
            else
            {
                // Unrecognized token placeholder: preserve as-is
                sb.Append(match.Value);
            }

            lastIndex = match.Index + match.Length;
        }

        // Append trailing literal text
        if (lastIndex < evt.Format!.Length)
        {
            string trailing = evt.Format!.Substring(lastIndex);
            sb.Append(UnescapeBraces(trailing));
        }

        return sb.ToString();
    }

    private static string FormatSemanticValue(
        ParameterDefinition param,
        ulong rawBits,
        string? specifier
    )
    {
        // 1. Explicit specifiers take precedence
        if (!string.IsNullOrEmpty(specifier))
        {
            string spec = specifier!.Trim().ToLowerInvariant();

            // Hexadecimal formatting (:X, :X2, :X4, :X8, :X16)
            if (spec == "x")
                return $"0x{rawBits:X}";
            if (spec == "x2")
                return $"0x{rawBits:X2}";
            if (spec == "x4")
                return $"0x{rawBits:X4}";
            if (spec == "x8")
                return $"0x{rawBits:X8}";
            if (spec == "x16")
                return $"0x{rawBits:X16}";

            // Memory size scale (:size, :bytes, :iec)
            if (spec is "size" or "bytes" or "iec")
                return FormatReadableSize(rawBits);

            // Metric quantity scale (:qty, :n0)
            if (spec is "qty" or "n0")
                return FormatReadableQuantity(rawBits);

            // Nanosecond time conversions (:ms, :us, :µs)
            if (spec == "ms")
                return $"{(rawBits / 1_000_000.0).ToString("F2", CultureInfo.InvariantCulture)} ms";
            if (spec is "us" or "µs")
                return $"{(rawBits / 1_000.0).ToString("F2", CultureInfo.InvariantCulture)} µs";

            // Fixed decimal representations (:F2, :N2, :F4)
            if (spec is "f2" or "n2")
                return FormatFloatingPoint(param, rawBits, "F2");
            if (spec == "f4")
                return FormatFloatingPoint(param, rawBits, "F4");

            // Boolean condition toggle ({flag:UP/DOWN})
            if (param.TypeName is "Bool" or "Boolean" && specifier!.Contains('/'))
            {
                var branches = specifier!.Split('/');
                if (branches.Length == 2)
                {
                    return rawBits != 0 ? branches[0] : branches[1];
                }
            }
        }

        // 2. Default type formatting when no specifier is provided
        if (param.IsEnum)
        {
            long numericVal = IsSigned(param.TypeName)
                ? BitFieldExtractor.SignExtend(rawBits, param.BitWidth)
                : (long)rawBits;

            if (param.IsFlags)
            {
                return EnumDecoder.FormatFlags(numericVal, param.EnumMembers);
            }

            return EnumDecoder.ResolveScalarName(numericVal, param.EnumMembers);
        }

        return param.TypeName switch
        {
            "Bool" or "Boolean" => rawBits != 0 ? "true" : "false",
            "Single" or "Float32" => BitConverter
                .UInt32BitsToSingle((uint)rawBits)
                .ToString(CultureInfo.InvariantCulture),
            "Double" or "Float64" => BitConverter
                .UInt64BitsToDouble(rawBits)
                .ToString(CultureInfo.InvariantCulture),
            "Int8" or "SByte" or "Int16" or "Int32" or "Int64" => BitFieldExtractor
                .SignExtend(rawBits, param.BitWidth)
                .ToString(CultureInfo.InvariantCulture),
            _ => rawBits.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static string FormatFloatingPoint(
        ParameterDefinition param,
        ulong rawBits,
        string format
    )
    {
        double val = param.TypeName switch
        {
            "Single" or "Float32" => BitConverter.UInt32BitsToSingle((uint)rawBits),
            "Double" or "Float64" => BitConverter.UInt64BitsToDouble(rawBits),
            _ => rawBits,
        };

        return val.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string FormatReadableSize(double bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        int unitIndex = 0;

        while (bytes >= 1024.0 && unitIndex < units.Length - 1)
        {
            bytes /= 1024.0;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes:F0} B"
            : $"{bytes.ToString("F2", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string FormatReadableQuantity(double qty)
    {
        string[] units = ["", "thousand", "million", "billion", "trillion"];
        int unitIndex = 0;

        while (Math.Abs(qty) >= 1000.0 && unitIndex < units.Length - 1)
        {
            qty /= 1000.0;
            unitIndex++;
        }

        return unitIndex == 0
            ? qty.ToString("F0", CultureInfo.InvariantCulture)
            : $"{qty.ToString("F2", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string UnescapeBraces(string text) => text.Replace("{{", "{").Replace("}}", "}");

    private static bool IsSigned(string typeName) =>
        typeName switch
        {
            "Int8" or "SByte" or "Int16" or "Int32" or "Int64" => true,
            _ => false,
        };
}
