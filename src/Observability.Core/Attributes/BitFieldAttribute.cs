namespace Observability.Core.Attributes;

[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class BitFieldAttribute : Attribute
{
    // Mode A: Semi-automatic sequential sizing
    public BitFieldAttribute(byte width)
    {
        Width = width;
        IsExplicitOffset = false;
    }

    // Mode B: Fully manual bit-address placement
    public BitFieldAttribute(byte offset, byte width, byte argIndex = 0)
    {
        Offset = offset;
        Width = width;
        ArgIndex = argIndex;
        IsExplicitOffset = true;
    }

    public byte Offset { get; }
    public byte Width { get; }
    public byte ArgIndex { get; set; }
    public bool IsExplicitOffset { get; }
}
