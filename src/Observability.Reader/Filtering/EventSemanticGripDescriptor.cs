using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Events;

namespace Observability.Reader.Filtering;

/// <summary>
/// Unmanaged C-ABI function pointer type alias for zero-allocation event formatting.
/// </summary>
public unsafe struct EventPayloadFormatters
{
    public delegate* <
        uint /*templateId*/
        ,
        ulong /*arg0*/
        ,
        ulong /*arg1*/
        ,
        char* /*destination*/
        ,
        int /*capacity*/
        ,
        int /*charsWritten*/
    > Callback;
}

/// <summary>
/// Unmanaged, zero-allocation Tier 2 semantic pattern matcher (grep).
/// Reconstructs human-readable event messages on demand using an unmanaged formatter
/// and evaluates text search patterns directly within an ephemeral stack buffer.
/// </summary>
/// <remarks>
/// <para>
/// The shared-memory event window <see cref="Segments.EventWindowSegment"/> stores compact 32-byte
/// <see cref="EventEnvelope"/> records containing raw 64-bit argument registers rather than
/// formatted strings. This descriptor enables text-based pattern searches (<c>grep</c> / <c>grep -v</c>)
/// over those events without allocating managed strings on the GC heap.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct EventSemanticGrepDescriptor
{
    private fixed char _patternChars[64];
    private int _patternLength;

    public bool IsActive => _patternLength > 0;
    public bool InvertMatch;
    public StringComparison Comparison;

    public EventSemanticGrepDescriptor(
        ReadOnlySpan<char> pattern,
        StringComparison comparison = StringComparison.OrdinalIgnoreCase,
        bool invertMatch = false
    )
    {
        Comparison = comparison;
        InvertMatch = invertMatch;
        _patternLength = Math.Min(pattern.Length, 64);

        fixed (char* dst = _patternChars)
        {
            pattern[.._patternLength].CopyTo(new Span<char>(dst, 64));
        }
    }

    public readonly ReadOnlySpan<char> Pattern
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            fixed (char* p = _patternChars)
            {
                return new ReadOnlySpan<char>(p, _patternLength);
            }
        }
    }

    /// <summary>
    /// Evaluates Tier 2 text pattern matching against formatted event arguments.
    /// Fails closed (returns false) if the formatter pointer is null or returns out-of-bounds indices.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Matches(
        in EventEnvelope envelope,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        if (!IsActive)
            return true;

        if ((void*)formatter == null)
            return false;

        Span<char> scratch = stackalloc char[512];
        int written;

        fixed (char* pScratch = scratch)
        {
            written = formatter(
                envelope.TemplateId,
                envelope.Arg0,
                envelope.Arg1,
                pScratch,
                scratch.Length
            );
        }

        // Reject malformed formatter output (fail closed)
        if ((uint)written > (uint)scratch.Length || written <= 0)
            return false;

        bool matched = scratch[..written].Contains(Pattern, Comparison);
        return InvertMatch ? !matched : matched;
    }
}
