using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Spectre.Console.Cli;

namespace Observability.Tools.SchemaExporter.Tests;

public sealed class SchemaExporterIntegrationTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _telemetryPath;
    private readonly string _driverPath;
    private readonly string _sqlPath;
    private readonly string _unifiedPath;

    public SchemaExporterIntegrationTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"SchemaExporterTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDir);

        _telemetryPath = Path.Combine(_testDir, "telemetry-schema.json");
        _driverPath = Path.Combine(_testDir, "egress-manifest.json");
        _sqlPath = Path.Combine(_testDir, "clickhouse-schema.sql");
        _unifiedPath = Path.Combine(_testDir, "unified-schema.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            try
            {
                Directory.Delete(_testDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup for test temporary directory
            }
        }
    }

    [Fact]
    public void Execute_ValidAssembly_WritesTelemetryAndDriverManifests()
    {
        string asm = Path.Combine(_testDir, "SingleTarget.dll");
        CompileTestAssembly(
            asm,
            telemetryJson: GetValidTelemetryJson(templateId: 1, metricTypeId: 1),
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0101)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-t", _telemetryPath, "-d", _driverPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitSuccess, exitCode);
        Assert.True(File.Exists(_telemetryPath));
        Assert.True(File.Exists(_driverPath));

        // 1. Verify Telemetry Schema
        using (var doc = JsonDocument.Parse(File.ReadAllText(_telemetryPath)))
        {
            var root = doc.RootElement;
            Assert.Equal("1.0.0", root.GetProperty("version").GetString());
            Assert.False(
                root.TryGetProperty("generatedUtc", out _),
                "generatedUtc must not exist in deterministic output"
            );
            Assert.Single(root.GetProperty("events").EnumerateArray());
            Assert.Single(root.GetProperty("metrics").EnumerateArray());
        }

        // 2. Verify Egress Manifest
        using (var doc = JsonDocument.Parse(File.ReadAllText(_driverPath)))
        {
            var root = doc.RootElement;
            Assert.Equal("1.0.0", root.GetProperty("version").GetString());
            Assert.False(
                root.TryGetProperty("generatedUtc", out _),
                "generatedUtc must not exist in deterministic output"
            );

            var drivers = root.GetProperty("drivers");
            Assert.Single(drivers.EnumerateArray());
            var driver = drivers[0];
            Assert.Equal(1, driver.GetProperty("driverTypeId").GetUInt16());
            Assert.Single(driver.GetProperty("slots").EnumerateArray());
            Assert.Single(driver.GetProperty("errors").EnumerateArray());
        }
    }

    [Fact]
    public void Execute_LegacyOutputFlag_MapsToTelemetryOutput()
    {
        string asm = Path.Combine(_testDir, "LegacyFlagTarget.dll");
        CompileTestAssembly(
            asm,
            telemetryJson: GetValidTelemetryJson(templateId: 1, metricTypeId: 1)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-o", _telemetryPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitSuccess, exitCode);
        Assert.True(File.Exists(_telemetryPath));
    }

    [Fact]
    public void Execute_MultiTarget_ConsolidatesEventsAndDriversDeterministically()
    {
        string asm1 = Path.Combine(_testDir, "CoreTelemetry.dll");
        CompileTestAssembly(
            asm1,
            telemetryJson: GetValidTelemetryJson(templateId: 200, metricTypeId: 10)
        );

        string asm2 = Path.Combine(_testDir, "ClickHouseDriver.dll");
        CompileTestAssembly(
            asm2,
            egressJson: GetValidEgressJson(driverTypeId: 2, errorCode: 0x0201)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run([asm1, asm2, "-t", _telemetryPath, "-d", _driverPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitSuccess, exitCode);
        Assert.True(File.Exists(_telemetryPath));
        Assert.True(File.Exists(_driverPath));

        using (var doc = JsonDocument.Parse(File.ReadAllText(_telemetryPath)))
        {
            var events = doc.RootElement.GetProperty("events");
            Assert.Single(events.EnumerateArray());
            Assert.Equal(200u, events[0].GetProperty("templateId").GetUInt32());
        }

        using (var doc = JsonDocument.Parse(File.ReadAllText(_driverPath)))
        {
            var drivers = doc.RootElement.GetProperty("drivers");
            Assert.Single(drivers.EnumerateArray());
            Assert.Equal(2, drivers[0].GetProperty("driverTypeId").GetUInt16());
        }
    }

    [Fact]
    public void Execute_Idempotent_PreservesFileTimestampsWhenContentUnchanged()
    {
        string asm = Path.Combine(_testDir, "IdempotentTarget.dll");
        CompileTestAssembly(
            asm,
            telemetryJson: GetValidTelemetryJson(templateId: 1, metricTypeId: 1),
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0101)
        );

        var app = new CommandApp<ExportCommand>();
        app.Run(["-a", asm, "-t", _telemetryPath, "-d", _driverPath, "--silent"]);

        DateTime initialTelemetryTime = File.GetLastWriteTimeUtc(_telemetryPath);
        DateTime initialDriverTime = File.GetLastWriteTimeUtc(_driverPath);

        Thread.Sleep(100);

        int secondExitCode = app.Run([
            "-a",
            asm,
            "-t",
            _telemetryPath,
            "-d",
            _driverPath,
            "--silent",
        ]);

        Assert.Equal(ExportCommand.ExitSuccess, secondExitCode);
        Assert.Equal(initialTelemetryTime, File.GetLastWriteTimeUtc(_telemetryPath));
        Assert.Equal(initialDriverTime, File.GetLastWriteTimeUtc(_driverPath));
    }

    [Fact]
    public void Execute_VerifyOnly_DetectsDriftWithoutModifyingDisk()
    {
        string asm = Path.Combine(_testDir, "DriftTarget.dll");
        CompileTestAssembly(
            asm,
            telemetryJson: GetValidTelemetryJson(templateId: 1, metricTypeId: 1)
        );

        File.WriteAllText(
            _telemetryPath,
            "{\"version\": \"0.0.1\", \"events\": [], \"metrics\": []}"
        );
        DateTime diskTimeBefore = File.GetLastWriteTimeUtc(_telemetryPath);

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-t", _telemetryPath, "--verify-only", "--silent"]);

        Assert.Equal(ExportCommand.ExitDriftDetected, exitCode);
        Assert.Equal(diskTimeBefore, File.GetLastWriteTimeUtc(_telemetryPath));
    }

    [Fact]
    public void Execute_UnifiedOutput_BundlesAllDefinitionsIntoSingleArtifact()
    {
        string asm = Path.Combine(_testDir, "UnifiedTarget.dll");
        CompileTestAssembly(
            asm,
            telemetryJson: GetValidTelemetryJson(templateId: 10, metricTypeId: 5),
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0101)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-u", _unifiedPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitSuccess, exitCode);
        Assert.True(File.Exists(_unifiedPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(_unifiedPath));
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("events", out var events));
        Assert.True(root.TryGetProperty("metrics", out var metrics));
        Assert.True(root.TryGetProperty("drivers", out var drivers));

        Assert.Single(events.EnumerateArray());
        Assert.Single(metrics.EnumerateArray());
        Assert.Single(drivers.EnumerateArray());
    }

    [Fact]
    public void Execute_ClickHouseSqlExport_ExtractsAndFormatsDdl()
    {
        string asm = Path.Combine(_testDir, "SqlTarget.dll");
        string ddl =
            "CREATE TABLE default.telemetry_events (EventId UInt64) ENGINE = MergeTree() ORDER BY EventId;";
        CompileTestAssembly(asm, sqlDdl: ddl);

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-s", _sqlPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitSuccess, exitCode);
        Assert.True(File.Exists(_sqlPath));

        string content = File.ReadAllText(_sqlPath);
        Assert.Contains("CREATE TABLE default.telemetry_events", content);
        Assert.EndsWith(";" + Environment.NewLine, content);
    }

    [Fact]
    public void Execute_Collision_DuplicateTemplateId_ReturnsManifestError()
    {
        string asm1 = Path.Combine(_testDir, "ConflictModuleA.dll");
        CompileTestAssembly(
            asm1,
            telemetryJson: GetValidTelemetryJson(templateId: 55, metricTypeId: 1)
        );

        string asm2 = Path.Combine(_testDir, "ConflictModuleB.dll");
        CompileTestAssembly(
            asm2,
            telemetryJson: GetValidTelemetryJson(templateId: 55, metricTypeId: 2)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run([asm1, asm2, "-t", _telemetryPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_telemetryPath));
    }

    [Fact]
    public void Execute_Collision_DuplicateMetricTypeId_ReturnsManifestError()
    {
        string asm1 = Path.Combine(_testDir, "MetricConflictA.dll");
        CompileTestAssembly(
            asm1,
            telemetryJson: GetValidTelemetryJson(templateId: 101, metricTypeId: 0x00000500U)
        );

        string asm2 = Path.Combine(_testDir, "MetricConflictB.dll");
        CompileTestAssembly(
            asm2,
            telemetryJson: GetValidTelemetryJson(templateId: 102, metricTypeId: 0x00000500U)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run([asm1, asm2, "-t", _telemetryPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_telemetryPath));
    }

    [Fact]
    public void Execute_Collision_DuplicateDriverTypeId_ReturnsManifestError()
    {
        string asm1 = Path.Combine(_testDir, "DriverModuleA.dll");
        CompileTestAssembly(
            asm1,
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0101)
        );

        string asm2 = Path.Combine(_testDir, "DriverModuleB.dll");
        CompileTestAssembly(
            asm2,
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0102)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run([asm1, asm2, "-d", _driverPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_driverPath));
    }

    [Fact]
    public void Execute_Collision_DuplicateDriverErrorCode_ReturnsManifestError()
    {
        string asm1 = Path.Combine(_testDir, "DriverFaultA.dll");
        CompileTestAssembly(
            asm1,
            egressJson: GetValidEgressJson(driverTypeId: 1, errorCode: 0x0201)
        );

        string asm2 = Path.Combine(_testDir, "DriverFaultB.dll");
        CompileTestAssembly(
            asm2,
            egressJson: GetValidEgressJson(driverTypeId: 2, errorCode: 0x0201)
        );

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run([asm1, asm2, "-d", _driverPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_driverPath));
    }

    [Fact]
    public void Execute_Validation_BitFieldOverflow_ReturnsManifestError()
    {
        string invalidTelemetryJson = """
            {
              "version": "1.0.0",
              "events": [
                {
                  "templateId": 1,
                  "templateIdHex": "0x00000001",
                  "parameters": [
                    { "name": "overflowParam", "bitOffset": 60, "bitWidth": 8 }
                  ]
                }
              ],
              "metrics": []
            }
            """;

        string asm = Path.Combine(_testDir, "OverflowBitFieldTarget.dll");
        CompileTestAssembly(asm, telemetryJson: invalidTelemetryJson);

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-t", _telemetryPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_telemetryPath));
    }

    [Fact]
    public void Execute_Validation_MetricPayloadTooLarge_ReturnsManifestError()
    {
        string oversizedMetricJson = """
            {
              "version": "1.0.0",
              "events": [],
              "metrics": [
                {
                  "metricTypeId": 1,
                  "metricTypeIdHex": "0x00000001",
                  "structName": "OversizedSnapshot",
                  "payloadSize": 72
                }
              ]
            }
            """;

        string asm = Path.Combine(_testDir, "OversizedMetricTarget.dll");
        CompileTestAssembly(asm, telemetryJson: oversizedMetricJson);

        var app = new CommandApp<ExportCommand>();
        int exitCode = app.Run(["-a", asm, "-t", _telemetryPath, "--silent"]);

        Assert.Equal(ExportCommand.ExitManifestError, exitCode);
        Assert.False(File.Exists(_telemetryPath));
    }

    // =========================================================================
    // Dynamic Roslyn Compilation & Fixture Helpers
    // =========================================================================

    private static string GetValidTelemetryJson(uint templateId, uint metricTypeId) =>
        $$"""
            {
              "version": "1.0.0",
              "events": [
                {
                  "templateId": {{templateId}},
                  "templateIdHex": "0x{{templateId:X8}}",
                  "groupName": "TestGroup",
                  "groupId": 1,
                  "containingClass": "TestEvents",
                  "methodName": "Event_{{templateId}}",
                  "level": 4,
                  "levelName": "INFO",
                  "format": "test format",
                  "parameters": [
                    { "name": "param1", "argIndex": 0, "bitOffset": 0, "bitWidth": 32 }
                  ]
                }
              ],
              "metrics": [
                {
                  "metricTypeId": {{metricTypeId}},
                  "metricTypeIdHex": "0x{{metricTypeId:X8}}",
                  "structName": "MetricSnapshot_{{metricTypeId}}",
                  "payloadSize": 32
                }
              ]
            }
            """;

    private static string GetValidEgressJson(ushort driverTypeId, int errorCode) =>
        $$"""
            {
              "version": "1.0.0",
              "drivers": [
                {
                  "driverTypeId": {{driverTypeId}},
                  "driverTypeIdHex": "0x{{driverTypeId:X4}}",
                  "name": "Driver_{{driverTypeId}}",
                  "className": "Driver_{{driverTypeId}}Store",
                  "description": "Synthetic test driver",
                  "slots": [
                    { "slotIndex": 0, "name": "CustomSlot0", "unit": "batches", "description": "Slot 0" }
                  ],
                  "errors": [
                    { "code": {{errorCode}}, "codeHex": "0x{{errorCode:X4}}", "name": "Fault_{{errorCode:X4}}", "description": "Fault desc" }
                  ]
                }
              ]
            }
            """;

    private static void CompileTestAssembly(
        string dllPath,
        string? telemetryJson = null,
        string? egressJson = null,
        string? sqlDdl = null
    )
    {
        var sb = new StringBuilder();

        if (telemetryJson != null)
        {
            sb.AppendLine("namespace Observability.Generated");
            sb.AppendLine("{");
            sb.AppendLine("    public static class TelemetryManifest");
            sb.AppendLine("    {");
            sb.AppendLine(
                "        public const string JsonSchema = @\""
                    + telemetryJson.Replace("\"", "\"\"")
                    + "\";"
            );
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        if (egressJson != null)
        {
            sb.AppendLine("namespace Observability.Generated");
            sb.AppendLine("{");
            sb.AppendLine("    public static class EgressManifest");
            sb.AppendLine("    {");
            sb.AppendLine(
                "        public const string JsonSchema = @\""
                    + egressJson.Replace("\"", "\"\"")
                    + "\";"
            );
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        if (sqlDdl != null)
        {
            sb.AppendLine("namespace Observability.Generated");
            sb.AppendLine("{");
            sb.AppendLine("    public static class ClickHouseSchemaDefinitions");
            sb.AppendLine("    {");
            sb.AppendLine(
                "        public const string BaseEventsTable = @\""
                    + sqlDdl.Replace("\"", "\"\"")
                    + "\";"
            );
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        var syntaxTree = CSharpSyntaxTree.ParseText(sb.ToString());

        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        };

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string systemRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
        if (File.Exists(systemRuntime))
        {
            references.Add(MetadataReference.CreateFromFile(systemRuntime));
        }

        var compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(dllPath),
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        using var peStream = File.Create(dllPath);
        var result = compilation.Emit(peStream);

        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"Failed to compile test fixture assembly '{dllPath}': "
                    + string.Join(Environment.NewLine, result.Diagnostics)
            );
        }
    }
}
