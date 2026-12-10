using Microsoft.CodeAnalysis;

namespace Observability.Generators.Tests.Emitters;

public sealed class ProbeExtensionsEmitterTests
{
    #region Category 1: Fully Manual Packing ([BitField(offset, width, ArgIndex)])

    private const string ManualPackingSource = """
        using System;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;
        using Observability.Probe.Primitives.Events.OutOfBand;

        namespace Engine.Diagnostics;

        [TelemetryGroup("Network", GroupId = 1)]
        public static partial class NetworkEvents
        {
            [TelemetryEvent(0x00010010, "Peer {peerId} Ch {channel} Speed {speed}", Level = DiagnosticLevel.Info)]
            public static partial void PeerUpdated(
                this HighwayProbeContext ctx,
                [BitField(0, 16, ArgIndex = 0)] ushort peerId,
                [BitField(16, 8, ArgIndex = 0)] byte channel,
                [BitField(24, 1, ArgIndex = 0)] bool isEncrypted,
                [BitField(0, 32, ArgIndex = 1)] float speed,
                [BitField(32, 16, ArgIndex = 1)] short latencyDelta
            );

            [TelemetryEvent(0x00010020, "Transaction {txId} failed with code {reasonCode}", Level = DiagnosticLevel.Warning)]
            public static partial bool TryTransactionFailed(
                this OutOfBandProbeContext ctx,
                [BitField(0, 64, ArgIndex = 0)] ulong txId,
                [BitField(0, 32, ArgIndex = 1)] int reasonCode
            );
        }
        """;

    [Fact]
    public void Category1_ManualPacking_GeneratesDualOverloadsAndTimestampVariants()
    {
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(
            ManualPackingSource
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var extensionSource = sources.FirstOrDefault(s =>
            s.HintName.EndsWith("GeneratedProbeExtensions.g.cs")
        );
        Assert.NotNull(extensionSource.SourceText);
        string code = extensionSource.SourceText.ToString();

        // 1. Managed partial implementation forwards to in ctx.Native
        Assert.Contains(
            "public static partial void PeerUpdated(this HighwayProbeContext ctx, ushort peerId, byte channel, bool isEncrypted, float speed, short latencyDelta)",
            code
        );
        Assert.Contains(
            "PeerUpdated(in ctx.Native, peerId, channel, isEncrypted, speed, latencyDelta);",
            code
        );

        // 2. Native overload contains the bit packing and direct TryEmit
        Assert.Contains(
            "public static void PeerUpdated(this in NativeHighwayProbeContext ctx, ushort peerId, byte channel, bool isEncrypted, float speed, short latencyDelta)",
            code
        );
        Assert.Contains("ctx.TryEmit((DiagnosticLevel)4, 0x00010010U, arg0, arg1);", code);

        // 3. Managed timestamp overload forwards to native timestamp overload
        Assert.Contains(
            "public static void PeerUpdated(this HighwayProbeContext ctx, long timestampNs, ushort peerId, byte channel, bool isEncrypted, float speed, short latencyDelta)",
            code
        );
        Assert.Contains(
            "PeerUpdated(in ctx.Native, timestampNs, peerId, channel, isEncrypted, speed, latencyDelta);",
            code
        );

        // 4. Native timestamp overload
        Assert.Contains(
            "public static void PeerUpdated(this in NativeHighwayProbeContext ctx, long timestampNs, ushort peerId, byte channel, bool isEncrypted, float speed, short latencyDelta)",
            code
        );
        Assert.Contains(
            "ctx.TryEmit((DiagnosticLevel)4, 0x00010010U, timestampNs, arg0, arg1);",
            code
        );

        // 5. Out-of-band managed partial implementation
        Assert.Contains(
            "public static partial bool TryTransactionFailed(this OutOfBandProbeContext ctx, ulong txId, int reasonCode)",
            code
        );
        Assert.Contains("return TryTransactionFailed(in ctx.Native, txId, reasonCode);", code);

        // 6. Out-of-band native overload
        Assert.Contains(
            "public static bool TryTransactionFailed(this in NativeOutOfBandProbeContext ctx, ulong txId, int reasonCode)",
            code
        );
        Assert.Contains("return ctx.TryEmit((DiagnosticLevel)3, 0x00010020U, arg0, arg1);", code);

        // 7. Exact manual bit packing expressions
        Assert.Contains("arg0 |= (((ulong)(ushort)peerId) & 0xFFFFUL) << 0;", code);
        Assert.Contains("arg0 |= (((ulong)(byte)channel) & 0xFFUL) << 16;", code);
        Assert.Contains("arg0 |= ((isEncrypted ? 1UL : 0UL) & 0x1UL) << 24;", code);
        Assert.Contains(
            "arg1 |= (((ulong)global::System.BitConverter.SingleToUInt32Bits(speed)) & 0xFFFFFFFFUL) << 0;",
            code
        );
        Assert.Contains("arg1 |= (((ulong)(ushort)latencyDelta) & 0xFFFFUL) << 32;", code);
        Assert.Contains("arg0 |= (((ulong)txId) & 0xFFFFFFFFFFFFFFFFUL) << 0;", code);
        Assert.Contains("arg1 |= (((ulong)(uint)reasonCode) & 0xFFFFFFFFUL) << 0;", code);

        // 8. Verify in-memory compilation
        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);
        Assert.NotNull(assembly);
    }

    #endregion

    #region Category 2: Constrained Sequential Packing ([BitField(width)])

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
            // Custom bit-widths with sequential auto-offsetting and automatic rollover to Arg1
            [TelemetryEvent(0x00030010, Level = DiagnosticLevel.Info)]
            public static partial void TaskDispatched(
                this HighwayProbeContext ctx,
                [BitField(48)] ulong traceId,
                [BitField(10)] uint workerId,
                [BitField(4)] byte priority,
                [BitField(16)] ushort queueLen
            );
        }
        """;

    [Fact]
    public void Category2_ConstrainedSequentialPacking_CalculatesOffsetsAndRollsOverCleanly()
    {
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(
            ConstrainedSequentialSource
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var extensionSource = sources.FirstOrDefault(s =>
            s.HintName.EndsWith("GeneratedProbeExtensions.g.cs")
        );
        Assert.NotNull(extensionSource.SourceText);
        string code = extensionSource.SourceText.ToString();

        // 1. Bit packing expressions inside Native overload
        Assert.Contains("arg0 |= (((ulong)traceId) & 0xFFFFFFFFFFFFUL) << 0;", code);
        Assert.Contains("arg0 |= (((ulong)(uint)workerId) & 0x3FFUL) << 48;", code);
        Assert.Contains("arg0 |= (((ulong)(byte)priority) & 0xFUL) << 58;", code);

        // 2. Arg1: queueLen rolls over to offset 0 because 16 bits > 2 remaining bits in Arg0
        Assert.Contains("arg1 |= (((ulong)(ushort)queueLen) & 0xFFFFUL) << 0;", code);

        // 3. Both overloads exist
        Assert.Contains(
            "public static partial void TaskDispatched(this HighwayProbeContext ctx",
            code
        );
        Assert.Contains(
            "public static void TaskDispatched(this in NativeHighwayProbeContext ctx",
            code
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);
        Assert.NotNull(assembly);
    }

    #endregion

    #region Category 3: Fully Automatic Packing (Zero Attributes + Auto-Hashed IDs)

    private const string FullyAutomaticSource = """
        using System;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;
        using Observability.Probe.Primitives.Events.OutOfBand;

        namespace Engine.Diagnostics;

        [TelemetryGroup("Session")]
        public static partial class SessionEvents
        {
            [TelemetryEvent("Peer {peerId} connected on port {port} secure={isSecure}", Level = DiagnosticLevel.Info)]
            public static partial void PeerConnected(
                this HighwayProbeContext ctx,
                ulong peerId,
                ushort port,
                bool isSecure,
                float pingMs
            );

            [TelemetryEvent("Heartbeat status {statusCode}", Level = DiagnosticLevel.Debug)]
            public static partial bool TryHeartbeat(
                this OutOfBandProbeContext ctx,
                uint statusCode
            );
        }
        """;

    [Fact]
    public void Category3_FullyAutomaticPacking_DerivesNaturalWidthsOffsetsAndAutoHashedIds()
    {
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(
            FullyAutomaticSource
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var extensionSource = sources.FirstOrDefault(s =>
            s.HintName.EndsWith("GeneratedProbeExtensions.g.cs")
        );
        Assert.NotNull(extensionSource.SourceText);
        string code = extensionSource.SourceText.ToString();

        // 1. Verify Auto-Hashed 32-bit FNV-1a IDs
        uint expectedPeerConnectedId = TelemetryHasher.Hash32("Session.PeerConnected");
        uint expectedHeartbeatId = TelemetryHasher.Hash32("Session.TryHeartbeat");

        Assert.Contains($"0x{expectedPeerConnectedId:X8}U", code);
        Assert.Contains($"0x{expectedHeartbeatId:X8}U", code);

        // 2. Arg0: ulong peerId takes all 64 bits of Arg0
        Assert.Contains("arg0 |= (((ulong)peerId) & 0xFFFFFFFFFFFFFFFFUL) << 0;", code);

        // 3. Arg1: port rolls over to offset 0, isSecure at offset 16, pingMs at offset 17
        Assert.Contains("arg1 |= (((ulong)(ushort)port) & 0xFFFFUL) << 0;", code);
        Assert.Contains("arg1 |= ((isSecure ? 1UL : 0UL) & 0x1UL) << 16;", code);
        Assert.Contains(
            "arg1 |= (((ulong)global::System.BitConverter.SingleToUInt32Bits(pingMs)) & 0xFFFFFFFFUL) << 17;",
            code
        );

        // 4. TryHeartbeat single parameter packing
        Assert.Contains("arg0 |= (((ulong)(uint)statusCode) & 0xFFFFFFFFUL) << 0;", code);

        // 5. Verify in-memory compilation
        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);
        Assert.NotNull(assembly);
    }

    #endregion

    #region Legacy & CS8795 Support

    private const string LegacyUncontextedTelemetrySource = """
        using System;
        using Observability.Core;
        using Observability.Core.Attributes;

        namespace Engine.Diagnostics;

        [TelemetryGroup("Legacy", GroupId = 2)]
        public static partial class LegacyEvents
        {
            [TelemetryEvent(0x00020030, "System checkpoint {checkpointId}", Level = DiagnosticLevel.Info)]
            public static partial void CheckpointPassed(
                [BitField(0, 64, ArgIndex = 0)] ulong checkpointId
            );
        }
        """;

    [Fact]
    public void Emit_Generates_Legacy_Extensions_For_Uncontexted_Events()
    {
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(
            LegacyUncontextedTelemetrySource
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var extensionSource = sources.FirstOrDefault(s =>
            s.HintName.EndsWith("GeneratedProbeExtensions.g.cs")
        );
        Assert.NotNull(extensionSource.SourceText);
        string code = extensionSource.SourceText.ToString();

        // 1. Obsolete Completion Stub
        Assert.Contains("public static partial class LegacyEvents", code);
        Assert.Contains(
            "[Obsolete(\"Direct invocation without context is disabled. Use ctx.CheckpointPassed(...) extension.\", true)]",
            code
        );
        Assert.Contains("public static partial void CheckpointPassed(ulong checkpointId)", code);

        // 2. Synthetic Extensions Class (contains both managed and native targets)
        Assert.Contains("public static class LegacyEventsTelemetryExtensions", code);
        Assert.Contains(
            "public static void CheckpointPassed(this HighwayProbeContext ctx, ulong checkpointId)",
            code
        );
        Assert.Contains(
            "public static void CheckpointPassed(this in NativeHighwayProbeContext ctx, ulong checkpointId)",
            code
        );
        Assert.Contains(
            "public static bool TryCheckpointPassed(this OutOfBandProbeContext ctx, ulong checkpointId)",
            code
        );
        Assert.Contains(
            "public static bool TryCheckpointPassed(this in NativeOutOfBandProbeContext ctx, ulong checkpointId)",
            code
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);
        Assert.NotNull(assembly);
    }

    #endregion
}
