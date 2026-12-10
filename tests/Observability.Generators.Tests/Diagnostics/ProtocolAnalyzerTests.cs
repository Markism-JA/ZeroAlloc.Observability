using Microsoft.CodeAnalysis;
using Observability.Generators.Analyzers;

namespace Observability.Generators.Tests.Diagnostics;

public sealed class ProtocolAnalyzerTests
{
    #region Template & Metric ID Uniqueness (OBS001, OBS002)

    [Fact]
    public void OBS001_DuplicateEffectiveTemplateId_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            [TelemetryGroup("Network", GroupId = 1)]
            public static partial class NetworkEvents
            {
                [TelemetryEvent(0x00010010)]
                public static partial void FirstEvent(this in HighwayProbeContext ctx);

                [TelemetryEvent(0x00010010)]
                public static partial void SecondEvent(this in HighwayProbeContext ctx);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs001 = diags.FirstOrDefault(d => d.Id == "OBS001");
        Assert.NotNull(obs001);
        Assert.Equal(DiagnosticSeverity.Error, obs001.Severity);
    }

    [Fact]
    public void OBS002_DuplicateMetricTypeId_EmitsDiagnostic()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric(0x0500, "metric_a")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct MetricA { public ulong Val; }

            [TelemetryMetric(0x0500, "metric_b")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct MetricB { public ulong Val; }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs002 = diags.FirstOrDefault(d => d.Id == "OBS002");
        Assert.NotNull(obs002);
        Assert.Equal(DiagnosticSeverity.Error, obs002.Severity);
    }

    #endregion

    #region BitField Bounds, Collisions & Floats (OBS003, OBS004, OBS006)

    [Theory]
    [InlineData(64, 1, 0)] // Offset >= 64
    [InlineData(60, 5, 0)] // Offset + Width (65) > 64
    [InlineData(0, 0, 0)] // Width == 0
    [InlineData(0, 65, 0)] // Width > 64
    [InlineData(0, 16, 2)] // ArgIndex > 1
    [InlineData(0, 40, 0)] // Width (40) > native width of uint (32)
    public void OBS003_InvalidBitFieldBounds_ManualMode_EmitsDiagnostic(
        byte offset,
        byte width,
        byte argIndex
    )
    {
        string source = $$"""
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void BadBounds(
                    this in HighwayProbeContext ctx,
                    [BitField({{offset}}, {{width}}, ArgIndex = {{argIndex}})] uint field
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs003 = diags.FirstOrDefault(d => d.Id == "OBS003");
        Assert.NotNull(obs003);
        Assert.Equal(DiagnosticSeverity.Error, obs003.Severity);
    }

    [Fact]
    public void OBS003_InvalidBitFieldBounds_SequentialMode_RequestedWidthExceedsNative_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void BadSequentialWidth(
                    this in HighwayProbeContext ctx,
                    [BitField(10)] byte field // byte is 8 bits, 10 is illegal
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs003 = diags.FirstOrDefault(d => d.Id == "OBS003");
        Assert.NotNull(obs003);
        Assert.Equal(DiagnosticSeverity.Error, obs003.Severity);
    }

    [Fact]
    public void OBS004_OverlappingBitFields_ManualMode_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void OverlappingEvent(
                    this in HighwayProbeContext ctx,
                    [BitField(0, 16, ArgIndex = 0)] ushort port,
                    [BitField(12, 16, ArgIndex = 0)] ushort flags // Overlaps bits 12..15
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs004 = diags.FirstOrDefault(d => d.Id == "OBS004");
        Assert.NotNull(obs004);
        Assert.Equal(DiagnosticSeverity.Error, obs004.Severity);
    }

    [Theory]
    [InlineData("float", 16)] // Float must be exactly 32 bits
    [InlineData("double", 32)] // Double must be exactly 64 bits
    public void OBS006_FloatingPointWidthMismatch_EmitsDiagnostic(string typeName, byte width)
    {
        string source = $$"""
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void FloatMismatch(
                    this in HighwayProbeContext ctx,
                    [BitField({{width}})] {{typeName}} value
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs006 = diags.FirstOrDefault(d => d.Id == "OBS006");
        Assert.NotNull(obs006);
        Assert.Equal(DiagnosticSeverity.Error, obs006.Severity);
    }

    #endregion

    #region Packing Rules, Capacity & Rollover (OBS022, OBS023)

    [Fact]
    public void OBS022_PayloadExceedsEnvelopeCapacity_SequentialMode_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void OversizedEvent(
                    this in HighwayProbeContext ctx,
                    ulong word0, // 64 bits in Arg0
                    ulong word1, // 64 bits in Arg1
                    byte overflow // Exceeds 128-bit envelope
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs022 = diags.FirstOrDefault(d => d.Id == "OBS022");
        Assert.NotNull(obs022);
        Assert.Equal(DiagnosticSeverity.Error, obs022.Severity);
    }

    [Fact]
    public void CleanRollover_BetweenArg0AndArg1_PassesWithoutDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void CleanRolloverEvent(
                    this in HighwayProbeContext ctx,
                    [BitField(48)] ulong header, // 48 bits in Arg0 (16 remaining)
                    uint payload                  // 32 bits cannot fit in 16 -> rolls to Arg1 bit 0
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        Assert.Empty(diags);
    }

    [Fact]
    public void OBS023_MixedPackingModesForbidden_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void MixedEvent(
                    this in HighwayProbeContext ctx,
                    [BitField(0, 16, ArgIndex = 0)] ushort manualField,
                    [BitField(8)] byte sequentialField
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs023 = diags.FirstOrDefault(d => d.Id == "OBS023");
        Assert.NotNull(obs023);
        Assert.Equal(DiagnosticSeverity.Error, obs023.Severity);
    }

    #endregion

    #region Band Context & Method Invariants (OBS005, OBS007, OBS008, OBS014, OBS015, OBS016)

    [Fact]
    public void OBS005_UnsupportedType_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void BadType(
                    this in HighwayProbeContext ctx,
                    decimal amount // decimal is unsupported
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs005 = diags.FirstOrDefault(d => d.Id == "OBS005");
        Assert.NotNull(obs005);
        Assert.Equal(DiagnosticSeverity.Error, obs005.Severity);
    }

    [Fact]
    public void OBS007_ContainingClass_NotStaticOrPartial_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public class NonStaticEvents
            {
                [TelemetryEvent(1)]
                public static partial void TestEvent(this in HighwayProbeContext ctx);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs007 = diags.FirstOrDefault(d => d.Id == "OBS007");
        Assert.NotNull(obs007);
        Assert.Equal(DiagnosticSeverity.Error, obs007.Severity);
    }

    [Fact]
    public void OBS008_InvalidMethodIdentifier_UnicodeName_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void Event_Café(this in HighwayProbeContext ctx);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs008 = diags.FirstOrDefault(d => d.Id == "OBS008");
        Assert.NotNull(obs008);
        Assert.Equal(DiagnosticSeverity.Error, obs008.Severity);
    }

    [Fact]
    public void OBS008_InvalidParameterIdentifier_UnicodeName_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void ValidEvent(this in HighwayProbeContext ctx, uint café);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs008 = diags.FirstOrDefault(d => d.Id == "OBS008");
        Assert.NotNull(obs008);
        Assert.Equal(DiagnosticSeverity.Error, obs008.Severity);
    }

    [Fact]
    public void OBS014_ContextParameter_MissingThisIn_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void MissingThisIn(HighwayProbeContext ctx);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs014 = diags.FirstOrDefault(d => d.Id == "OBS014");
        Assert.NotNull(obs014);
        Assert.Equal(DiagnosticSeverity.Error, obs014.Severity);
    }

    [Theory]
    [InlineData("HighwayProbeContext", "bool")] // Highway must return void
    [InlineData("OutOfBandProbeContext", "void")] // OutOfBand must return bool
    public void OBS015_InvalidReturnTypeForBand_EmitsDiagnostic(
        string contextType,
        string returnType
    )
    {
        string source = $$"""
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial {{returnType}} BadReturn(this in {{contextType}} ctx);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs015 = diags.FirstOrDefault(d => d.Id == "OBS015");
        Assert.NotNull(obs015);
        Assert.Equal(DiagnosticSeverity.Error, obs015.Severity);
    }

    [Fact]
    public void OBS016_BitFieldOnContextParameter_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent(1)]
                public static partial void BitFieldOnContext(
                    [BitField(16)] this in HighwayProbeContext ctx
                );
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs016 = diags.FirstOrDefault(d => d.Id == "OBS016");
        Assert.NotNull(obs016);
        Assert.Equal(DiagnosticSeverity.Error, obs016.Severity);
    }

    #endregion

    #region Metric Struct Invariants (OBS010, OBS011, OBS012, OBS019, OBS020, OBS021)

    [Fact]
    public void OBS010_MetricPayloadExceeds64Bytes_EmitsDiagnostic()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_oversized")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct OversizedMetric
            {
                public ulong F1;
                public ulong F2;
                public ulong F3;
                public ulong F4;
                public ulong F5;
                public ulong F6;
                public ulong F7;
                public ulong F8; // 64 bytes
                public byte F9;  // 65th byte exceeds L1 cache line capacity
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs010 = diags.FirstOrDefault(d => d.Id == "OBS010");
        Assert.NotNull(obs010);
        Assert.Equal(DiagnosticSeverity.Error, obs010.Severity);
    }

    [Fact]
    public void OBS011_MetricStructNotPacked_EmitsDiagnostic()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_unpacked")]
            [StructLayout(LayoutKind.Sequential)] // Missing Pack = 1
            public partial struct UnpackedMetric { public ulong Val; }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs011 = diags.FirstOrDefault(d => d.Id == "OBS011");
        Assert.NotNull(obs011);
        Assert.Equal(DiagnosticSeverity.Error, obs011.Severity);
    }

    [Fact]
    public void OBS012_StructContainsManagedReferences_EmitsDiagnostic()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_managed")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct ManagedMetric
            {
                public ulong Id;
                public string Name; // Non-blittable reference
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs012 = diags.FirstOrDefault(d => d.Id == "OBS012");
        Assert.NotNull(obs012);
        Assert.Equal(DiagnosticSeverity.Error, obs012.Severity);
    }

    [Fact]
    public void OBS019_OBS020_OBS021_MetricStructuralInvariants_EmitDiagnostics()
    {
        const string nonPartialSource = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_non_partial")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public struct NonPartialMetric { public ulong Val; } // Missing partial
            """;

        var diagsNonPartial = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(
            nonPartialSource
        );
        Assert.Contains(diagsNonPartial, d => d.Id == "OBS019");

        const string genericSource = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_generic")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct GenericMetric<T> where T : unmanaged { public T Val; }
            """;

        var diagsGeneric = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(
            genericSource
        );
        Assert.Contains(diagsGeneric, d => d.Id == "OBS020");

        const string nestedSource = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            public static class Container
            {
                [TelemetryMetric("table_nested")]
                [StructLayout(LayoutKind.Sequential, Pack = 1)]
                public partial struct NestedMetric { public ulong Val; }
            }
            """;

        var diagsNested = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(
            nestedSource
        );
        Assert.Contains(diagsNested, d => d.Id == "OBS021");
    }

    #endregion

    [Fact]
    public void OBS027_EventClassCannotBeNested_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class OuterContainer
            {
                public static partial class NestedEvents
                {
                    [TelemetryEvent(1)]
                    public static partial void NestedEvent(this in HighwayProbeContext ctx);
                }
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<ObservabilityProtocolAnalyzer>(source);

        var obs027 = diags.FirstOrDefault(d => d.Id == "OBS027");
        Assert.NotNull(obs027);
        Assert.Equal(DiagnosticSeverity.Error, obs027.Severity);
        Assert.Contains("NestedEvents", obs027.GetMessage());
    }
}
