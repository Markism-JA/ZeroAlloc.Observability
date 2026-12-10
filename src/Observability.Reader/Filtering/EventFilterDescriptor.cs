using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;

namespace Observability.Reader.Filtering;

/// <summary>
/// Blittable, zero-allocation Tier 1 hardware and register-level pre-filter.
/// Evaluates routing headers, severity boundaries, template IDs, timestamps,
/// and 64-bit argument bitmasks directly against unmanaged <see cref="EventEnvelope"/> records.
/// </summary>
/// <remarks>
/// <para>
/// Sits as the initial evaluation gate in the event filtering pipeline before Tier 2 semantic grep or
/// heap-based stream multiplexing. Operates strictly via CPU register comparisons and bitwise
/// ALU operations directly against the 32-byte header in L1 cache, eliminating non-matching
/// events in nanoseconds without string decoding or memory allocations.
/// </para>
/// <para>
/// When querying backward chronological history in the shared-memory event window
/// <see cref="Segments.EventWindowSegment"/>, <see cref="MinTimestampNs"/> serves as an
/// execution short-circuit, terminating traversal immediately once events predate the cutoff.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct EventFilterDescriptor
{
    // Routing & Identity
    public ushort TargetNodeId; // 0xFFFF = Wildcard (any node)
    public byte TargetHighwayId; // 0xFF = Wildcard (any lane)
    public DiagnosticLevel MinLevel; // Lowest severity allowed (e.g., Trace = 6 allows everything)
    public DiagnosticLevel MaxLevel; // Highest severity allowed (e.g., Critical = 1 allows up to fatal)
    public uint SingleTemplateId; // Exact single 32-bit template match (0 = any)

    // Multi-Template Static Acceleration Set (Matches up to 8 promoted static grep templates)
    public fixed uint PromotedTemplateIds[8];
    public byte PromotedTemplateCount;

    // Temporal Window
    public long MinTimestampNs; // Inclusive lower bound (0 = unbounded)
    public long MaxTimestampNs; // Inclusive upper bound (0 = unbounded)

    // 64-Bit Register Bitmasking
    public ulong Arg0Bitmask; // Mask applied to Arg0
    public ulong Arg0Expected; // Required value: (Arg0 & Arg0Bitmask) == Arg0Expected
    public ulong Arg1Bitmask; // Mask applied to Arg1
    public ulong Arg1Expected; // Required value: (Arg1 & Arg1Bitmask) == Arg1Expected

    // Invert Match Flag (grep -v / --invert-match)
    public bool InvertMatch;

    // Optional C-ABI Predicate Hook
    public delegate* unmanaged<EventEnvelope*, void*, bool> CustomPredicate;
    public void* CustomPredicateContext;

    public static EventFilterDescriptor CreateDefault() =>
        new()
        {
            TargetNodeId = 0xFFFF,
            TargetHighwayId = 0xFF,
            MinLevel = DiagnosticLevel.Trace, // 6 (allows all valid levels up to Trace)
            MaxLevel = DiagnosticLevel.Off, // 0 (disabled: no upper severity ceiling)
            SingleTemplateId = 0,
            PromotedTemplateCount = 0,
            MinTimestampNs = 0,
            MaxTimestampNs = 0,
            Arg0Bitmask = 0,
            Arg0Expected = 0,
            Arg1Bitmask = 0,
            Arg1Expected = 0,
            InvertMatch = false,
            CustomPredicate = null,
            CustomPredicateContext = null,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddPromotedTemplate(uint templateId)
    {
        if (PromotedTemplateCount < 8)
        {
            PromotedTemplateIds[PromotedTemplateCount++] = templateId;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches(in EventEnvelope envelope, ushort currentNodeId)
    {
        bool result = MatchesCore(in envelope, currentNodeId);
        return InvertMatch ? !result : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool MatchesCore(in EventEnvelope env, ushort currentNodeId)
    {
        // 1. Node routing
        if (TargetNodeId != 0xFFFF && TargetNodeId != currentNodeId)
            return false;

        // 2. Highway / Lane routing
        if (TargetHighwayId != 0xFF && env.HighwayId != TargetHighwayId)
            return false;

        // 3. Syslog-Style Severity Level Boundaries (1 = Critical ... 6 = Trace)
        // Check only when the envelope has an assigned level (env.Level != 0)
        if (MinLevel != DiagnosticLevel.Off && env.Level != 0 && env.Level > (byte)MinLevel)
            return false;

        if (MaxLevel != DiagnosticLevel.Off && env.Level != 0 && env.Level < (byte)MaxLevel)
            return false;

        // 4. Single 32-bit template check
        if (SingleTemplateId != 0 && env.TemplateId != SingleTemplateId)
            return false;

        // 5. Promoted multi-template set
        if (PromotedTemplateCount > 0)
        {
            bool matchedAny = false;
            for (int i = 0; i < PromotedTemplateCount; i++)
            {
                if (env.TemplateId == PromotedTemplateIds[i])
                {
                    matchedAny = true;
                    break;
                }
            }

            if (!matchedAny)
                return false;
        }

        // 6. Monotonic temporal boundary
        if (MinTimestampNs != 0 && env.TimestampNs < MinTimestampNs)
            return false;
        if (MaxTimestampNs != 0 && env.TimestampNs > MaxTimestampNs)
            return false;

        // 7. Register bitmask
        if (Arg0Bitmask != 0 && (env.Arg0 & Arg0Bitmask) != Arg0Expected)
            return false;
        if (Arg1Bitmask != 0 && (env.Arg1 & Arg1Bitmask) != Arg1Expected)
            return false;

        // 8. Custom predicate hook
        if (CustomPredicate != null)
        {
            fixed (EventEnvelope* pEnv = &env)
            {
                if (!CustomPredicate(pEnv, CustomPredicateContext))
                    return false;
            }
        }

        return true;
    }
}
