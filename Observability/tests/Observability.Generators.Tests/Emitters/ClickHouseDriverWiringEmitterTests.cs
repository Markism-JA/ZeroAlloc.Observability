using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Observability.Core.Metrics;
using Observability.Drivers.Egress.ClickHouse;

namespace Observability.Generators.Tests.Emitters;

public sealed class ClickHouseDriverWiringEmitterTests
{
    private const string _emittedSourceHintName = "ClickHouseDriverWiring.g.cs";

    #region 1. Source Generation & Syntax Tests

    [Fact]
    public void Emit_BasicMetric_GeneratesDispatcherAndManifestWithCleanCompilation()
    {
        // Arrange
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Telemetry.Metrics;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric("server_ping")]
            public partial struct ServerPingMetric
            {
                public ulong RoundTripTimeNs;
                public byte PacketLoss;
            }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert: Roslyn generator & compilation diagnostics
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == _emittedSourceHintName);
        string code = generated.SourceText.ToString();

        // 1. Event Row Binary Dispatcher verification
        Assert.Contains("public static unsafe class ClickHouseEventRowBinaryDispatcher", code);
        Assert.Contains("public const int EventRowSize = 32;", code);
        Assert.Contains(
            "public static int WriteRowBinary(in EventEnvelope envelope, byte* dest, int capacity)",
            code
        );

        // 2. Manifest & Encoder verification: 8 (ulong) + 1 (byte) = 9 bytes payload; 15 + 9 = 24 bytes row
        Assert.Contains("public static unsafe class ClickHouseMetricManifest", code);
        Assert.Contains("public const int TableCapacity = 65536;", code);
        Assert.Contains("public static int Encode_ServerPingMetric(", code);
        Assert.Contains("int payloadSize = sizeof(App.Telemetry.Metrics.ServerPingMetric);", code);
        Assert.Contains("int rowSize = 15 + payloadSize;", code);

        // 3. Pattern Matching Switch & LUT Populator
        Assert.Contains(
            "public static ClickHouseMetricDescriptor? GetDescriptor(uint metricTypeId",
            code
        );
        Assert.Contains("Encode_ServerPingMetric", code);
        Assert.Contains("public static void PopulateTable(ClickHouseMetricDescriptor* table", code);
    }

    [Fact]
    public void Emit_MultipleMetrics_GeneratesIndependentEncodersAndCorrectTypeQualifications()
    {
        // Arrange: Multiple metrics across distinct namespaces
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Network.Metrics
            {
                [StructLayout(LayoutKind.Sequential, Pack = 1)]
                [TelemetryMetric("bandwidth_tx")]
                public partial struct BandwidthTxMetric
                {
                    public ulong Bytes;
                }
            }

            namespace App.Compute.Metrics
            {
                [StructLayout(LayoutKind.Sequential, Pack = 1)]
                [TelemetryMetric("cpu_utilization")]
                public partial struct CpuUtilizationMetric
                {
                    public float UsagePercentage;
                }
            }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == _emittedSourceHintName);
        string code = generated.SourceText.ToString();

        // Fully qualified type resolution in sizeof and frame.As<T>()
        Assert.Contains("sizeof(App.Network.Metrics.BandwidthTxMetric)", code);
        Assert.Contains("frame.As<App.Network.Metrics.BandwidthTxMetric>()", code);
        Assert.Contains("sizeof(App.Compute.Metrics.CpuUtilizationMetric)", code);
        Assert.Contains("frame.As<App.Compute.Metrics.CpuUtilizationMetric>()", code);

        // Both descriptors registered in switch
        Assert.Contains("&Encode_BandwidthTxMetric", code);
        Assert.Contains("&Encode_CpuUtilizationMetric", code);
    }

    [Fact]
    public void Emit_GlobalNamespaceMetric_GeneratesUnqualifiedStructNameWithoutSyntaxErrors()
    {
        // Arrange: Metric placed in root/global namespace
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric("global_metric")]
            public partial struct GlobalMetric
            {
                public uint Counter;
            }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == _emittedSourceHintName);
        string code = generated.SourceText.ToString();

        // Must not emit bare dot or invalid syntax like ".GlobalMetric"
        Assert.Contains("sizeof(GlobalMetric)", code);
        Assert.Contains("frame.As<GlobalMetric>()", code);
        Assert.DoesNotContain("sizeof(.GlobalMetric)", code);
    }

    #endregion

    #region 2. Sparse vs. Dense Table Bounds Guard Tests

    [Fact]
    public void Emit_DenseAndSparseMetricIds_EnforcesTableCapacityGuardInPopulateTable()
    {
        // Arrange: Dense slot index (0x002A = 42 < 65536) and Sparse Hash (0x8F001234 >= 65536)
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Slots;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric(42, "dense_slot_metric")]
            public partial struct DenseSlotMetric
            {
                public ulong Value;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric(0x8F001234U, "sparse_hash_metric")]
            public partial struct SparseHashMetric
            {
                public ulong Value;
            }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == _emittedSourceHintName);
        string code = generated.SourceText.ToString();

        // Dense slot check (42 < 65536)
        Assert.Contains("if (0x0000002AU < (uint)TableCapacity)", code);
        Assert.Contains("table[0x0000002AU] = ClickHouseMetricDescriptor.Create(", code);

        // Sparse hash check (0x8F001234 >= 65536)
        Assert.Contains("if (0x8F001234U < (uint)TableCapacity)", code);
        Assert.Contains("table[0x8F001234U] = ClickHouseMetricDescriptor.Create(", code);
    }

    #endregion

    #region 3. Suppression & Configuration Tests

    [Fact]
    public void Emit_DisabledViaBuildProperty_SuppressesDriverWiringFile()
    {
        // Arrange
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Metrics;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric("suppressed_metric")]
            public partial struct SuppressedMetric
            {
                public ulong Count;
            }
            """;

        var options = new Dictionary<string, string>
        {
            ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
        };

        // Act
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            buildProperties: options
        );

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(sources, s => s.HintName == _emittedSourceHintName);
    }

    #endregion

    #region 4. Runtime Binary Encoding & Dispatcher Tests

    [Fact]
    public unsafe void Runtime_EncodeMetric_SerializesClickHouseRowBinaryHeaderAndPayload()
    {
        // Arrange: Metric with payload size 12B (ulong: 8B, uint: 4B)
        // Row binary = 15B ClickHouse Header (TimestampNs: 8B, NodeId: 2B, HighwayId: 1B, Sequence: 4B) + 12B Payload = 27B
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Egress.Tests;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric("player_state")]
            public partial struct PlayerStateMetric
            {
                public ulong EntityId;
                public uint Health;
            }
            """;

        var (diagnostics, _, outputCompilation) = TestCompilationHelper.RunGenerator(source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        );
        Assert.NotNull(manifestType);

        var getDescriptorMethod = manifestType.GetMethod(
            "GetDescriptor",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(getDescriptorMethod);

        var metricType = assembly.GetType("App.Egress.Tests.PlayerStateMetric");
        Assert.NotNull(metricType);
        var metricTypeId = (uint)
            metricType
                .GetField("MetricTypeId", BindingFlags.Public | BindingFlags.Static)!
                .GetValue(null)!;

        var descriptorObj = getDescriptorMethod.Invoke(
            null,
            new object[] { metricTypeId, true, true }
        );
        Assert.NotNull(descriptorObj);

        var descriptor = (ClickHouseMetricDescriptor)descriptorObj!;

        try
        {
            // Descriptor layout validation (Explicit 32B struct)
            Assert.Equal((ushort)12, descriptor.PayloadSize); // 8 + 4 = 12 bytes
            Assert.Equal((ushort)27, descriptor.RowSize); // 15 + 12 = 27 bytes
            Assert.Equal((ushort)1, descriptor.IsConfigured);
            Assert.True(descriptor.Encoder != null);

            string? httpPath = GetHttpPath(in descriptor);
            Assert.NotNull(httpPath);
            Assert.Contains("player_state", httpPath);

            // Test payload constants
            const long timestamp = 1728000000000000000L;
            const ushort nodeId = 101;
            const byte highwayId = 3;
            const uint sequence = 42;
            const ulong expectedEntityId = 0x1122334455667788UL;
            const uint expectedHealth = 100;

            // MetricSnapshotFrame layout:
            // [TimestampNs (8B, 0..7), MetricTypeId (4B, 8..11), NodeId (2B, 12..13), HighwayId (1B, 14), Reserved (1B, 15), Payload (64B, 16..79)]
            int frameBufferSize = Math.Max(sizeof(MetricSnapshotFrame), 80);
            byte[] frameBytes = new byte[frameBufferSize];
            fixed (byte* pFrame = frameBytes)
            {
                *(long*)(pFrame + 0) = timestamp;
                *(uint*)(pFrame + 8) = metricTypeId;
                *(ushort*)(pFrame + 12) = nodeId;
                *(byte*)(pFrame + 14) = highwayId;

                // Frame payload starts at offset 16 (where frame.As<T>() reads)
                byte* pPayload = pFrame + 16;
                *(ulong*)(pPayload + 0) = expectedEntityId;
                *(uint*)(pPayload + 8) = expectedHealth;

                byte[] dest = new byte[64];
                fixed (byte* pDest = dest)
                {
                    // Pass by reference matching: delegate* <in MetricSnapshotFrame, uint, byte*, int, int>
                    ref readonly var frame = ref *(MetricSnapshotFrame*)pFrame;

                    // Test insufficient capacity returns -1
                    int failureBytesWritten = descriptor.Encoder(in frame, sequence, pDest, 20);
                    Assert.Equal(-1, failureBytesWritten);

                    // Execute valid encode
                    int bytesWritten = descriptor.Encoder(in frame, sequence, pDest, dest.Length);
                    Assert.Equal(27, bytesWritten); // 15 + 12 = 27 bytes

                    // Assert ClickHouse RowBinary layout:
                    // [TimestampNs: 8B, NodeId: 2B, HighwayId: 1B, Sequence: 4B, EntityId: 8B, Health: 4B]
                    byte* readPtr = pDest;
                    Assert.Equal(timestamp, *(long*)readPtr);
                    readPtr += 8;
                    Assert.Equal(nodeId, *(ushort*)readPtr);
                    readPtr += 2;
                    Assert.Equal(highwayId, *readPtr);
                    readPtr += 1;
                    Assert.Equal(sequence, *(uint*)readPtr);
                    readPtr += 4;
                    Assert.Equal(expectedEntityId, *(ulong*)readPtr);
                    readPtr += 8;
                    Assert.Equal(expectedHealth, *(uint*)readPtr);
                    readPtr += 4;
                }
            }
        }
        finally
        {
            descriptor.Dispose();
        }
    }

    [Fact]
    public unsafe void Runtime_PopulateTable_PopulatesDenseSlotAndSafelySkipsSparseHash()
    {
        // Arrange: Dense slot (100) vs Sparse hash (0xDEADBEEF)
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Egress.Tests;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric(100, "dense_metric")]
            public partial struct DenseMetric
            {
                public ulong Data;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric(0xDEADBEEFU, "sparse_metric")]
            public partial struct SparseMetric
            {
                public ulong Data;
            }
            """;

        var (diagnostics, _, outputCompilation) = TestCompilationHelper.RunGenerator(source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        );
        Assert.NotNull(manifestType);

        var populateMethod = manifestType.GetMethod(
            "PopulateTable",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(populateMethod);

        // Allocate 64K unmanaged table
        const int capacity = 65536;
        var table = new ClickHouseMetricDescriptor[capacity];

        fixed (ClickHouseMetricDescriptor* pTable = table)
        {
            // Box unmanaged pointer using System.Reflection.Pointer for MethodInfo.Invoke
            var boxedTablePtr = Pointer.Box(
                pTable,
                typeof(ClickHouseMetricDescriptor).MakePointerType()
            );
            populateMethod.Invoke(null, [boxedTablePtr, true, true]);

            try
            {
                // Slot 100 must be populated
                ref readonly var denseDescriptor = ref table[100];
                Assert.Equal((ushort)1, denseDescriptor.IsConfigured);
                Assert.Equal((ushort)8, denseDescriptor.PayloadSize);
                Assert.Equal((ushort)(15 + 8), denseDescriptor.RowSize);
                Assert.True(denseDescriptor.Encoder != null);

                string? httpPath = GetHttpPath(in denseDescriptor);
                Assert.NotNull(httpPath);
                Assert.Contains("dense_metric", httpPath);

                // The bounds guard must have safely skipped sparse ID 0xDEADBEEF (3,735,928,559 >= 65,536)
                ref readonly var emptyDescriptor = ref table[0];
                Assert.Equal((ushort)0, emptyDescriptor.IsConfigured);
                Assert.True(emptyDescriptor.HttpPathUtf8 == null);
                Assert.Null(GetHttpPath(in emptyDescriptor));
            }
            finally
            {
                // Clean up unmanaged UTF-8 buffers allocated by Create()
                for (int i = 0; i < capacity; i++)
                {
                    table[i].Dispose();
                }
            }
        }
    }

    [Fact]
    public void Runtime_GetDescriptor_ReturnsNullForUnregisteredMetricId()
    {
        // Arrange
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace App.Egress.Tests;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            [TelemetryMetric("registered_metric")]
            public partial struct RegisteredMetric
            {
                public byte Flag;
            }
            """;

        var (diagnostics, _, outputCompilation) = TestCompilationHelper.RunGenerator(source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        );
        Assert.NotNull(manifestType);

        var getDescriptorMethod = manifestType.GetMethod(
            "GetDescriptor",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(getDescriptorMethod);

        // Query non-existent metric ID
        var result = getDescriptorMethod.Invoke(null, [0xFFFFFFFFU, true, true]);
        Assert.Null(result);
    }

    #endregion

    #region Helpers

    private static unsafe string? GetHttpPath(in ClickHouseMetricDescriptor descriptor)
    {
        if (descriptor.HttpPathUtf8 == null || descriptor.HttpPathLength == 0)
            return null;

        return Encoding.UTF8.GetString(descriptor.HttpPathUtf8, descriptor.HttpPathLength);
    }

    #endregion
}
