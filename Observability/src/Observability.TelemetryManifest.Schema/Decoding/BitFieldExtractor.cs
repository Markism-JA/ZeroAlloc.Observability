using System.Runtime.CompilerServices;
using Observability.TelemetryManifest.Schema.Models;

namespace Observability.TelemetryManifest.Schema.Decoding;

public static class BitFieldExtractor
{
    /// <summary>
    /// Slices raw unshifted bits from register Arg0 or Arg1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ExtractRaw(ulong register, byte bitOffset, byte bitWidth)
    {
        ulong shifted = register >> bitOffset;
        ulong mask = bitWidth >= 64 ? ~0UL : ((1UL << bitWidth) - 1);
        return shifted & mask;
    }

    /// <summary>
    /// Restores negative two's complement values for signed sub-word bit widths (e.g., 5-bit sbyte).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long SignExtend(ulong rawBits, byte bitWidth)
    {
        if (bitWidth >= 64)
            return (long)rawBits;

        int shift = 64 - bitWidth;
        return ((long)rawBits << shift) >> shift;
    }

    /// <summary>
    /// Extracts and unpacks raw register bits into their strongly-typed CLR representation.
    /// </summary>
    public static object Unpack(ulong register, ParameterDefinition param)
    {
        ulong rawBits = ExtractRaw(register, param.BitOffset, param.BitWidth);

        // 1. Enum resolution
        if (param.IsEnum)
        {
            long enumNumericValue = IsSignedType(param.TypeName)
                ? SignExtend(rawBits, param.BitWidth)
                : (long)rawBits;

            if (param.IsFlags)
            {
                return EnumDecoder.FormatFlags(enumNumericValue, param.EnumMembers);
            }

            return EnumDecoder.ResolveScalarName(enumNumericValue, param.EnumMembers);
        }

        // 2. Primitive types
        return param.TypeName switch
        {
            "Bool" or "Boolean" => rawBits != 0,
            "Byte" or "UInt8" => (byte)rawBits,
            "SByte" or "Int8" => (sbyte)SignExtend(rawBits, param.BitWidth),
            "UInt16" => (ushort)rawBits,
            "Int16" => (short)SignExtend(rawBits, param.BitWidth),
            "UInt32" => (uint)rawBits,
            "Int32" => (int)SignExtend(rawBits, param.BitWidth),
            "UInt64" => rawBits,
            "Int64" => SignExtend(rawBits, param.BitWidth),
            "Single" or "Float32" => BitConverter.UInt32BitsToSingle((uint)rawBits),
            "Double" or "Float64" => BitConverter.UInt64BitsToDouble(rawBits),
            _ => rawBits,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSignedType(string typeName) =>
        typeName switch
        {
            "Int8" or "SByte" or "Int16" or "Int32" or "Int64" => true,
            _ => false,
        };
}
