namespace Observability.Generators.Models;

public readonly record struct TelemetryTypeDescriptor(
    TelemetryTypeKind Kind,
    string Name,
    string CsharpKeyword,
    string ClickHouseType,
    byte NativeWidth,
    bool IsSigned
)
{
    /// <summary>
    /// Size in bytes for sequential unmanaged struct layouts (Pack = 1).
    /// </summary>
    public byte NativeByteSize => (byte)(NativeWidth <= 8 ? 1 : NativeWidth / 8);

    public static bool TryResolve(string fullTypeName, out TelemetryTypeDescriptor desc)
    {
        desc = fullTypeName switch
        {
            "bool" or "System.Boolean" => new(
                TelemetryTypeKind.Bool,
                "Bool",
                "bool",
                "Bool",
                1,
                false
            ),
            "byte" or "System.Byte" => new(
                TelemetryTypeKind.Byte,
                "UInt8",
                "byte",
                "UInt8",
                8,
                false
            ),
            "sbyte" or "System.SByte" => new(
                TelemetryTypeKind.SByte,
                "Int8",
                "sbyte",
                "Int8",
                8,
                true
            ),
            "ushort" or "System.UInt16" => new(
                TelemetryTypeKind.UInt16,
                "UInt16",
                "ushort",
                "UInt16",
                16,
                false
            ),
            "short" or "System.Int16" => new(
                TelemetryTypeKind.Int16,
                "Int16",
                "short",
                "Int16",
                16,
                true
            ),
            "uint" or "System.UInt32" => new(
                TelemetryTypeKind.UInt32,
                "UInt32",
                "uint",
                "UInt32",
                32,
                false
            ),
            "int" or "System.Int32" => new(
                TelemetryTypeKind.Int32,
                "Int32",
                "int",
                "Int32",
                32,
                true
            ),
            "ulong" or "System.UInt64" => new(
                TelemetryTypeKind.UInt64,
                "UInt64",
                "ulong",
                "UInt64",
                64,
                false
            ),
            "long" or "System.Int64" => new(
                TelemetryTypeKind.Int64,
                "Int64",
                "long",
                "Int64",
                64,
                true
            ),
            "float" or "System.Single" => new(
                TelemetryTypeKind.Float,
                "Float32",
                "float",
                "Float32",
                32,
                false
            ),
            "double" or "System.Double" => new(
                TelemetryTypeKind.Double,
                "Float64",
                "double",
                "Float64",
                64,
                false
            ),
            _ => default,
        };
        return desc != default;
    }

    /// <summary>
    /// Generates a safe bit-packing expression that prevents negative sign-extension into adjacent bitfields.
    /// </summary>
    public string GeneratePackExpression(string paramName) =>
        Kind switch
        {
            TelemetryTypeKind.Bool => $"({paramName} ? 1UL : 0UL)",
            TelemetryTypeKind.Float =>
                $"((ulong)global::System.BitConverter.SingleToUInt32Bits({paramName}))",
            TelemetryTypeKind.Double =>
                $"global::System.BitConverter.DoubleToUInt64Bits({paramName})",
            TelemetryTypeKind.Byte or TelemetryTypeKind.SByte => $"((ulong)(byte){paramName})",
            TelemetryTypeKind.UInt16 or TelemetryTypeKind.Int16 => $"((ulong)(ushort){paramName})",
            TelemetryTypeKind.UInt32 or TelemetryTypeKind.Int32 => $"((ulong)(uint){paramName})",
            TelemetryTypeKind.Int64 => $"(unchecked((ulong){paramName}))",
            _ => $"((ulong){paramName})",
        };

    public string GenerateUnpackExpression(string rawValExpr, byte width)
    {
        if (Kind == TelemetryTypeKind.Bool)
            return $"({rawValExpr} != 0UL)";

        if (Kind == TelemetryTypeKind.Float)
            return $"global::System.BitConverter.UInt32BitsToSingle((uint){rawValExpr})";

        if (Kind == TelemetryTypeKind.Double)
            return $"global::System.BitConverter.UInt64BitsToDouble({rawValExpr})";

        if (IsSigned && width < NativeWidth)
        {
            ulong signBit = 1UL << (width - 1);
            ulong mask = width == 64 ? 0xFFFFFFFFFFFFFFFFUL : ((1UL << width) - 1UL);
            ulong signExtendMask = ~mask;
            return $"({CsharpKeyword})((({rawValExpr} & 0x{signBit:X}UL) != 0UL) ? ({rawValExpr} | 0x{signExtendMask:X}UL) : {rawValExpr})";
        }

        return $"({CsharpKeyword}){rawValExpr}";
    }

    public string GenerateClickHouseProjection(string targetArg, byte offset, byte width)
    {
        // 1. Single-bit boolean flags use native ClickHouse bitTest
        if (Kind == TelemetryTypeKind.Bool)
        {
            return $"toBool(bitTest({targetArg}, {offset}))";
        }

        // 2. Compute the bit extraction expression
        string mask = width == 64 ? "0xFFFFFFFFFFFFFFFF" : $"0x{((1UL << width) - 1UL):X}";
        string rawBitExpr =
            (offset == 0 && width == 64) ? targetArg
            : (offset == 0) ? $"bitAnd({targetArg}, {mask})"
            : $"bitAnd(bitShiftRight({targetArg}, {offset}), {mask})";

        // 3. Floating-point bit reinterpretation
        if (Kind == TelemetryTypeKind.Float)
            return $"reinterpretAsFloat32(toUInt32({rawBitExpr}))";

        if (Kind == TelemetryTypeKind.Double)
            return $"reinterpretAsFloat64(toUInt64({rawBitExpr}))";

        // 4. Signed integer two's complement reconstruction
        if (IsSigned)
        {
            if (width < NativeWidth)
            {
                ulong signBit = 1UL << (width - 1);
                ulong fullModulus = 1UL << width;

                string intermediateType =
                    width <= 7 ? "Int16"
                    : width <= 15 ? "Int32"
                    : width <= 31 ? "Int64"
                    : "Int128";

                return $"to{ClickHouseType}(if({rawBitExpr} >= {signBit}, to{intermediateType}({rawBitExpr}) - to{intermediateType}({fullModulus}), to{intermediateType}({rawBitExpr})))";
            }

            return Kind switch
            {
                TelemetryTypeKind.SByte => $"reinterpretAsInt8(toUInt8({rawBitExpr}))",
                TelemetryTypeKind.Int16 => $"reinterpretAsInt16(toUInt16({rawBitExpr}))",
                TelemetryTypeKind.Int32 => $"reinterpretAsInt32(toUInt32({rawBitExpr}))",
                TelemetryTypeKind.Int64 => $"reinterpretAsInt64(toUInt64({rawBitExpr}))",
                _ => rawBitExpr,
            };
        }

        return Kind switch
        {
            TelemetryTypeKind.Byte => $"toUInt8({rawBitExpr})",
            TelemetryTypeKind.UInt16 => $"toUInt16({rawBitExpr})",
            TelemetryTypeKind.UInt32 => $"toUInt32({rawBitExpr})",
            _ => rawBitExpr,
        };
    }
}
