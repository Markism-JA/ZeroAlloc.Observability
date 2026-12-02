using Microsoft.CodeAnalysis;

namespace Observability.Generators.Tests.Emitters;

public sealed class ClickHouseDdlEmitterTests
{
    private const string TelemetryWithMetrics = """
        using System.Runtime.InteropServices;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Game.Telemetry;

        [TelemetryGroup("Order", GroupId = 0x0002)]
        public static partial class OrderEvents
        {
            [TelemetryEvent(0x00020010)]
            public static partial void Placed(
                this HighwayProbeContext ctx,
                [BitField(0, 32, ArgIndex = 0)] uint orderId,
                [BitField(0, 32, ArgIndex = 1)] float price,
                [BitField(32, 8, ArgIndex = 1)] sbyte status
            );
        }

        [TelemetryMetric(0x00000301, "table_player_latency")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct PlayerLatencyMetric
        {
            public ulong PlayerId;
            public float PingMs;
            public ushort Jitter;
        }
        """;

    private const string AutoHashedTelemetry = """
        using System.Runtime.InteropServices;
        using Observability.Core;
        using Observability.Core.Attributes;
        using Observability.Probe.Primitives;
        using Observability.Probe.Primitives.Events.Highway;

        namespace Game.Telemetry;

        [TelemetryGroup("Inventory")]
        public static partial class InventoryEvents
        {
            [TelemetryEvent("Item {itemId} equipped in slot {slotId}", Level = DiagnosticLevel.Info)]
            public static partial void ItemEquipped(
                this HighwayProbeContext ctx,
                [BitField(0, 32, ArgIndex = 0)] uint itemId,
                [BitField(32, 8, ArgIndex = 0)] byte slotId
            );
        }

        [TelemetryMetric("table_inventory_summary")]
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public partial struct InventorySummaryMetric
        {
            public ulong PlayerId;
            public uint TotalSlots;
            public uint UsedSlots;
        }
        """;

    #region Baseline DDL & Driver Isolation Tests

    [Fact]
    public void ClickHouseDdl_EmitsValidViewsTablesAndQueries_WithoutDriverDependencies()
    {
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            TelemetryWithMetrics,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
                ["build_property.ObservabilityEmitProbeExtensions"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);

        string ddlCode = schemaFile.SourceText.ToString();

        Assert.Contains("CREATE VIEW IF NOT EXISTS `v_order_placed_00020010`", ddlCode);
        Assert.Contains("SQL SECURITY INVOKER AS", ddlCode);
        Assert.Contains(
            "reinterpretAsFloat32(toUInt32(bitAnd(`Arg1`, 0xFFFFFFFF))) AS `price`",
            ddlCode
        );
        Assert.Contains(
            "reinterpretAsInt8(toUInt8(bitAnd(bitShiftRight(`Arg1`, 32), 0xFF))) AS `status`",
            ddlCode
        );

        Assert.Contains("PARTITION BY toDate(fromUnixTimestamp64Nano(`TimestampNs`))", ddlCode);
        Assert.Contains(
            "SETTINGS index_granularity = 8192, non_replicated_deduplication_window = 1000;",
            ddlCode
        );
        Assert.Contains("CREATE TABLE IF NOT EXISTS `table_player_latency`", ddlCode);
        Assert.Contains("ORDER BY (NodeId, HighwayId, TimestampNs)", ddlCode);

        Assert.Contains(
            "INSERT INTO `telemetry_events` (`TimestampNs`, `TemplateId`, `NodeId`, `HighwayId`, `Level`, `Arg0`, `Arg1`) FORMAT RowBinary",
            ddlCode
        );
        Assert.Contains(
            "INSERT INTO `table_player_latency` (`TimestampNs`, `NodeId`, `HighwayId`, `Sequence`, `PlayerId`, `PingMs`, `Jitter`) FORMAT RowBinary",
            ddlCode
        );
        Assert.Contains("BuildHttpIngestPath", ddlCode);

        Assert.DoesNotContain("ClickHouseMetricDescriptor", ddlCode);
        Assert.DoesNotContain("ClickHouseMetricManifest", ddlCode);
        Assert.DoesNotContain("ClickHouseEventRowBinaryDispatcher", ddlCode);
        Assert.DoesNotContain("Observability.Drivers", ddlCode);
    }

    [Fact]
    public void ClickHouseDriverWiring_EmitsMetricManifest_WithUnmanagedEncoderAndPopulateTable()
    {
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            TelemetryWithMetrics,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "false",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "true",
                ["build_property.ObservabilityEmitProbeExtensions"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var wiringFile = sources.FirstOrDefault(s => s.HintName == "ClickHouseDriverWiring.g.cs");
        Assert.NotNull(wiringFile.SourceText);

        string code = wiringFile.SourceText.ToString();

        Assert.Contains("public static unsafe class ClickHouseEventRowBinaryDispatcher", code);
        Assert.Contains("public const int EventRowSize = 32;", code);
        Assert.Contains(
            "WriteRowBinary(in EventEnvelope envelope, byte* dest, int capacity)",
            code
        );

        Assert.Contains("public const int TableCapacity = 65536;", code);
        Assert.Contains("public static int Encode_PlayerLatencyMetric(", code);
        Assert.Contains("PopulateTable(ClickHouseMetricDescriptor* table", code);
        Assert.Contains("GetDescriptor(uint metricTypeId", code);
    }

    [Fact]
    public void ClickHouseDdl_CompilesSuccessfully_InDefinitionsIsolation_WithoutDriverReferences()
    {
        var (diagnostics, sources, compilation) = TestCompilationHelper.RunGenerator(
            TelemetryWithMetrics,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
                ["build_property.ObservabilityEmitProbeExtensions"] = "true",
            },
            references: TestCompilationHelper.DefinitionsOnlyReferences
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Contains(sources, s => s.HintName == "ClickHouseSchemaDefinitions.g.cs");
        Assert.DoesNotContain(sources, s => s.HintName == "ClickHouseDriverWiring.g.cs");

        var assembly = TestCompilationHelper.CompileToAssembly(compilation);
        Assert.NotNull(assembly);
    }

    #endregion

    #region Formatting & Message Compilation

    [Fact]
    public void ClickHouseSchema_EmitsLevelNameAndMessageColumns_ForCustomAndDefaultFormatStrings()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;
            using Observability.Probe.Primitives.Events.Highway;

            namespace Simulation.Telemetry;

            [TelemetryGroup("World", GroupId = 0x0005)]
            public static partial class SimulationEvents
            {
                [TelemetryEvent(0x00050010, Format = "Entity {entityId} spawned at venue {venueId}")]
                public static partial void EntitySpawned(
                    this HighwayProbeContext ctx,
                    [BitField(0, 32, ArgIndex = 0)] uint entityId,
                    [BitField(32, 16, ArgIndex = 0)] short venueId
                );

                [TelemetryEvent(0x00050020)]
                public static partial void TickCompleted(
                    this HighwayProbeContext ctx,
                    [BitField(0, 64, ArgIndex = 0)] ulong tickId
                );

                [TelemetryEvent(0x00050030)]
                public static partial void SimulationHalted(this HighwayProbeContext ctx);
            }
            """;

        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);
        string ddlCode = schemaFile.SourceText.ToString();

        Assert.Contains("multiIf(", ddlCode);
        Assert.Contains("CREATE VIEW IF NOT EXISTS `v_world_entityspawned_00050010`", ddlCode);
        Assert.Contains("CREATE VIEW IF NOT EXISTS `v_world_tickcompleted_00050020`", ddlCode);
        Assert.Contains("CREATE VIEW IF NOT EXISTS `v_world_simulationhalted_00050030`", ddlCode);
    }

    [Fact]
    public void ClickHouseSchema_WithAutoHashedDefinitions_GeneratesBitPerfectViewsAndWiring()
    {
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            AutoHashedTelemetry,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "true",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        var wiringFile = sources.FirstOrDefault(s => s.HintName == "ClickHouseDriverWiring.g.cs");

        Assert.NotNull(schemaFile.SourceText);
        Assert.NotNull(wiringFile.SourceText);

        string ddlCode = schemaFile.SourceText.ToString();
        string wiringCode = wiringFile.SourceText.ToString();

        uint expectedEventId = TelemetryHasher.Hash32("Inventory.ItemEquipped");
        uint expectedMetricId = TelemetryHasher.Hash32("table_inventory_summary");

        Assert.Contains(
            $"CREATE VIEW IF NOT EXISTS `v_inventory_itemequipped_{expectedEventId:x8}`",
            ddlCode
        );
        Assert.Contains($"`TemplateId` = 0x{expectedEventId:X8}", ddlCode);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `table_inventory_summary`", ddlCode);
        Assert.Contains(
            $"0x{expectedMetricId:X8}U => ClickHouseMetricDescriptor.Create(",
            wiringCode
        );
    }

    #endregion

    #region Specifiers, Enums & Formatting Precision

    [Fact]
    public void ClickHouseSchema_SemanticFormatSpecifiers_EmitsExpectedClickHouseSqlFunctions()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;
            using Observability.Probe.Primitives.Events.Highway;

            namespace Engine.Telemetry;

            public static partial class SpecifierEvents
            {
                [TelemetryEvent("Worker {id:X2} lane {lane:X4} packet {pkt:X8} trace {trace:X16} unpadded {raw:X}", Level = DiagnosticLevel.Info)]
                public static partial void HexDump(
                    this HighwayProbeContext ctx,
                    [BitField(0, 8, ArgIndex = 0)] byte id,
                    [BitField(8, 16, ArgIndex = 0)] ushort lane,
                    [BitField(24, 32, ArgIndex = 0)] uint pkt,
                    [BitField(0, 64, ArgIndex = 1)] ulong trace,
                    [BitField(56, 8, ArgIndex = 0)] byte raw
                );

                [TelemetryEvent("Buffer {bytes:size} frames {count:qty} tick {tickNs:ms} wait {waitNs:us}", Level = DiagnosticLevel.Info)]
                public static partial void MetricsDump(
                    this HighwayProbeContext ctx,
                    [BitField(0, 64, ArgIndex = 0)] ulong bytes,
                    [BitField(0, 32, ArgIndex = 1)] uint count,
                    [BitField(32, 16, ArgIndex = 1)] ushort tickNs,
                    [BitField(48, 16, ArgIndex = 1)] ushort waitNs
                );

                [TelemetryEvent("Velocity {speed:F2} ratio {ratio:F4} link {isUp:UP/DOWN}", Level = DiagnosticLevel.Info)]
                public static partial void FloatAndToggle(
                    this HighwayProbeContext ctx,
                    [BitField(0, 32, ArgIndex = 0)] float speed,
                    [BitField(0, 64, ArgIndex = 1)] double ratio,
                    [BitField(32, 1, ArgIndex = 0)] bool isUp
                );
            }
            """;

        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);
        string ddl = schemaFile.SourceText.ToString();

        Assert.Contains("concat('0x', leftPad(hex(`id`), 2, '0'))", ddl);
        Assert.Contains("concat('0x', leftPad(hex(`lane`), 4, '0'))", ddl);
        Assert.Contains("concat('0x', leftPad(hex(`pkt`), 8, '0'))", ddl);
        Assert.Contains("concat('0x', leftPad(hex(`trace`), 16, '0'))", ddl);
        Assert.Contains("concat('0x', hex(`raw`))", ddl);
        Assert.Contains("formatReadableSize(`bytes`)", ddl);
        Assert.Contains("formatReadableQuantity(`count`)", ddl);
        Assert.Contains("concat(toString(round(`tickNs` / 1000000.0, 2)), ' ms')", ddl);
        Assert.Contains("concat(toString(round(`waitNs` / 1000.0, 2)), ' µs')", ddl);
        Assert.Contains("toString(round(`speed`, 2))", ddl);
        Assert.Contains("toString(round(`ratio`, 4))", ddl);
        Assert.Contains("if(`isUp`, 'UP', 'DOWN')", ddl);
    }

    [Fact]
    public void ClickHouseSchema_EnumAndFlags_EmitsEnum8Enum16AndFlagsLabelArrays()
    {
        const string source = """
            using System;
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;
            using Observability.Probe.Primitives.Events.Highway;

            namespace Engine.Telemetry;

            public enum ConnectionState : byte
            {
                Disconnected = 0,
                Connecting = 1,
                Connected = 2
            }

            [Flags]
            public enum PacketFlags : byte
            {
                None = 0,
                Encrypted = 1,
                Compressed = 2,
                Reliable = 4
            }

            public static partial class NetworkEvents
            {
                [TelemetryEvent("State is {state} with flags {flags}", Level = DiagnosticLevel.Info)]
                public static partial void ConnectionUpdated(
                    this HighwayProbeContext ctx,
                    [BitField(0, 8, ArgIndex = 0)] ConnectionState state,
                    [BitField(8, 8, ArgIndex = 0)] PacketFlags flags
                );
            }
            """;

        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);
        string ddl = schemaFile.SourceText.ToString();

        Assert.Contains(
            "CAST(toUInt8(bitAnd(`Arg0`, 0xFF)), 'Enum8(\\'Disconnected\\' = 0, \\'Connecting\\' = 1, \\'Connected\\' = 2)') AS `state`",
            ddl
        );
        Assert.Contains("toUInt8(bitAnd(bitShiftRight(`Arg0`, 8), 0xFF)) AS `flags`", ddl);
        Assert.Contains(
            "arrayMap(x -> x.1, arrayFilter(x -> bitTest(`flags`, x.2), [('Encrypted', 0), ('Compressed', 1), ('Reliable', 2)])) AS `flags_Labels`",
            ddl
        );
        Assert.Contains("arrayStringConcat(`flags_Labels`, ' | ')", ddl);
    }

    [Fact]
    public void ClickHouseSchema_EscapedBraces_UnescapesBracesInClickHouseConcat()
    {
        const string source = """
            using Observability.Core;
            using Observability.Core.Attributes;
            using Observability.Probe.Primitives;
            using Observability.Probe.Primitives.Events.Highway;

            namespace Engine.Telemetry;

            public static partial class LiteralEvents
            {
                [TelemetryEvent("Event {{escapedLiteral}} fired with code {code}", Level = DiagnosticLevel.Info)]
                public static partial void Escaped(
                    this HighwayProbeContext ctx,
                    [BitField(0, 32, ArgIndex = 0)] int code
                );
            }
            """;

        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);
        string ddl = schemaFile.SourceText.ToString();

        Assert.Contains("'Event {escapedLiteral} fired with code '", ddl);
    }

    [Fact]
    public void ClickHouseSchema_AllDefinitionsCollection_ContainsAllTablesAndViews()
    {
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            TelemetryWithMetrics,
            new Dictionary<string, string>
            {
                ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
                ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "false",
            }
        );

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var schemaFile = sources.FirstOrDefault(s =>
            s.HintName == "ClickHouseSchemaDefinitions.g.cs"
        );
        Assert.NotNull(schemaFile.SourceText);
        string ddl = schemaFile.SourceText.ToString();

        Assert.Contains("public static readonly IReadOnlyList<string> All = new[]", ddl);
        Assert.Contains("BaseEventsTable,", ddl);
        Assert.Contains("View_OrderEvents_Placed,", ddl);
        Assert.Contains("Table_PlayerLatencyMetric,", ddl);
    }

    #endregion
}
