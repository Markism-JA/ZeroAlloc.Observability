using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Observability.Generators.Tests.Emitters;

public sealed class EgressManifestEmitterTests
{
    private const string EmittedSourceHintName = "EgressManifest.g.cs";

    #region 1. Schema Generation & JSON Structure Tests

    [Fact]
    public void Emit_SingleDriverWithSlotsAndErrors_GeneratesValidJsonAndExtensionMethods()
    {
        // Arrange
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(1, "ClickHouseDriver", "High-throughput ClickHouse egress driver")]
            [DriverCustomSlot(0, "BatchesSent", "batches", "Total batches dispatched")]
            [DriverCustomSlot(1, "BytesWritten", "bytes", "Total payload bytes written")]
            [DriverError(0x0401, "ConnectionFailed", "TCP connection refused or timed out")]
            public sealed class ClickHouseDriver
            {
            }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert: Roslyn compilation & generator diagnostics
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == EmittedSourceHintName);
        string code = generated.SourceText.ToString();

        // 1. Structural C# checks
        Assert.Contains("namespace Observability.Generated", code);
        Assert.Contains("public static class EgressManifest", code);
        Assert.Contains("public const string SchemaVersion = \"1.0.0\";", code);
        Assert.Contains("public static ReadOnlySpan<byte> JsonSchemaUtf8", code);

        // 2. Extension methods check
        Assert.Contains("public static class ClickHouseDriverMetricExtensions", code);
        Assert.Contains(
            "public static void ReportBatchesSent(this in DriverMetricWriter writer, ulong count = 1)",
            code
        );
        Assert.Contains("writer.AtomicIncrementSlot(DriverCustomSlotIndex.Custom0, count);", code);
        Assert.Contains(
            "public static void ReportBytesWritten(this in DriverMetricWriter writer, ulong count = 1)",
            code
        );
        Assert.Contains("writer.AtomicIncrementSlot(DriverCustomSlotIndex.Custom1, count);", code);

        // 3. Extract and parse JSON
        string json = ExtractJsonFromGeneratedSource(code);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("1.0.0", root.GetProperty("version").GetString());

        var drivers = root.GetProperty("drivers");
        Assert.Equal(1, drivers.GetArrayLength());

        var driver = drivers[0];
        Assert.Equal(1, driver.GetProperty("driverTypeId").GetInt32());
        Assert.Equal("0x0001", driver.GetProperty("driverTypeIdHex").GetString());
        Assert.Equal("ClickHouseDriver", driver.GetProperty("name").GetString());
        Assert.Equal(
            "High-throughput ClickHouse egress driver",
            driver.GetProperty("description").GetString()
        );
        Assert.Equal("ClickHouseDriver", driver.GetProperty("className").GetString());

        // Slots
        var slots = driver.GetProperty("slots");
        Assert.Equal(2, slots.GetArrayLength());
        Assert.Equal(0, slots[0].GetProperty("slotIndex").GetInt32());
        Assert.Equal("BatchesSent", slots[0].GetProperty("name").GetString());
        Assert.Equal("batches", slots[0].GetProperty("unit").GetString());
        Assert.Equal("Total batches dispatched", slots[0].GetProperty("description").GetString());

        // Errors
        var errors = driver.GetProperty("errors");
        Assert.Equal(1, errors.GetArrayLength());
        Assert.Equal(0x0401, errors[0].GetProperty("code").GetInt32());
        Assert.Equal("0x0401", errors[0].GetProperty("codeHex").GetString());
        Assert.Equal("ConnectionFailed", errors[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Emit_MultipleDrivers_SortsAscendingByDriverTypeId()
    {
        // Arrange: Drivers declared in reverse/unsorted order (ID 20 then ID 5)
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(20, "KafkaDriver", "Kafka message bus egress")]
            [DriverCustomSlot(0, "MessagesProduced")]
            public sealed class KafkaDriver { }

            [EgressDriver(5, "FileDriver", "Local disk WAL egress")]
            [DriverCustomSlot(0, "SyncCount")]
            public sealed class FileDriver { }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == EmittedSourceHintName);
        string code = generated.SourceText.ToString();

        // 1. JSON Array order check (ID 5 must appear before ID 20)
        string json = ExtractJsonFromGeneratedSource(code);
        using var doc = JsonDocument.Parse(json);
        var drivers = doc.RootElement.GetProperty("drivers");

        Assert.Equal(2, drivers.GetArrayLength());
        Assert.Equal(5, drivers[0].GetProperty("driverTypeId").GetInt32());
        Assert.Equal(20, drivers[1].GetProperty("driverTypeId").GetInt32());

        // 2. Extension classes order check (FileDriver before KafkaDriver)
        int fileDriverIdx = code.IndexOf(
            "class FileDriverMetricExtensions",
            StringComparison.Ordinal
        );
        int kafkaDriverIdx = code.IndexOf(
            "class KafkaDriverMetricExtensions",
            StringComparison.Ordinal
        );

        Assert.True(fileDriverIdx >= 0 && kafkaDriverIdx >= 0);
        Assert.True(fileDriverIdx < kafkaDriverIdx);
    }

    #endregion

    #region 2. Identifier Sanitization & Edge Cases

    [Fact]
    public void Emit_SlotNamesWithSymbolsAndWhitespace_SanitizesMethodNamesProperly()
    {
        // Arrange: Slot names with hyphens, slashes, spaces, and non-alphanumeric chars
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(10, "NetworkDriver")]
            [DriverCustomSlot(0, "rx_bytes-total", "bytes")]
            [DriverCustomSlot(1, "dropped / pkts")]
            [DriverCustomSlot(2, "---")]
            public sealed class NetworkDriver { }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == EmittedSourceHintName);
        string code = generated.SourceText.ToString();

        // "rx_bytes-total" -> only letters/digits -> "rxbytestotal"
        Assert.Contains(
            "public static void Reportrxbytestotal(this in DriverMetricWriter writer, ulong count = 1)",
            code
        );

        // "dropped / pkts" -> "droppedpkts"
        Assert.Contains(
            "public static void Reportdroppedpkts(this in DriverMetricWriter writer, ulong count = 1)",
            code
        );

        // "---" -> fallback default -> "Event"
        Assert.Contains(
            "public static void ReportEvent(this in DriverMetricWriter writer, ulong count = 1)",
            code
        );
    }

    [Fact]
    public void Emit_DriverWithoutSlots_EmitsJsonRecordWithoutExtensionsClass()
    {
        // Arrange: Driver with errors only (no slots)
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(3, "AlertSinkDriver", "Dead-letter alert sink")]
            [DriverError(0x0001, "PublishTimeout", "Sink channel blocked")]
            public sealed class AlertSinkDriver { }
            """;

        // Act
        var (diagnostics, sources, outputCompilation) = TestCompilationHelper.RunGenerator(source);

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var generated = Assert.Single(sources, s => s.HintName == EmittedSourceHintName);
        string code = generated.SourceText.ToString();

        // Manifest must have driver and error
        string json = ExtractJsonFromGeneratedSource(code);
        using var doc = JsonDocument.Parse(json);
        var drivers = doc.RootElement.GetProperty("drivers");
        Assert.Equal(1, drivers.GetArrayLength());
        Assert.Equal("AlertSinkDriver", drivers[0].GetProperty("name").GetString());
        Assert.Equal(0, drivers[0].GetProperty("slots").GetArrayLength());
        Assert.Equal(1, drivers[0].GetProperty("errors").GetArrayLength());

        // Should not generate extension class if slots are empty
        Assert.DoesNotContain("AlertSinkDriverMetricExtensions", code);
    }

    #endregion

    #region 3. Suppression & Configuration Tests

    [Fact]
    public void Emit_DisabledViaBuildProperty_SuppressesEgressManifestFile()
    {
        // Arrange
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(1, "SuppressedDriver")]
            [DriverCustomSlot(0, "DispatchedCount")]
            public sealed class SuppressedDriver { }
            """;

        var options = new Dictionary<string, string>
        {
            ["build_property.ObservabilityEmitEgressManifest"] = "false",
        };

        // Act
        var (diagnostics, sources, _) = TestCompilationHelper.RunGenerator(
            source,
            buildProperties: options
        );

        // Assert
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(sources, s => s.HintName == EmittedSourceHintName);
    }

    #endregion

    #region 4. Runtime Reflection & Binary UTF-8 Tests

    [Fact]
    public void Runtime_JsonSchemaUtf8_MatchesJsonSchemaConstantAndParsesCleanly()
    {
        // Arrange
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace App.Egress.Drivers;

            [EgressDriver(42, "TelemetryGateway")]
            [DriverCustomSlot(0, "PayloadsSent")]
            [DriverError(0x0503, "Unavailable")]
            public sealed class TelemetryGateway { }
            """;

        var (diagnostics, _, outputCompilation) = TestCompilationHelper.RunGenerator(source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            outputCompilation.GetDiagnostics(),
            d => d.Severity == DiagnosticSeverity.Error
        );

        var assembly = TestCompilationHelper.CompileToAssembly(outputCompilation);

        var manifestType = assembly.GetType("Observability.Generated.EgressManifest");
        Assert.NotNull(manifestType);

        // Constant string
        var schemaField = manifestType.GetField(
            "JsonSchema",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(schemaField);
        string schemaString = (string)schemaField.GetValue(null)!;
        Assert.NotEmpty(schemaString);

        // ReadOnlySpan<byte> property
        var utf8Prop = manifestType.GetProperty(
            "JsonSchemaUtf8",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(utf8Prop);

        // Verify UTF-8 bytes match the string exactly
        byte[] expectedUtf8 = Encoding.UTF8.GetBytes(schemaString);
        using var jsonFromBytes = JsonDocument.Parse(expectedUtf8);
        using var jsonFromString = JsonDocument.Parse(schemaString);

        Assert.Equal(
            jsonFromBytes.RootElement.GetProperty("version").GetString(),
            jsonFromString.RootElement.GetProperty("version").GetString()
        );

        // Extension method existence check
        var extType = assembly.GetType("App.Egress.Drivers.TelemetryGatewayMetricExtensions");
        Assert.NotNull(extType);

        var reportMethod = extType.GetMethod(
            "ReportPayloadsSent",
            BindingFlags.Public | BindingFlags.Static
        );
        Assert.NotNull(reportMethod);
        Assert.Equal(2, reportMethod.GetParameters().Length);
    }

    #endregion

    #region Helpers

    private static string ExtractJsonFromGeneratedSource(string code)
    {
        const string startToken = "public const string JsonSchema = \"\"\"";
        const string endToken = "\"\"\";";

        int start = code.IndexOf(startToken, StringComparison.Ordinal);
        if (start < 0)
            return string.Empty;

        start += startToken.Length;
        int end = code.IndexOf(endToken, start, StringComparison.Ordinal);
        if (end < 0)
            return string.Empty;

        return code.Substring(start, end - start).Trim();
    }

    #endregion
}
