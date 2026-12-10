namespace Observability.Generators.Tests.Parsing;

public sealed class MetricParserTests
{
    [Fact]
    public void Parse_ValidPackedMetric_ComputesExactSequentialOffsetsAndSize()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric(0x0301, "table_vitals")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct VitalsMetric
            {
                public ulong ProcessedBytes; // 8B: offset 0
                public float Duration;       // 4B: offset 8
                public ushort WorkerCount;   // 2B: offset 12
                public byte Saturation;      // 1B: offset 14
                public bool IsHealthy;       // 1B: offset 15
            }
            """;

        var metric = ParserTestHelper.ParseMetric(source, "VitalsMetric");

        Assert.Empty(metric.Diagnostics);
        Assert.Equal(16, metric.TotalSizeBytes);
        Assert.Equal("table_vitals", metric.TableName);
        Assert.Equal(0x0301U, metric.MetricTypeId);
        Assert.Equal(5, metric.Fields.Length);

        Assert.Equal("ProcessedBytes", metric.Fields[0].FieldName);
        Assert.Equal(0, metric.Fields[0].OffsetBytes);

        Assert.Equal("Duration", metric.Fields[1].FieldName);
        Assert.Equal(8, metric.Fields[1].OffsetBytes);

        Assert.Equal("WorkerCount", metric.Fields[2].FieldName);
        Assert.Equal(12, metric.Fields[2].OffsetBytes);

        Assert.Equal("Saturation", metric.Fields[3].FieldName);
        Assert.Equal(14, metric.Fields[3].OffsetBytes);

        Assert.Equal("IsHealthy", metric.Fields[4].FieldName);
        Assert.Equal(15, metric.Fields[4].OffsetBytes);
    }

    [Fact]
    public void Parse_MissingPack1_EmitsOBS011()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_unpacked")]
            [StructLayout(LayoutKind.Sequential)] // Missing Pack = 1
            public partial struct UnpackedMetric
            {
                public ulong Counter;
            }
            """;

        var metric = ParserTestHelper.ParseMetric(source, "UnpackedMetric");

        Assert.Contains(metric.Diagnostics, d => d.Id == "OBS011");
    }

    [Fact]
    public void Parse_ManagedReferences_EmitsOBS012()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("table_managed")]
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct ManagedMetric
            {
                public ulong Counter;
                public string PayloadName; // Managed reference forbidden
            }
            """;

        var metric = ParserTestHelper.ParseMetric(source, "ManagedMetric");

        Assert.Contains(metric.Diagnostics, d => d.Id == "OBS012");
    }

    [Fact]
    public void Parse_PayloadExceeding64Bytes_EmitsOBS010()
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

        var metric = ParserTestHelper.ParseMetric(source, "OversizedMetric");

        Assert.Contains(metric.Diagnostics, d => d.Id == "OBS010");
    }

    [Fact]
    public void Parse_ClickHouseReservedKeyword_EmitsOBS013Warning()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using Observability.Core.Attributes;

            namespace Engine.Telemetry;

            [TelemetryMetric("SELECT")] // Reserved keyword
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public partial struct SelectMetric
            {
                public ulong Total;
            }
            """;

        var metric = ParserTestHelper.ParseMetric(source, "SelectMetric");

        Assert.Contains(metric.Diagnostics, d => d.Id == "OBS013");
    }
}
