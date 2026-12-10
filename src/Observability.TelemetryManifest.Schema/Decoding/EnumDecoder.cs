using Observability.TelemetryManifest.Schema.Models;

namespace Observability.TelemetryManifest.Schema.Decoding;

public static class EnumDecoder
{
    /// <summary>
    /// Resolves the declared member name for a scalar enum value, falling back to numeric string if unknown.
    /// </summary>
    public static string ResolveScalarName(long value, IReadOnlyList<EnumMemberDefinition> members)
    {
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].Value == value)
            {
                return members[i].Name;
            }
        }

        return value.ToString();
    }

    /// <summary>
    /// Decomposes a bitmask integer into active flag member labels, formatted as "FlagA | FlagB".
    /// </summary>
    public static string FormatFlags(long value, IReadOnlyList<EnumMemberDefinition> members)
    {
        var labels = GetFlagLabels(value, members);
        return labels.Count > 0 ? string.Join(" | ", labels) : value.ToString();
    }

    /// <summary>
    /// Decomposes a bitmask integer into a discrete list of active flag labels.
    /// </summary>
    public static List<string> GetFlagLabels(
        long value,
        IReadOnlyList<EnumMemberDefinition> members
    )
    {
        var result = new List<string>();

        if (value == 0)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Value == 0)
                {
                    result.Add(members[i].Name);
                    return result;
                }
            }
            return result;
        }

        // Test powers of two flags
        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            long flag = member.Value;

            if (flag != 0 && (flag & (flag - 1)) == 0) // Single-bit flag
            {
                if ((value & flag) == flag)
                {
                    result.Add(member.Name);
                }
            }
        }

        return result;
    }
}
