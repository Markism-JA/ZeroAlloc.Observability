using System.Buffers.Binary;
using Observability.TelemetryManifest.Schema.Models;

namespace Observability.TelemetryManifest.Schema.Decoding;

public static class MetricPayloadDecoder
{
    /// <summary>
    /// Decodes a metric field from an unmanaged, little-endian binary payload span.
    /// </summary>
    public static object? DecodeField(ReadOnlySpan<byte> payload, MetricFieldDefinition field)
    {
        if (field.ByteOffset + field.ByteSize > payload.Length)
            return null;

        var fieldSpan = payload.Slice(field.ByteOffset, field.ByteSize);

        return field.TypeName switch
        {
            "Bool" or "Boolean" => fieldSpan[0] != 0,
            "Byte" or "UInt8" => fieldSpan[0],
            "SByte" or "Int8" => unchecked((sbyte)fieldSpan[0]),
            "UInt16" => BinaryPrimitives.ReadUInt16LittleEndian(fieldSpan),
            "Int16" => BinaryPrimitives.ReadInt16LittleEndian(fieldSpan),
            "UInt32" => BinaryPrimitives.ReadUInt32LittleEndian(fieldSpan),
            "Int32" => BinaryPrimitives.ReadInt32LittleEndian(fieldSpan),
            "UInt64" => BinaryPrimitives.ReadUInt64LittleEndian(fieldSpan),
            "Int64" => BinaryPrimitives.ReadInt64LittleEndian(fieldSpan),
            "Single" or "Float32" => BitConverter.UInt32BitsToSingle(
                BinaryPrimitives.ReadUInt32LittleEndian(fieldSpan)
            ),
            "Double" or "Float64" => BitConverter.UInt64BitsToDouble(
                BinaryPrimitives.ReadUInt64LittleEndian(fieldSpan)
            ),
            _ => $"0x{Convert.ToHexString(fieldSpan)}",
        };
    }
}
