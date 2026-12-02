using Observability.Core.Events;
using Observability.Reader.Filtering;

namespace Observability.Reader.Tests;

public unsafe class EventBatchFilterTests
{
    private static int SafeFormatter(
        uint templateId,
        ulong arg0,
        ulong arg1,
        char* destination,
        int capacity
    )
    {
        string text = $"User: {arg0}, Score: {arg1}";
        if (text.Length > capacity)
            return 0;
        for (int i = 0; i < text.Length; i++)
            destination[i] = text[i];
        return text.Length;
    }

    private static int MalformedOverflowFormatter(
        uint templateId,
        ulong arg0,
        ulong arg1,
        char* destination,
        int capacity
    )
    {
        // Malicious or buggy callback returning length larger than capacity
        return capacity + 500;
    }

    [Fact]
    public void Tier1_RegisterBitmask_FiltersAccurately()
    {
        var filter = EventFilterDescriptor.CreateDefault();
        filter.Arg0Bitmask = 0xFF00;
        filter.Arg0Expected = 0xAA00;

        var matchingEnv = new EventEnvelope { Arg0 = 0xFFAA00 };
        var nonMatchingEnv = new EventEnvelope { Arg0 = 0xFFBB00 };

        Assert.True(filter.Matches(in matchingEnv, currentNodeId: 1));
        Assert.False(filter.Matches(in nonMatchingEnv, currentNodeId: 1));
    }

    [Fact]
    public void Tier1_TimestampBounds_FiltersAccurately()
    {
        var filter = EventFilterDescriptor.CreateDefault();
        filter.MinTimestampNs = 1_000;
        filter.MaxTimestampNs = 2_000;

        var early = new EventEnvelope { TimestampNs = 999 };
        var valid = new EventEnvelope { TimestampNs = 1_500 };
        var late = new EventEnvelope { TimestampNs = 2_001 };

        Assert.False(filter.Matches(in early, 1));
        Assert.True(filter.Matches(in valid, 1));
        Assert.False(filter.Matches(in late, 1));
    }

    [Fact]
    public void Tier2_SemanticGrep_FindsSubstring()
    {
        var grep = new EventSemanticGrepDescriptor("User: 42", StringComparison.OrdinalIgnoreCase);
        var env = new EventEnvelope { Arg0 = 42, Arg1 = 100 };

        bool matched = grep.Matches(in env, &SafeFormatter);
        Assert.True(matched);

        var nonMatchEnv = new EventEnvelope { Arg0 = 99, Arg1 = 100 };
        Assert.False(grep.Matches(in nonMatchEnv, &SafeFormatter));
    }

    [Fact]
    public void Tier2_MalformedFormatter_FailsClosedWithoutThrowing()
    {
        var grep = new EventSemanticGrepDescriptor("Score");
        var env = new EventEnvelope { Arg0 = 1, Arg1 = 2 };

        // Formatter claims it wrote more than the 512-char stack buffer
        bool matched = grep.Matches(in env, &MalformedOverflowFormatter);

        // Must fail closed (false) rather than throwing ArgumentOutOfRangeException on Span slicing
        Assert.False(matched);
    }

    [Fact]
    public void Tier2_InvertMatch_InvertsSuccessfully()
    {
        var grep = new EventSemanticGrepDescriptor(
            "User: 42",
            StringComparison.OrdinalIgnoreCase,
            invertMatch: true
        );
        var envMatchingText = new EventEnvelope { Arg0 = 42, Arg1 = 100 };
        var envDifferentText = new EventEnvelope { Arg0 = 99, Arg1 = 100 };

        Assert.False(grep.Matches(in envMatchingText, &SafeFormatter));
        Assert.True(grep.Matches(in envDifferentText, &SafeFormatter));
    }

    [Fact]
    public void Tier2_InvertMatch_NullFormatterFailsClosed()
    {
        var grep = new EventSemanticGrepDescriptor("Pattern", invertMatch: true);
        var env = new EventEnvelope();

        // Null formatter must fail closed (return false) even when InvertMatch is true
        Assert.False(grep.Matches(in env, null));
    }
}
