using Observability.Generators.Models;

namespace Observability.Generators.Tests.Parsing;

public sealed class EventParserTests
{
    [Fact]
    public void Parse_SequentialUntaggedParameters_AssignsMonotonicBitOffsets()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    uint orderId,
                    ushort regionCode,
                    byte channel,
                    bool isActive
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Empty(ev.Diagnostics);
        Assert.Equal(4, ev.Parameters.Length);

        // 1. orderId (uint: 32 bits) -> Arg0 [0..31]
        Assert.Equal("orderId", ev.Parameters[0].ParameterName);
        Assert.Equal(0, ev.Parameters[0].ArgIndex);
        Assert.Equal(0, ev.Parameters[0].Offset);
        Assert.Equal(32, ev.Parameters[0].Width);

        // 2. regionCode (ushort: 16 bits) -> Arg0 [32..47]
        Assert.Equal("regionCode", ev.Parameters[1].ParameterName);
        Assert.Equal(0, ev.Parameters[1].ArgIndex);
        Assert.Equal(32, ev.Parameters[1].Offset);
        Assert.Equal(16, ev.Parameters[1].Width);

        // 3. channel (byte: 8 bits) -> Arg0 [48..55]
        Assert.Equal("channel", ev.Parameters[2].ParameterName);
        Assert.Equal(0, ev.Parameters[2].ArgIndex);
        Assert.Equal(48, ev.Parameters[2].Offset);
        Assert.Equal(8, ev.Parameters[2].Width);

        // 4. isActive (bool: 1 bit) -> Arg0 [56..56]
        Assert.Equal("isActive", ev.Parameters[3].ParameterName);
        Assert.Equal(0, ev.Parameters[3].ArgIndex);
        Assert.Equal(56, ev.Parameters[3].Offset);
        Assert.Equal(1, ev.Parameters[3].Width);
    }

    [Fact]
    public void Parse_SemiAutomaticWidth_TruncatesWidthAndAdvancesCursor()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    [BitField(10)] uint workerId,
                    [BitField(6)] byte laneId,
                    bool active
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Empty(ev.Diagnostics);
        Assert.Equal(3, ev.Parameters.Length);

        Assert.Equal("workerId", ev.Parameters[0].ParameterName);
        Assert.Equal(0, ev.Parameters[0].ArgIndex);
        Assert.Equal(0, ev.Parameters[0].Offset);
        Assert.Equal(10, ev.Parameters[0].Width);

        Assert.Equal("laneId", ev.Parameters[1].ParameterName);
        Assert.Equal(0, ev.Parameters[1].ArgIndex);
        Assert.Equal(10, ev.Parameters[1].Offset);
        Assert.Equal(6, ev.Parameters[1].Width);

        Assert.Equal("active", ev.Parameters[2].ParameterName);
        Assert.Equal(0, ev.Parameters[2].ArgIndex);
        Assert.Equal(16, ev.Parameters[2].Offset);
        Assert.Equal(1, ev.Parameters[2].Width);
    }

    [Fact]
    public void Parse_CleanRollover_MovesParameterToArg1WithoutStraddling()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    [BitField(48)] ulong header,
                    uint payload
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Empty(ev.Diagnostics);
        Assert.Equal(2, ev.Parameters.Length);

        // header occupies 48 bits in Arg0 (remaining space: 16 bits)
        Assert.Equal(0, ev.Parameters[0].ArgIndex);
        Assert.Equal(0, ev.Parameters[0].Offset);
        Assert.Equal(48, ev.Parameters[0].Width);

        // payload (32 bits) cannot fit in the remaining 16 bits of Arg0.
        // It must roll over cleanly to bit 0 of Arg1.
        Assert.Equal(1, ev.Parameters[1].ArgIndex);
        Assert.Equal(0, ev.Parameters[1].Offset);
        Assert.Equal(32, ev.Parameters[1].Width);
    }

    [Fact]
    public void Parse_SequentialMode_Exceeding128Bits_EmitsOBS022()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    ulong word0,
                    ulong word1,
                    byte overflowField
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS022");
    }

    [Fact]
    public void Parse_MixingManualAndSequentialPacking_EmitsOBS023()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    [BitField(0, 16, ArgIndex = 0)] ushort explicitField,
                    [BitField(8)] byte sequentialField
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS023");
    }

    [Fact]
    public void Parse_RequestedWidthExceedingNativeWidth_EmitsOBS003()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    [BitField(40)] uint invalidUint
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS003");
    }

    [Fact]
    public void Parse_FloatingPointWidthMismatch_InSequentialMode_EmitsOBS006()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(
                    this HighwayProbeContext ctx,
                    [BitField(16)] float invalidFloat
                );
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS006");
    }

    [Fact]
    public void Parse_BandInvariants_HighwayAndOutOfBand_SupportsManagedAndNativeContexts()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void HighwayManaged(this HighwayProbeContext ctx, uint id);

                [TelemetryEvent(2)]
                public static partial void HighwayNative(this in NativeHighwayProbeContext ctx, uint id);

                [TelemetryEvent(3)]
                public static partial bool OobManaged(this OutOfBandProbeContext ctx, uint id);

                [TelemetryEvent(4)]
                public static partial bool OobNative(this in NativeOutOfBandProbeContext ctx, uint id);
            }
            """;

        var highwayManaged = ParserTestHelper.ParseEvent(source, "HighwayManaged");
        Assert.Equal(ProbeBandKind.Highway, highwayManaged.BandKind);
        Assert.Equal("void", highwayManaged.ReturnType);
        Assert.Equal("HighwayProbeContext", highwayManaged.ContextTypeName);
        Assert.True(highwayManaged.IsExtensionMethod);

        var highwayNative = ParserTestHelper.ParseEvent(source, "HighwayNative");
        Assert.Equal(ProbeBandKind.Highway, highwayNative.BandKind);
        Assert.Equal("void", highwayNative.ReturnType);
        Assert.Equal("NativeHighwayProbeContext", highwayNative.ContextTypeName);
        Assert.True(highwayNative.IsExtensionMethod);

        var oobManaged = ParserTestHelper.ParseEvent(source, "OobManaged");
        Assert.Equal(ProbeBandKind.OutOfBand, oobManaged.BandKind);
        Assert.Equal("bool", oobManaged.ReturnType);
        Assert.Equal("OutOfBandProbeContext", oobManaged.ContextTypeName);
        Assert.True(oobManaged.IsExtensionMethod);

        var oobNative = ParserTestHelper.ParseEvent(source, "OobNative");
        Assert.Equal(ProbeBandKind.OutOfBand, oobNative.BandKind);
        Assert.Equal("bool", oobNative.ReturnType);
        Assert.Equal("NativeOutOfBandProbeContext", oobNative.ContextTypeName);
        Assert.True(oobNative.IsExtensionMethod);
    }

    [Fact]
    public void Parse_FormatString_ValidatesPlaceholders_EmitsOBS009AndOBS024()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent("Worker {unknownField} active", Level = DiagnosticLevel.Info)]
                public static partial void TestEvent(this HighwayProbeContext ctx, byte workerId);
            }
            """;

        var ev = ParserTestHelper.ParseEvent(source);

        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS009");
        Assert.Contains(ev.Diagnostics, d => d.Id == "OBS024");
    }
}
