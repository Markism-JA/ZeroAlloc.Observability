using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClickHouse.Client.ADO;
using Microsoft.CodeAnalysis;
using Observability.Core;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Runtime.Egress.Drivers;

namespace Observability.Generators.Tests.Integration;

#region Test Payload Structs & Enums

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct EngineVitalsMetric
{
    public ulong ProcessedBytes;
    public float FrameDurationMs;
    public uint TickCount;
    public ushort ActiveWorkers;
    public byte SaturationPct;
    public bool IsHealthy;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct AutoVitalsMetric
{
    public ulong Counter;
    public uint Gauge;
}

public enum ServerState : byte
{
    Offline = 0,
    Starting = 1,
    Online = 2,
}

[Flags]
public enum FeatureFlags : byte
{
    None = 0,
    Compression = 1,
    Encryption = 2,
    Tracing = 4,
}

#endregion

public sealed class ClickHouseIntegrationTests : IClassFixture<ClickHouseFixture>
{
    private readonly ClickHouseFixture _fixture;
    private readonly HttpClient _httpClient;

    private const string TelemetryDefinitions = """
        using System;
        using System.Runtime.InteropServices;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Engine.Telemetry;

        public enum ServerState : byte
        {
            Offline = 0,
            Starting = 1,
            Online = 2
        }

        [Flags]
        public enum FeatureFlags : byte
        {
            None = 0,
            Compression = 1,
            Encryption = 2,
            Tracing = 4
        }

        [TelemetryGroup("Order", GroupId = 0x0002)]
        public static partial class OrderEvents
        {
            [TelemetryEvent(0x00020001, Level = DiagnosticLevel.Info)]
            public static partial void PipelineHeartbeat(this HighwayProbeContext ctx);

            [TelemetryEvent(0x00020010, Level = DiagnosticLevel.Info)]
            public static partial void Placed(
                this HighwayProbeContext ctx,
                [BitField(0, 32, ArgIndex = 0)] uint orderId,
                [BitField(32, 16, ArgIndex = 0)] short regionCode,
                [BitField(48, 16, ArgIndex = 0)] ushort flags,
                [BitField(0, 32, ArgIndex = 1)] float unitPrice,
                [BitField(32, 1, ArgIndex = 1)] bool isPriority,
                [BitField(33, 5, ArgIndex = 1)] sbyte deltaLevel,
                [BitField(38, 8, ArgIndex = 1)] sbyte temperature
            );
        }

        [TelemetryGroup("Sockets", GroupId = 0x0003)]
        public static partial class SocketEvents
        {
            [TelemetryEvent(
                0x00030001,
                Level = DiagnosticLevel.Info,
                Format = "Peer {peerId:X4} state {state} flags {flags} speed {speed:F2} tx {txBytes:size} latency {latNs:ms} link {isUp:UP/DOWN} {{ready}}"
            )]
            public static partial void StatusReported(
                this HighwayProbeContext ctx,
                [BitField(0, 16, ArgIndex = 0)] ushort peerId,
                [BitField(16, 8, ArgIndex = 0)] ServerState state,
                [BitField(24, 8, ArgIndex = 0)] FeatureFlags flags,
                [BitField(32, 32, ArgIndex = 0)] float speed,
                [BitField(0, 32, ArgIndex = 1)] uint txBytes,
                [BitField(32, 31, ArgIndex = 1)] uint latNs,
                [BitField(63, 1, ArgIndex = 1)] bool isUp
            );
        }

        [TelemetryMetric(0x00000301, "table_engine_vitals")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct EngineVitalsMetric
        {
            public ulong ProcessedBytes;
            public float FrameDurationMs;
            public uint TickCount;
            public ushort ActiveWorkers;
            public byte SaturationPct;
            public bool IsHealthy;
        }

        [TelemetryMetric("table_auto_vitals")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct AutoVitalsMetric
        {
            public ulong Counter;
            public uint Gauge;
        }
        """;

    public ClickHouseIntegrationTests(ClickHouseFixture fixture)
    {
        _fixture = fixture;
        _httpClient = new HttpClient { BaseAddress = new Uri(_fixture.HttpEndpoint) };
        _httpClient.DefaultRequestHeaders.Add("X-ClickHouse-User", ClickHouseFixture.Username);
        _httpClient.DefaultRequestHeaders.Add("X-ClickHouse-Key", ClickHouseFixture.Password);
    }

    #region 1. Schema & View Projections (ClickHouse SQL Engine Execution)

    [Fact]
    public async Task SchemaMigration_AppliesAllGeneratedDDLStatementsCleanly()
    {
        var (_, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);
    }

    [Fact]
    public async Task ParameterlessEvent_EmitsValidViewWithoutTrailingComma_AndAcceptsRowBinary()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint effectiveTemplateId = 0x00020001U;
        const long timestampNs = 1_700_000_000_100_000_000L;

        var envelope = new EventEnvelope(
            timestampNs: timestampNs,
            templateId: effectiveTemplateId,
            nodeId: 10,
            highwayId: 1,
            level: (byte)DiagnosticLevel.Info,
            arg0: 0,
            arg1: 0
        );

        string insertQuery = GetStaticFieldValue<string>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries",
            "InsertEvents"
        );

        await PostRowBinaryPayloadAsync(insertQuery, SerializeEnvelope(in envelope));

        string viewName = $"v_order_pipelineheartbeat_{effectiveTemplateId:x8}";
        string selectSql =
            $"SELECT * FROM `{viewName}` WHERE `Timestamp` = fromUnixTimestamp64Nano({timestampNs}) SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";

        using var doc = await QuerySingleJsonRowAsync(selectSql);
        var row = doc.RootElement;

        Assert.Equal(10, ReadNumber<ushort>(row, "NodeId"));
        Assert.Equal(1, ReadNumber<byte>(row, "HighwayId"));
        Assert.Equal((byte)DiagnosticLevel.Info, ReadNumber<byte>(row, "Level"));
        Assert.Equal("INFO", row.GetProperty("LevelName").GetString());
        Assert.Equal("[Order] PipelineHeartbeat", row.GetProperty("Message").GetString());
    }

    [Fact]
    public async Task ComplexEvent_WithReinterpretProjections_DecodesCorrectlyInClickHouseView()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint orderId = 0xDEADBEEF;
        const short regionCode = -1234;
        const ushort flags = 0xA5A5;
        const float unitPrice = 1250.75f;
        const bool isPriority = true;
        const sbyte deltaLevel = -7;
        const sbyte temperature = -42;

        ulong arg0 = unchecked(orderId | ((ulong)(ushort)regionCode << 32) | ((ulong)flags << 48));

        ulong unitPriceBits = BitConverter.SingleToUInt32Bits(unitPrice);
        ulong isPriorityBit = isPriority ? 1UL : 0UL;
        ulong deltaLevelBits = unchecked((byte)deltaLevel) & 0x1FUL;
        ulong temperatureBits = unchecked((byte)temperature) & 0xFFUL;

        ulong arg1 =
            (unitPriceBits & 0xFFFFFFFFUL)
            | (isPriorityBit << 32)
            | (deltaLevelBits << 33)
            | (temperatureBits << 38);

        const uint effectiveTemplateId = 0x00020010U;
        const long timestampNs = 1_700_000_000_200_000_000L;

        var envelope = new EventEnvelope(
            timestampNs: timestampNs,
            templateId: effectiveTemplateId,
            nodeId: 42,
            highwayId: 5,
            level: (byte)DiagnosticLevel.Info,
            arg0: arg0,
            arg1: arg1
        );

        string insertQuery = GetStaticFieldValue<string>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries",
            "InsertEvents"
        );

        await PostRowBinaryPayloadAsync(insertQuery, SerializeEnvelope(in envelope));

        string viewName = $"v_order_placed_{effectiveTemplateId:x8}";
        string selectSql =
            $"SELECT * FROM `{viewName}` WHERE `Timestamp` = fromUnixTimestamp64Nano({timestampNs}) SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";

        using var doc = await QuerySingleJsonRowAsync(selectSql);
        var row = doc.RootElement;

        Assert.Equal(orderId, ReadNumber<uint>(row, "orderId"));
        Assert.Equal(regionCode, ReadNumber<short>(row, "regionCode"));
        Assert.Equal(flags, ReadNumber<ushort>(row, "flags"));
        Assert.Equal(unitPrice, ReadNumber<float>(row, "unitPrice"), precision: 3);
        Assert.True(row.GetProperty("isPriority").GetBoolean());
        Assert.Equal(deltaLevel, ReadNumber<sbyte>(row, "deltaLevel"));
        Assert.Equal(temperature, ReadNumber<sbyte>(row, "temperature"));
        Assert.Equal("INFO", row.GetProperty("LevelName").GetString());
    }

    [Fact]
    public async Task AdvancedEventView_WithEnumsFlagsAndSemanticSpecifiers_DecodesInClickHouse()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint statusTemplateId = 0x00030001U;
        const long timestampNs = 1_700_000_000_555_000_000L;

        const ushort peerId = 0x0ABC;
        const byte state = (byte)ServerState.Online;
        const byte flags = (byte)(FeatureFlags.Compression | FeatureFlags.Tracing);
        const float speed = 123.456f;
        uint speedBits = BitConverter.SingleToUInt32Bits(speed);

        ulong arg0 =
            (peerId & 0xFFFFUL)
            | ((state & 0xFFUL) << 16)
            | ((flags & 0xFFUL) << 24)
            | ((speedBits & 0xFFFFFFFFUL) << 32);

        const uint txBytes = 1048576;
        const uint latNs = 12_340_000;
        const bool isUp = true;

        ulong arg1 = (txBytes & 0xFFFFFFFFUL) | ((latNs & 0x7FFFFFFFUL) << 32) | (1UL << 63);

        var envelope = new EventEnvelope(
            timestampNs: timestampNs,
            templateId: statusTemplateId,
            nodeId: 25,
            highwayId: 2,
            level: (byte)DiagnosticLevel.Info,
            arg0: arg0,
            arg1: arg1
        );

        string insertQuery = GetStaticFieldValue<string>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries",
            "InsertEvents"
        );

        await PostRowBinaryPayloadAsync(insertQuery, SerializeEnvelope(in envelope));

        string viewName = $"v_sockets_statusreported_{statusTemplateId:x8}";
        string selectSql =
            $"SELECT * FROM `{viewName}` WHERE `Timestamp` = fromUnixTimestamp64Nano({timestampNs}) SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";

        using var doc = await QuerySingleJsonRowAsync(selectSql);
        var row = doc.RootElement;

        Assert.Equal(peerId, ReadNumber<ushort>(row, "peerId"));
        Assert.Equal("Online", row.GetProperty("state").GetString());
        Assert.Equal(flags, ReadNumber<byte>(row, "flags"));

        var labelsProperty = row.GetProperty("flags_Labels");
        Assert.Equal(JsonValueKind.Array, labelsProperty.ValueKind);
        var labelValues = labelsProperty.EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(["Compression", "Tracing"], labelValues);

        Assert.Equal(speed, ReadNumber<float>(row, "speed"), precision: 2);
        Assert.Equal(txBytes, ReadNumber<uint>(row, "txBytes"));
        Assert.Equal(latNs, ReadNumber<uint>(row, "latNs"));
        Assert.True(row.GetProperty("isUp").GetBoolean());

        const string expectedMessage =
            "Peer 0x0ABC state Online flags Compression | Tracing speed 123.46 tx 1.00 MiB latency 12.34 ms link UP {ready}";
        Assert.Equal(expectedMessage, row.GetProperty("Message").GetString());
    }

    [Fact]
    public void EventViewConstant_ResolvesAndRegistersInSchemaDefinitions()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();

        string viewConst = GetStaticFieldValue<string>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseSchemaDefinitions",
            "View_SocketEvents_StatusReported"
        );

        Assert.NotNull(viewConst);
        Assert.Contains("CREATE VIEW IF NOT EXISTS `v_sockets_statusreported_00030001`", viewConst);
        Assert.Contains(viewConst, statements);
    }

    [Fact]
    public async Task SubWordSignedBitField_DecodesFullDynamicRangeAccurately()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint effectiveTemplateId = 0x00020010U;
        sbyte[] testValues = [-16, -15, -7, -1, 0, 1, 7, 14, 15];

        foreach (var val in testValues)
        {
            long timestampNs = 1_700_000_100_000_000_000L + (byte)val;
            ulong deltaLevelBits = unchecked((byte)val) & 0x1FUL;
            ulong arg1 = deltaLevelBits << 33;

            var envelope = new EventEnvelope(
                timestampNs: timestampNs,
                templateId: effectiveTemplateId,
                nodeId: 10,
                highwayId: 1,
                level: (byte)DiagnosticLevel.Info,
                arg0: 0,
                arg1: arg1
            );

            string insertQuery = GetStaticFieldValue<string>(
                assembly,
                "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries",
                "InsertEvents"
            );

            await PostRowBinaryPayloadAsync(insertQuery, SerializeEnvelope(in envelope));

            string selectSql =
                $"SELECT deltaLevel FROM `v_order_placed_{effectiveTemplateId:x8}` WHERE `Timestamp` = fromUnixTimestamp64Nano({timestampNs}) SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";
            using var doc = await QuerySingleJsonRowAsync(selectSql);

            sbyte actual = ReadNumber<sbyte>(doc.RootElement, "deltaLevel");
            Assert.Equal(val, actual);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BooleanBitField_ExtractedViaBitTest_EvaluatesCorrectly(bool isPriority)
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint effectiveTemplateId = 0x00020010U;
        long timestampNs = 1_700_000_200_000_000_000L + (isPriority ? 1L : 0L);
        ulong isPriorityBit = isPriority ? 1UL : 0UL;
        ulong arg1 = isPriorityBit << 32;

        var envelope = new EventEnvelope(
            timestampNs: timestampNs,
            templateId: effectiveTemplateId,
            nodeId: 10,
            highwayId: 1,
            level: (byte)DiagnosticLevel.Info,
            arg0: 0,
            arg1: arg1
        );

        string insertQuery = GetStaticFieldValue<string>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries",
            "InsertEvents"
        );

        await PostRowBinaryPayloadAsync(insertQuery, SerializeEnvelope(in envelope));

        string selectSql =
            $"SELECT isPriority FROM `v_order_placed_{effectiveTemplateId:x8}` WHERE `Timestamp` = fromUnixTimestamp64Nano({timestampNs}) FORMAT JSONEachRow";
        using var doc = await QuerySingleJsonRowAsync(selectSql);

        bool actual = doc.RootElement.GetProperty("isPriority").GetBoolean();
        Assert.Equal(isPriority, actual);
    }

    #endregion

    #region 2. Direct Binary Ingestion & Egress Queries

    [Fact]
    public void MetricManifest_PopulateTable_BindsDescriptorLUTCorrectly()
    {
        var (assembly, _) = CompileAndExtractArtifacts();

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        )!;
        var populateMethod = manifestType.GetMethod(
            "PopulateTable",
            BindingFlags.Public | BindingFlags.Static
        )!;

        unsafe
        {
            var populateFn = (delegate* <ClickHouseMetricDescriptor*, bool, bool, void>)
                populateMethod.MethodHandle.GetFunctionPointer();

            nuint tableBytes = (nuint)(65_536 * sizeof(ClickHouseMetricDescriptor));
            var table = (ClickHouseMetricDescriptor*)NativeMemory.AlignedAlloc(tableBytes, 64);
            NativeMemory.Clear(table, tableBytes);

            try
            {
                populateFn(table, true, true);

                ref var desc = ref table[0x0301];
                Assert.Equal(1, desc.IsConfigured);
                Assert.Equal(Unsafe.SizeOf<EngineVitalsMetric>(), desc.PayloadSize);
                Assert.Equal(15 + Unsafe.SizeOf<EngineVitalsMetric>(), desc.RowSize);
                Assert.True(desc.Encoder != null);
                Assert.True(desc.HttpPathLength > 0);

                string path = Marshal.PtrToStringUTF8((IntPtr)desc.HttpPathUtf8)!;
                Assert.Contains("table_engine_vitals", path);
                Assert.Contains("FORMAT%20RowBinary", path);
                Assert.Contains("wait_for_async_insert=1", path);
            }
            finally
            {
                for (int i = 0; i < 65_536; i++)
                {
                    if (table[i].IsConfigured != 0)
                        table[i].Dispose();
                }
                NativeMemory.AlignedFree(table);
            }
        }
    }

    [Fact]
    public async Task MetricManifest_Encoder_StreamsRowBinary_AndPreservesReplacingMergeTreeDeduplication()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint metricTypeId = 0x00000301U;
        const ushort nodeId = 101;
        const byte highwayId = 2;
        const long timestampNs = 1_700_000_000_300_000_000L;

        var queriesType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries"
        )!;
        string insertQuery = (string)
            queriesType
                .GetMethod("GetMetricInsertQuery", [typeof(uint)])!
                .Invoke(null, [metricTypeId])!;
        Assert.NotNull(insertQuery);

        var metricV1 = new EngineVitalsMetric
        {
            ProcessedBytes = 5_000_000,
            FrameDurationMs = 16.6f,
            TickCount = 1000,
            ActiveWorkers = 8,
            SaturationPct = 45,
            IsHealthy = true,
        };

        var metricV2 = new EngineVitalsMetric
        {
            ProcessedBytes = 12_000_000,
            FrameDurationMs = 14.2f,
            TickCount = 1005,
            ActiveWorkers = 8,
            SaturationPct = 85,
            IsHealthy = true,
        };

        byte[] payloadV1 = SerializeMetricPayload(
            assembly,
            "EngineVitalsMetric",
            metricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            sequence: 1,
            metricV1
        );
        await PostRowBinaryPayloadAsync(insertQuery, payloadV1);

        byte[] payloadV2 = SerializeMetricPayload(
            assembly,
            "EngineVitalsMetric",
            metricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            sequence: 2,
            metricV2
        );
        await PostRowBinaryPayloadAsync(insertQuery, payloadV2);

        await ExecuteSqlNonQueryAsync("OPTIMIZE TABLE `table_engine_vitals` FINAL;");

        string selectSql =
            $"SELECT * FROM `table_engine_vitals` WHERE `TimestampNs` = {timestampNs} SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";
        using var doc = await QuerySingleJsonRowAsync(selectSql);
        var row = doc.RootElement;

        Assert.Equal(2u, ReadNumber<uint>(row, "Sequence"));
        Assert.Equal(12_000_000ul, ReadNumber<ulong>(row, "ProcessedBytes"));
        Assert.Equal(14.2f, ReadNumber<float>(row, "FrameDurationMs"), precision: 2);
        Assert.Equal(85, ReadNumber<byte>(row, "SaturationPct"));
        Assert.True(row.GetProperty("IsHealthy").GetBoolean());
    }

    [Fact]
    public async Task AutoHashedMetric_ReplacingMergeTree_DeduplicatesWithSequenceOrder()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        uint autoMetricTypeId = TelemetryHasher.Hash32("table_auto_vitals");
        ushort nodeId = (ushort)Random.Shared.Next(1000, 50000);
        const byte highwayId = 3;
        const long timestampNs = 1_700_000_000_900_000_000L;

        var queriesType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries"
        )!;
        string insertQuery = (string)
            queriesType
                .GetMethod("GetMetricInsertQuery", [typeof(uint)])!
                .Invoke(null, [autoMetricTypeId])!;
        Assert.NotNull(insertQuery);

        var v1 = new AutoVitalsMetric { Counter = 100, Gauge = 10 };
        var v3 = new AutoVitalsMetric { Counter = 300, Gauge = 30 };
        var v2 = new AutoVitalsMetric { Counter = 200, Gauge = 20 };

        byte[] p1 = SerializeMetricPayload(
            assembly,
            "AutoVitalsMetric",
            autoMetricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            1,
            v1
        );
        byte[] p3 = SerializeMetricPayload(
            assembly,
            "AutoVitalsMetric",
            autoMetricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            3,
            v3
        );
        byte[] p2 = SerializeMetricPayload(
            assembly,
            "AutoVitalsMetric",
            autoMetricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            2,
            v2
        );

        await PostRowBinaryPayloadAsync(insertQuery, p1);
        await PostRowBinaryPayloadAsync(insertQuery, p3);
        await PostRowBinaryPayloadAsync(insertQuery, p2);

        await ExecuteSqlNonQueryAsync("OPTIMIZE TABLE `table_auto_vitals` FINAL;");

        string selectSql =
            $"SELECT * FROM `table_auto_vitals` WHERE NodeId = {nodeId} AND TimestampNs = {timestampNs} SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";
        using var doc = await QuerySingleJsonRowAsync(selectSql);
        var row = doc.RootElement;

        Assert.Equal(3u, ReadNumber<uint>(row, "Sequence"));
        Assert.Equal(300ul, ReadNumber<ulong>(row, "Counter"));
        Assert.Equal(30u, ReadNumber<uint>(row, "Gauge"));
    }

    [Fact]
    public async Task MetricManifest_BatchEncoding_IngestsMultipleRowsInSinglePayload()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint metricTypeId = 0x00000301U;
        const ushort nodeId = 99;
        const byte highwayId = 1;
        const int rowCount = 5;
        long baseTimestamp = 1_700_000_400_000_000_000L;

        var queriesType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries"
        )!;
        string insertQuery = (string)
            queriesType
                .GetMethod("GetMetricInsertQuery", [typeof(uint)])!
                .Invoke(null, [metricTypeId])!;

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        )!;
        var method = manifestType.GetMethod(
            "Encode_EngineVitalsMetric",
            BindingFlags.Public | BindingFlags.Static
        )!;

        byte[] batchBuffer = EncodeEngineVitalsBatch(
            method,
            metricTypeId,
            nodeId,
            highwayId,
            baseTimestamp,
            rowCount
        );

        await PostRowBinaryPayloadAsync(insertQuery, batchBuffer);

        string countSql =
            $"SELECT count() AS cnt FROM `table_engine_vitals` WHERE NodeId = {nodeId} FORMAT JSONEachRow";
        using var doc = await QuerySingleJsonRowAsync(countSql);
        Assert.Equal(rowCount, ReadNumber<int>(doc.RootElement, "cnt"));
    }

    [Fact]
    public async Task IngestionHelper_WithAsyncInsertAndDeduplicationToken_DeduplicatesRetriedPayload()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint metricTypeId = 0x00000301U;
        const ushort nodeId = 601;
        const byte highwayId = 1;
        const long timestampNs = 1_700_000_500_000_000_000L;
        string dedupToken = $"token_{Guid.NewGuid():N}";

        var queriesType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries"
        )!;
        string insertQuery = (string)
            queriesType
                .GetMethod("GetMetricInsertQuery", [typeof(uint)])!
                .Invoke(null, [metricTypeId])!;

        var buildPathMethod = queriesType.GetMethod(
            "BuildHttpIngestPath",
            [typeof(string), typeof(bool), typeof(string), typeof(bool)]
        )!;

        string ingestPath = (string)
            buildPathMethod.Invoke(null, [insertQuery, true, dedupToken, true])!;
        Assert.Contains("wait_for_async_insert=1", ingestPath);

        var metric = new EngineVitalsMetric
        {
            ProcessedBytes = 9_000_000,
            FrameDurationMs = 15.0f,
            TickCount = 100,
            ActiveWorkers = 4,
            SaturationPct = 50,
            IsHealthy = true,
        };

        byte[] payload = SerializeMetricPayload(
            assembly,
            "EngineVitalsMetric",
            metricTypeId,
            nodeId,
            highwayId,
            timestampNs,
            sequence: 1,
            metric
        );

        using (var content1 = new ByteArrayContent(payload))
        {
            content1.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var response1 = await _httpClient.PostAsync(ingestPath, content1);
            Assert.True(response1.IsSuccessStatusCode);
        }

        using (var content2 = new ByteArrayContent(payload))
        {
            content2.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var response2 = await _httpClient.PostAsync(ingestPath, content2);
            Assert.True(response2.IsSuccessStatusCode);
        }

        string countSql =
            $"SELECT count() AS cnt FROM `table_engine_vitals` WHERE NodeId = {nodeId} AND TimestampNs = {timestampNs} FORMAT JSONEachRow";
        using var doc = await QuerySingleJsonRowAsync(countSql);
        Assert.Equal(1, ReadNumber<int>(doc.RootElement, "cnt"));
    }

    [Fact]
    public async Task QueryHelpers_SelectFinalAndOptimize_ExecuteSuccessfully()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        const uint metricTypeId = 0x00000301U;
        var queriesType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseEgressQueries"
        )!;

        string selectFinal = (string)
            queriesType
                .GetMethod("GetMetricSelectFinalQuery", [typeof(uint)])!
                .Invoke(null, [metricTypeId])!;
        Assert.Equal("SELECT * FROM `table_engine_vitals` FINAL", selectFinal);

        string optimizeQuery = (string)
            queriesType
                .GetMethod("GetMetricOptimizeQuery", [typeof(uint)])!
                .Invoke(null, [metricTypeId])!;
        Assert.Equal("OPTIMIZE TABLE `table_engine_vitals` FINAL;", optimizeQuery);

        await ExecuteSqlNonQueryAsync(optimizeQuery);

        string queryWithFormat = $"{selectFinal} LIMIT 1 FORMAT JSONEachRow";
        var response = await _httpClient.GetAsync(
            $"?query={Uri.EscapeDataString(queryWithFormat)}"
        );
        Assert.True(response.IsSuccessStatusCode);
    }

    #endregion

    #region 3. End-to-End Driver Pipeline (Native Runtime VTable Integration)

    [Fact]
    public async Task ClickHouseStoreDriver_EndToEndBatchIngestion_TransmitsAndDeduplicates()
    {
        var (assembly, statements) = CompileAndExtractArtifacts();
        await ApplySchemaStatementsAsync(statements);

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        )!;
        var populateMethod = manifestType.GetMethod(
            "PopulateTable",
            BindingFlags.Public | BindingFlags.Static
        )!;

        var endpoint = new Uri(_fixture.HttpEndpoint);
        var options = ClickHouseDriverOptions.Default with
        {
            TransportType = ClickHouseTransportType.Tcp,
            Host = endpoint.Host,
            Port = endpoint.Port,
            Username = ClickHouseFixture.Username,
            Password = ClickHouseFixture.Password,
            Database = "default",
            FlushThresholdBytes = 1024,
            FlushTimeoutMs = 10,
            AsyncInsert = true,
            WaitForAsyncInsert = true,
        };

        const uint metricTypeId = 0x00000301U;
        const ushort nodeId = 777;
        const byte highwayId = 1;
        const long timestampNs = 1_700_000_999_000_000_000L;

        var (driver, registry, slot) = CreateDriverAndRegistry(populateMethod, options);

        using (driver)
        using (registry)
        {
            registry.StartAll();

            DispatchTestMetric(
                registry,
                driver,
                slot,
                metricTypeId,
                nodeId,
                highwayId,
                timestampNs
            );

            registry.StopAll();
            driver.Stop();

            // Snapshot unmanaged driver metric slots into managed stack values before any await expressions
            ulong socketErrors;
            ulong slabsDispatched;
            unsafe
            {
                socketErrors = driver.Metrics->Custom1;
                slabsDispatched = driver.Metrics->Custom2;
            }

            // Assert that the dedicated socket worker transmitted without socket or HTTP rejection
            Assert.Equal(0ul, socketErrors);
            Assert.True(slabsDispatched >= 1ul, "Driver must have dispatched at least one slab.");

            // Force ClickHouse to merge ReplacingMergeTree parts and flush in-flight async buffers
            await ExecuteSqlNonQueryAsync("OPTIMIZE TABLE `table_engine_vitals` FINAL;");

            string selectSql =
                $"SELECT * FROM `table_engine_vitals` WHERE NodeId = {nodeId} AND TimestampNs = {timestampNs} SETTINGS output_format_json_quote_64bit_integers = 0 FORMAT JSONEachRow";
            using var doc = await QuerySingleJsonRowAsync(selectSql);
            var row = doc.RootElement;

            Assert.Equal(99_000_000ul, ReadNumber<ulong>(row, "ProcessedBytes"));
            Assert.Equal(4.16f, ReadNumber<float>(row, "FrameDurationMs"), precision: 2);
            Assert.Equal(32, ReadNumber<ushort>(row, "ActiveWorkers"));
            Assert.True(row.GetProperty("IsHealthy").GetBoolean());
        }
    }

    #endregion

    #region Unsafe Encoding & Framing Helpers

    private static unsafe byte[] EncodeEngineVitalsBatch(
        MethodInfo method,
        uint metricTypeId,
        ushort nodeId,
        byte highwayId,
        long baseTimestamp,
        int rowCount
    )
    {
        int metricSize = Unsafe.SizeOf<EngineVitalsMetric>();
        int rowSize = 15 + metricSize;

        var encoder = (delegate* <in MetricSnapshotFrame, uint, byte*, int, int>)
            method.MethodHandle.GetFunctionPointer();

        byte[] batchBuffer = new byte[rowSize * rowCount];
        fixed (byte* pBatch = batchBuffer)
        {
            byte* cursor = pBatch;

            for (int i = 0; i < rowCount; i++)
            {
                var m = new EngineVitalsMetric
                {
                    ProcessedBytes = (ulong)(1_000_000 * (i + 1)),
                    FrameDurationMs = 16.0f + i,
                    TickCount = (uint)(500 + i),
                    ActiveWorkers = 8,
                    SaturationPct = (byte)(20 + i),
                    IsHealthy = true,
                };

                var frame = new MetricSnapshotFrame
                {
                    TimestampNs = baseTimestamp + (i * 1_000_000L),
                    MetricTypeId = metricTypeId,
                    NodeId = nodeId,
                    HighwayId = highwayId,
                    PayloadSize = (byte)metricSize,
                };
                Unsafe.CopyBlockUnaligned(frame.GetPayloadPtr(), &m, (uint)metricSize);

                int written = encoder(in frame, (uint)(i + 1), cursor, rowSize);
                Assert.Equal(rowSize, written);
                cursor += written;
            }
        }
        return batchBuffer;
    }

    private static unsafe (
        ClickHouseStoreDriver Driver,
        EgressDriverRegistry Registry,
        uint Slot
    ) CreateDriverAndRegistry(MethodInfo populateMethod, ClickHouseDriverOptions options)
    {
        var populateFn = (delegate* <ClickHouseMetricDescriptor*, bool, bool, void>)
            populateMethod.MethodHandle.GetFunctionPointer();

        var driver = new ClickHouseStoreDriver(options, populateFn);
        var registry = new EgressDriverRegistry(maxDrivers: 8);

        uint slot = driver.Register(registry);
        return (driver, registry, slot);
    }

    private static unsafe void DispatchTestMetric(
        EgressDriverRegistry registry,
        ClickHouseStoreDriver driver,
        uint slot,
        uint metricTypeId,
        ushort nodeId,
        byte highwayId,
        long timestampNs
    )
    {
        int metricSize = Unsafe.SizeOf<EngineVitalsMetric>();

        var m = new EngineVitalsMetric
        {
            ProcessedBytes = 99_000_000,
            FrameDurationMs = 4.16f,
            TickCount = 2000,
            ActiveWorkers = 32,
            SaturationPct = 90,
            IsHealthy = true,
        };

        var frame = new MetricSnapshotFrame
        {
            TimestampNs = timestampNs,
            MetricTypeId = metricTypeId,
            NodeId = nodeId,
            HighwayId = highwayId,
            PayloadSize = (byte)metricSize,
        };
        Unsafe.CopyBlockUnaligned(frame.GetPayloadPtr(), &m, (uint)metricSize);

        registry.DispatchMetrics(null, &frame, 1);
        driver.ForceSealAll();
    }

    private static unsafe byte[] SerializeEnvelope(in EventEnvelope envelope)
    {
        byte[] buffer = new byte[sizeof(EventEnvelope)];
        fixed (byte* pBuffer = buffer)
        fixed (EventEnvelope* pEnv = &envelope)
        {
            Unsafe.CopyBlockUnaligned(pBuffer, pEnv, (uint)sizeof(EventEnvelope));
        }
        return buffer;
    }

    private static unsafe byte[] SerializeMetricPayload<T>(
        Assembly assembly,
        string structName,
        uint metricTypeId,
        ushort nodeId,
        byte highwayId,
        long timestampNs,
        uint sequence,
        T payload
    )
        where T : unmanaged
    {
        int payloadSize = sizeof(T);
        int totalExpectedSize = 15 + payloadSize;

        var frame = new MetricSnapshotFrame
        {
            TimestampNs = timestampNs,
            MetricTypeId = metricTypeId,
            NodeId = nodeId,
            HighwayId = highwayId,
            PayloadSize = (byte)payloadSize,
        };
        Unsafe.CopyBlockUnaligned(frame.GetPayloadPtr(), &payload, (uint)payloadSize);

        var manifestType = assembly.GetType(
            "Observability.Egress.ClickHouse.Generated.ClickHouseMetricManifest"
        )!;
        var method = manifestType.GetMethod(
            $"Encode_{structName}",
            BindingFlags.Public | BindingFlags.Static
        )!;
        Assert.NotNull(method);

        var encoder = (delegate* <in MetricSnapshotFrame, uint, byte*, int, int>)
            method.MethodHandle.GetFunctionPointer();

        byte[] outputBuffer = new byte[totalExpectedSize];
        fixed (byte* pBuf = outputBuffer)
        {
            int written = encoder(in frame, sequence, pBuf, totalExpectedSize);
            Assert.Equal(totalExpectedSize, written);
        }

        return outputBuffer;
    }

    #endregion

    #region HTTP & Execution Helpers

    private async Task PostRowBinaryPayloadAsync(string insertQuery, byte[] payload)
    {
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _httpClient.PostAsync(
            $"?query={Uri.EscapeDataString(insertQuery)}",
            content
        );

        string err = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"ClickHouse rejected insert: {err}");
    }

    private async Task<JsonDocument> QuerySingleJsonRowAsync(string selectSql)
    {
        string raw = await _httpClient.GetStringAsync($"?query={Uri.EscapeDataString(selectSql)}");
        Assert.NotEmpty(raw);

        string[] lines = raw.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);

        return JsonDocument.Parse(lines[0]);
    }

    private async Task ExecuteSqlNonQueryAsync(string sql)
    {
        await using var connection = new ClickHouseConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task ApplySchemaStatementsAsync(IEnumerable<string> statements)
    {
        await using var connection = new ClickHouseConnection(_fixture.ConnectionString);
        await connection.OpenAsync();

        foreach (string statement in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static T ReadNumber<T>(JsonElement element, string propertyName)
        where T : struct
    {
        var prop = element.GetProperty(propertyName);
        string text =
            prop.ValueKind == JsonValueKind.String ? prop.GetString()! : prop.GetRawText();
        return (T)Convert.ChangeType(text, typeof(T), CultureInfo.InvariantCulture);
    }

    private (Assembly Assembly, IReadOnlyList<string> DdlStatements) CompileAndExtractArtifacts(
        string? sourceText = null
    )
    {
        var textToCompile = sourceText ?? TelemetryDefinitions;

        var props = new Dictionary<string, string>
        {
            ["build_property.ObservabilityEmitProbeExtensions"] = "true",
            ["build_property.ObservabilityEmitMetricDeclarations"] = "true",
            ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
            ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "true",
            ["build_property.ObservabilityEmitTelemetryManifest"] = "false",
            ["build_property.ObservabilityEmitEgressManifest"] = "false",
        };

        var (diagnostics, sources, compilation) = TestCompilationHelper.RunGenerator(
            textToCompile,
            props,
            references: TestCompilationHelper.AllReferences
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        Assert.Contains(sources, s => s.HintName == "ClickHouseSchemaDefinitions.g.cs");
        Assert.Contains(sources, s => s.HintName == "ClickHouseDriverWiring.g.cs");

        var assembly = TestCompilationHelper.CompileToAssembly(compilation);
        var statements = GetStaticFieldValue<IReadOnlyList<string>>(
            assembly,
            "Observability.Egress.ClickHouse.Generated.ClickHouseSchemaDefinitions",
            "All"
        );
        Assert.NotEmpty(statements);

        return (assembly, statements);
    }

    private static T GetStaticFieldValue<T>(Assembly assembly, string typeName, string fieldName)
    {
        var type = assembly.GetType(typeName);
        Assert.NotNull(type);

        var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(field);

        return (T)field.GetValue(null)!;
    }

    #endregion
}
