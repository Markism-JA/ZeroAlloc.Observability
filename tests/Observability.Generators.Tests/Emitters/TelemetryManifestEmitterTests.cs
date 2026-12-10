using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Observability.Generators.Tests.Emitters;

public sealed class TelemetryManifestEmitterTests
{
    private static JsonElement CompileAndExtractManifestRoot(string source)
    {
        var (diagnostics, sources, compilation) = TestCompilationHelper.RunGenerator(
            source,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitTelemetryManifest"] = "true",
                ["build_property.ObservabilityEmitProbeExtensions"] = "true",
                ["build_property.ObservabilityEmitClickHouseDdl"] = "false",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var manifestSource = sources.FirstOrDefault(s =>
            s.HintName.EndsWith("TelemetryManifest.g.cs")
        );
        Assert.NotNull(manifestSource.SourceText);

        var assembly = TestCompilationHelper.CompileToAssembly(compilation);
        Assert.NotNull(assembly);

        var manifestType = assembly.GetType("Observability.Generated.TelemetryManifest");
        Assert.NotNull(manifestType);

        var jsonField = manifestType.GetField("JsonSchema");
        Assert.NotNull(jsonField);

        string json = (string)jsonField.GetValue(null)!;
        Assert.False(string.IsNullOrWhiteSpace(json));

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    #region 1. Explicit Ids, Manual Packing, Scalar & Flags Enums

    private const string ExplicitAndEnumTelemetrySource = """
        using System;
        using System.Runtime.InteropServices;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Engine.Diagnostics;

        public enum ExecutionState : byte
        {
            Stopped = 0,
            Starting = 1,
            Running = 2
        }

        [Flags]
        public enum ChannelFlags : byte
        {
            None = 0,
            Encrypted = 1,
            Compressed = 2,
            Authenticated = 4
        }

        [TelemetryGroup("Kernel", GroupId = 0x0001)]
        public static partial class KernelEvents
        {
            [TelemetryEvent(0x00010020, "State {state} with flags {flags} tick {tickNs}", Level = DiagnosticLevel.Warning)]
            public static partial void SystemTransitioned(
                this HighwayProbeContext ctx,
                [BitField(0, 8, ArgIndex = 0)] ExecutionState state,
                [BitField(8, 8, ArgIndex = 0)] ChannelFlags flags,
                [BitField(0, 64, ArgIndex = 1)] ulong tickNs
            );
        }

        [TelemetryMetric(0x00000101, "metrics_kernel_vitals")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct KernelVitalsMetric
        {
            public ulong UptimeNs;
            public float CpuLoad;
            public ushort ThreadCount;
            public byte NodeState;
        }
        """;

    [Fact]
    public void Manifest_ExplicitIds_ManualPacking_AndEnums_EmitsRichMetadata()
    {
        var root = CompileAndExtractManifestRoot(ExplicitAndEnumTelemetrySource);

        Assert.Equal("1.0.0", root.GetProperty("version").GetString());

        // 1. Verify Event
        var events = root.GetProperty("events");
        Assert.Equal(1, events.GetArrayLength());

        var ev = events[0];
        Assert.Equal(0x00010020U, ev.GetProperty("templateId").GetUInt32());
        Assert.Equal("0x00010020", ev.GetProperty("templateIdHex").GetString());
        Assert.Equal("Kernel", ev.GetProperty("groupName").GetString());
        Assert.Equal(1U, ev.GetProperty("groupId").GetUInt32());
        Assert.Equal("0x00000001", ev.GetProperty("groupIdHex").GetString());
        Assert.Equal("KernelEvents", ev.GetProperty("containingClass").GetString());
        Assert.Equal("SystemTransitioned", ev.GetProperty("methodName").GetString());
        Assert.Equal(3, ev.GetProperty("level").GetInt32()); // Warning = 3
        Assert.Equal("WARN", ev.GetProperty("levelName").GetString());
        Assert.Equal(
            "State {state} with flags {flags} tick {tickNs}",
            ev.GetProperty("format").GetString()
        );

        // 2. Verify Parameters
        var parameters = ev.GetProperty("parameters");
        Assert.Equal(3, parameters.GetArrayLength());

        // Param 0: Scalar Enum
        var p0 = parameters[0];
        Assert.Equal("state", p0.GetProperty("name").GetString());
        Assert.Equal(0, p0.GetProperty("argIndex").GetInt32());
        Assert.Equal(0, p0.GetProperty("bitOffset").GetInt32());
        Assert.Equal(8, p0.GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xFF", p0.GetProperty("bitMaskHex").GetString());
        Assert.True(p0.GetProperty("isEnum").GetBoolean());
        Assert.False(p0.GetProperty("isFlags").GetBoolean());

        var p0Enum = p0.GetProperty("enumValues");
        Assert.Equal(0, p0Enum.GetProperty("Stopped").GetInt64());
        Assert.Equal(1, p0Enum.GetProperty("Starting").GetInt64());
        Assert.Equal(2, p0Enum.GetProperty("Running").GetInt64());

        // Param 1: Flags Enum
        var p1 = parameters[1];
        Assert.Equal("flags", p1.GetProperty("name").GetString());
        Assert.Equal(0, p1.GetProperty("argIndex").GetInt32());
        Assert.Equal(8, p1.GetProperty("bitOffset").GetInt32());
        Assert.Equal(8, p1.GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xFF", p1.GetProperty("bitMaskHex").GetString());
        Assert.True(p1.GetProperty("isEnum").GetBoolean());
        Assert.True(p1.GetProperty("isFlags").GetBoolean());

        var p1Enum = p1.GetProperty("enumValues");
        Assert.Equal(0, p1Enum.GetProperty("None").GetInt64());
        Assert.Equal(1, p1Enum.GetProperty("Encrypted").GetInt64());
        Assert.Equal(2, p1Enum.GetProperty("Compressed").GetInt64());
        Assert.Equal(4, p1Enum.GetProperty("Authenticated").GetInt64());

        // Param 2: ulong tickNs on Arg1
        var p2 = parameters[2];
        Assert.Equal("tickNs", p2.GetProperty("name").GetString());
        Assert.Equal(1, p2.GetProperty("argIndex").GetInt32());
        Assert.Equal(0, p2.GetProperty("bitOffset").GetInt32());
        Assert.Equal(64, p2.GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xFFFFFFFFFFFFFFFF", p2.GetProperty("bitMaskHex").GetString());

        // 3. Verify Metric Struct
        var metrics = root.GetProperty("metrics");
        Assert.Equal(1, metrics.GetArrayLength());

        var m = metrics[0];
        Assert.Equal(0x00000101U, m.GetProperty("metricTypeId").GetUInt32());
        Assert.Equal("0x00000101", m.GetProperty("metricTypeIdHex").GetString());
        Assert.Equal("KernelVitalsMetric", m.GetProperty("structName").GetString());
        Assert.Equal("Engine.Diagnostics", m.GetProperty("namespace").GetString());
        Assert.Equal("metrics_kernel_vitals", m.GetProperty("tableName").GetString());
        Assert.Equal(15, m.GetProperty("payloadSize").GetInt32()); // 8 + 4 + 2 + 1 = 15

        var fields = m.GetProperty("fields");
        Assert.Equal(4, fields.GetArrayLength());

        Assert.Equal("UptimeNs", fields[0].GetProperty("name").GetString());
        Assert.Equal(0, fields[0].GetProperty("byteOffset").GetInt32());
        Assert.Equal(8, fields[0].GetProperty("byteSize").GetInt32());
        Assert.Equal("UInt64", fields[0].GetProperty("clickHouseType").GetString());

        Assert.Equal("CpuLoad", fields[1].GetProperty("name").GetString());
        Assert.Equal(8, fields[1].GetProperty("byteOffset").GetInt32());
        Assert.Equal(4, fields[1].GetProperty("byteSize").GetInt32());
        Assert.Equal("Float32", fields[1].GetProperty("clickHouseType").GetString());

        Assert.Equal("ThreadCount", fields[2].GetProperty("name").GetString());
        Assert.Equal(12, fields[2].GetProperty("byteOffset").GetInt32());
        Assert.Equal(2, fields[2].GetProperty("byteSize").GetInt32());
        Assert.Equal("UInt16", fields[2].GetProperty("clickHouseType").GetString());

        Assert.Equal("NodeState", fields[3].GetProperty("name").GetString());
        Assert.Equal(14, fields[3].GetProperty("byteOffset").GetInt32());
        Assert.Equal(1, fields[3].GetProperty("byteSize").GetInt32());
        Assert.Equal("UInt8", fields[3].GetProperty("clickHouseType").GetString());
    }

    #endregion

    #region 2. Category 2: Constrained Sequential Packing with Envelope Rollover

    private const string ConstrainedSequentialSource = """
        using System;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Engine.Diagnostics;

        [TelemetryGroup("Pipeline", GroupId = 3)]
        public static partial class PipelineEvents
        {
            [TelemetryEvent("Dispatched {traceId} to worker {workerId} priority {priority} queued {queueLen}", Level = DiagnosticLevel.Info)]
            public static partial void TaskDispatched(
                this HighwayProbeContext ctx,
                [BitField(48)] ulong traceId,   // Arg0: 0..47
                [BitField(10)] uint workerId,   // Arg0: 48..57
                [BitField(4)] byte priority,    // Arg0: 58..61
                [BitField(16)] ushort queueLen  // Rollover to Arg1: 0..15
            );
        }
        """;

    [Fact]
    public void Manifest_ConstrainedSequentialPacking_ReflectsAccurateRolloverOffsets()
    {
        var root = CompileAndExtractManifestRoot(ConstrainedSequentialSource);

        var ev = root.GetProperty("events")[0];
        var parameters = ev.GetProperty("parameters");
        Assert.Equal(4, parameters.GetArrayLength());

        // traceId: 48 bits @ Arg0:0
        Assert.Equal("traceId", parameters[0].GetProperty("name").GetString());
        Assert.Equal(0, parameters[0].GetProperty("argIndex").GetInt32());
        Assert.Equal(0, parameters[0].GetProperty("bitOffset").GetInt32());
        Assert.Equal(48, parameters[0].GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xFFFFFFFFFFFF", parameters[0].GetProperty("bitMaskHex").GetString());

        // workerId: 10 bits @ Arg0:48
        Assert.Equal("workerId", parameters[1].GetProperty("name").GetString());
        Assert.Equal(0, parameters[1].GetProperty("argIndex").GetInt32());
        Assert.Equal(48, parameters[1].GetProperty("bitOffset").GetInt32());
        Assert.Equal(10, parameters[1].GetProperty("bitWidth").GetInt32());
        Assert.Equal("0x3FF", parameters[1].GetProperty("bitMaskHex").GetString());

        // priority: 4 bits @ Arg0:58
        Assert.Equal("priority", parameters[2].GetProperty("name").GetString());
        Assert.Equal(0, parameters[2].GetProperty("argIndex").GetInt32());
        Assert.Equal(58, parameters[2].GetProperty("bitOffset").GetInt32());
        Assert.Equal(4, parameters[2].GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xF", parameters[2].GetProperty("bitMaskHex").GetString());

        // queueLen: 16 bits rolled over @ Arg1:0
        Assert.Equal("queueLen", parameters[3].GetProperty("name").GetString());
        Assert.Equal(1, parameters[3].GetProperty("argIndex").GetInt32());
        Assert.Equal(0, parameters[3].GetProperty("bitOffset").GetInt32());
        Assert.Equal(16, parameters[3].GetProperty("bitWidth").GetInt32());
        Assert.Equal("0xFFFF", parameters[3].GetProperty("bitMaskHex").GetString());
    }

    #endregion

    #region 3. Category 3: Fully Automatic Mode & FNV-1a Hashing

    private const string FullyAutomaticSource = """
        using System;
        using System.Runtime.InteropServices;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Engine.Diagnostics;

        [TelemetryGroup("Session")]
        public static partial class SessionEvents
        {
            [TelemetryEvent("Peer {peerId} port {port} secure={isSecure} latency={pingMs}", Level = DiagnosticLevel.Info)]
            public static partial void PeerConnected(
                this HighwayProbeContext ctx,
                ulong peerId,      // 64 bits -> Arg0: 0..63
                ushort port,       // 16 bits -> Arg1: 0..15 (Rollover)
                bool isSecure,     // 1 bit   -> Arg1: 16..16
                float pingMs       // 32 bits -> Arg1: 17..48
            );
        }

        [TelemetryMetric("metrics_session_summary")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct SessionSummaryMetric
        {
            public ulong ActiveSessions;
            public uint HandshakesPerSecond;
        }
        """;

    [Fact]
    public void Manifest_FullyAutomaticMode_DerivesNaturalBitsAndDeterministicHashes()
    {
        var root = CompileAndExtractManifestRoot(FullyAutomaticSource);

        uint expectedEventId = TelemetryHasher.Hash32("Session.PeerConnected");
        uint expectedGroupId = TelemetryHasher.Hash32("Session");
        uint expectedMetricId = TelemetryHasher.Hash32("metrics_session_summary");

        // 1. Verify Auto-Hashed Event
        var ev = root.GetProperty("events")[0];
        Assert.Equal(expectedEventId, ev.GetProperty("templateId").GetUInt32());
        Assert.Equal($"0x{expectedEventId:X8}", ev.GetProperty("templateIdHex").GetString());
        Assert.Equal(expectedGroupId, ev.GetProperty("groupId").GetUInt32());
        Assert.Equal($"0x{expectedGroupId:X8}", ev.GetProperty("groupIdHex").GetString());

        var parameters = ev.GetProperty("parameters");
        Assert.Equal(4, parameters.GetArrayLength());

        // peerId: 64 bits on Arg0
        Assert.Equal("peerId", parameters[0].GetProperty("name").GetString());
        Assert.Equal(0, parameters[0].GetProperty("argIndex").GetInt32());
        Assert.Equal(0, parameters[0].GetProperty("bitOffset").GetInt32());
        Assert.Equal(64, parameters[0].GetProperty("bitWidth").GetInt32());

        // port: 16 bits on Arg1 offset 0
        Assert.Equal("port", parameters[1].GetProperty("name").GetString());
        Assert.Equal(1, parameters[1].GetProperty("argIndex").GetInt32());
        Assert.Equal(0, parameters[1].GetProperty("bitOffset").GetInt32());
        Assert.Equal(16, parameters[1].GetProperty("bitWidth").GetInt32());

        // isSecure: 1 bit on Arg1 offset 16
        Assert.Equal("isSecure", parameters[2].GetProperty("name").GetString());
        Assert.Equal(1, parameters[2].GetProperty("argIndex").GetInt32());
        Assert.Equal(16, parameters[2].GetProperty("bitOffset").GetInt32());
        Assert.Equal(1, parameters[2].GetProperty("bitWidth").GetInt32());

        // pingMs: 32 bits on Arg1 offset 17
        Assert.Equal("pingMs", parameters[3].GetProperty("name").GetString());
        Assert.Equal(1, parameters[3].GetProperty("argIndex").GetInt32());
        Assert.Equal(17, parameters[3].GetProperty("bitOffset").GetInt32());
        Assert.Equal(32, parameters[3].GetProperty("bitWidth").GetInt32());

        // 2. Verify Auto-Hashed Metric
        var metric = root.GetProperty("metrics")[0];
        Assert.Equal(expectedMetricId, metric.GetProperty("metricTypeId").GetUInt32());
        Assert.Equal($"0x{expectedMetricId:X8}", metric.GetProperty("metricTypeIdHex").GetString());
        Assert.Equal("SessionSummaryMetric", metric.GetProperty("structName").GetString());
        Assert.Equal("metrics_session_summary", metric.GetProperty("tableName").GetString());
        Assert.Equal(12, metric.GetProperty("payloadSize").GetInt32()); // 8 + 4
    }

    #endregion

    #region 4. JSON Escaping & Special Character Safety

    private const string JsonEscapedTelemetrySource = """
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Engine.Diagnostics;

        public static partial class QuotedEvents
        {
            [TelemetryEvent("Path \"C:\\app\\data\" user={username}", Level = DiagnosticLevel.Info)]
            public static partial void PathLogged(
                this HighwayProbeContext ctx,
                [BitField(0, 32, ArgIndex = 0)] uint username
            );
        }
        """;

    [Fact]
    public void Manifest_EscapesQuotesAndBackslashesInFormatStrings()
    {
        var root = CompileAndExtractManifestRoot(JsonEscapedTelemetrySource);

        var ev = root.GetProperty("events")[0];
        string format = ev.GetProperty("format").GetString()!;

        // Verifies the JSON payload unescaped properly via System.Text.Json
        Assert.Equal("Path \"C:\\app\\data\" user={username}", format);
    }

    #endregion
}
