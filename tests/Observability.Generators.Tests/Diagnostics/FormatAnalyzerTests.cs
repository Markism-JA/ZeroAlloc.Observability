using Microsoft.CodeAnalysis;
using Observability.Generators.Analyzers;

namespace Observability.Generators.Tests.Diagnostics;

public sealed class FormatAnalyzerTests
{
    #region Placeholders & Parameter Parity (OBS009, OBS024)

    [Fact]
    public void OBS009_InvalidFormatPlaceholder_WhenPlaceholderDoesNotExist_EmitsDiagnostic()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent("Worker {nonExistentWorkerId} active", Level = DiagnosticLevel.Info)]
                public static partial void WorkerActive(this HighwayProbeContext ctx, uint workerId);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<TelemetryEventFormatAnalyzer>(source);

        var obs009 = diags.FirstOrDefault(d => d.Id == "OBS009");
        Assert.NotNull(obs009);
        Assert.Equal(DiagnosticSeverity.Error, obs009.Severity);
    }

    [Fact]
    public void OBS024_UnreferencedBitFieldInFormat_WhenPackedFieldOmitted_EmitsWarning()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                // workerId is referenced, but laneId is packed and omitted from the template
                [TelemetryEvent("Worker {workerId} active", Level = DiagnosticLevel.Info)]
                public static partial void WorkerActive(this HighwayProbeContext ctx, uint workerId, ushort laneId);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<TelemetryEventFormatAnalyzer>(source);

        var obs024 = diags.FirstOrDefault(d => d.Id == "OBS024");
        Assert.NotNull(obs024);
        Assert.Equal(DiagnosticSeverity.Warning, obs024.Severity);
        Assert.Contains("laneId", obs024.GetMessage());
    }

    #endregion

    #region Specifier Compatibility & Type Checking (OBS025)

    [Theory]
    [InlineData("float", "X")]
    [InlineData("double", "X2")]
    [InlineData("bool", "X4")]
    [InlineData("bool", "size")]
    [InlineData("float", "size")]
    [InlineData("bool", "qty")]
    [InlineData("byte", "ms")]
    [InlineData("float", "ms")]
    [InlineData("uint", "F2")]
    [InlineData("bool", "F4")]
    [InlineData("uint", "UP/DOWN")]
    [InlineData("uint", "unknownSpec")]
    public void OBS025_IncompatibleFormatSpecifier_EmitsDiagnostic(
        string typeName,
        string specifier
    )
    {
        string source = $$"""
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent("Value is {val:{{specifier}}}", Level = DiagnosticLevel.Info)]
                public static partial void ValueReported(this HighwayProbeContext ctx, {{typeName}} val);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<TelemetryEventFormatAnalyzer>(source);

        var obs025 = diags.FirstOrDefault(d => d.Id == "OBS025");
        Assert.NotNull(obs025);
        Assert.Equal(DiagnosticSeverity.Error, obs025.Severity);
    }

    #endregion

    #region Boolean Toggles (OBS026)

    [Theory]
    [InlineData("UP")]
    [InlineData("UP/")]
    [InlineData("/DOWN")]
    [InlineData("A/B/C")]
    public void OBS026_MalformedBooleanToggleSpecifier_EmitsDiagnostic(string malformedToggle)
    {
        string source = $$"""
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public static partial class TestEvents
            {
                [TelemetryEvent("Link status is {isUp:{{malformedToggle}}}", Level = DiagnosticLevel.Info)]
                public static partial void LinkChanged(this HighwayProbeContext ctx, bool isUp);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<TelemetryEventFormatAnalyzer>(source);

        var obs026 = diags.FirstOrDefault(d => d.Id == "OBS026");
        Assert.NotNull(obs026);
        Assert.Equal(DiagnosticSeverity.Error, obs026.Severity);
    }

    #endregion

    #region Full Specifier Matrix (Happy Path)

    [Fact]
    public void ValidFormatStrings_WithAllSupportedSpecifiers_EmitZeroDiagnostics()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;

            namespace Engine.Telemetry;

            public enum EngineState : byte { Idle = 0, Running = 1 }

            public static partial class TestEvents
            {
                [TelemetryEvent("Worker {workerId:X2} lane {laneIndex:X4} packet {packetId:X8} trace {traceId:X}", Level = DiagnosticLevel.Info)]
                public static partial void HexEvent(
                    this HighwayProbeContext ctx,
                    byte workerId,
                    ushort laneIndex,
                    uint packetId,
                    ulong traceId
                );

                [TelemetryEvent("Buffer {bytes:size} processed {frames:qty} latency {durationNs:ms} wait {waitNs:us}", Level = DiagnosticLevel.Info)]
                public static partial void MetricEvent(
                    this HighwayProbeContext ctx,
                    ulong bytes,
                    uint frames,
                    ulong durationNs,
                    uint waitNs
                );

                [TelemetryEvent("Speed {speed:F2} ratio {ratio:F4} total {count:N2}", Level = DiagnosticLevel.Info)]
                public static partial void FloatEvent(
                    this HighwayProbeContext ctx,
                    float speed,
                    double ratio,
                    float count
                );

                [TelemetryEvent("Link {isUp:UP/DOWN} active {active:on/off} gate {open:enabled/disabled} state {running:true/false} mode {mode:X}", Level = DiagnosticLevel.Info)]
                public static partial void ToggleAndEnumEvent(
                    this HighwayProbeContext ctx,
                    bool isUp,
                    bool active,
                    bool open,
                    bool running,
                    EngineState mode
                );

                [TelemetryEvent("Escaped literal {{notAToken}} with value {val}", Level = DiagnosticLevel.Info)]
                public static partial void EscapedBracesEvent(this HighwayProbeContext ctx, int val);
            }
            """;

        var diags = AnalyzerTestHelper.RunAnalyzer<TelemetryEventFormatAnalyzer>(source);

        Assert.Empty(diags);
    }

    #endregion
}
