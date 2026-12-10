using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Tools.SchemaExporter;

public sealed class ExportCommand : Command<ExportCommandSettings>
{
    public const int ExitSuccess = 0;
    public const int ExitArgumentError = 1;
    public const int ExitAssemblyLoadError = 2;
    public const int ExitManifestError = 3;
    public const int ExitDriftDetected = 4;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    protected override int Execute(
        CommandContext context,
        ExportCommandSettings settings,
        CancellationToken cancellationToken
    )
    {
        var stopwatch = Stopwatch.StartNew();
        bool isHeadless =
            settings.Silent
            || Console.IsOutputRedirected
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));

        try
        {
            // 1. Resolve all targets (.csproj / .dll)
            var resolvedAssemblies = new List<string>();
            foreach (string rawTarget in settings.GetAllRawTargets())
            {
                string dll = TargetResolver.ResolveToAssembly(
                    rawTarget,
                    settings.Configuration,
                    settings.AutoBuild
                );
                resolvedAssemblies.Add(dll);
            }

            resolvedAssemblies = resolvedAssemblies
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (resolvedAssemblies.Count == 0)
            {
                if (!isHeadless)
                {
                    AnsiConsole.MarkupLine("[bold red]ERROR:[/] No target assemblies resolved.");
                }

                return ExitArgumentError;
            }

            // 2. Build MetadataLoadContext across target directories
            var searchDirs = resolvedAssemblies
                .Select(Path.GetDirectoryName)
                .Concat(new[] { RuntimeEnvironment.GetRuntimeDirectory() })
                .Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d))
                .Select(d => Path.GetFullPath(d!))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            var resolverPaths = searchDirs
                .SelectMany(d => Directory.GetFiles(d, "*.dll"))
                .DistinctBy(Path.GetFileName)
                .ToList();

            using var mlc = new MetadataLoadContext(new PathAssemblyResolver(resolverPaths));
            var loadedAssemblies = resolvedAssemblies
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(mlc.LoadFromAssemblyPath)
                .ToList();

            // 3. Consolidate Artifacts
            // Artifact A: Telemetry Schema (Events & Metrics)
            var telemetryDoc = ConsolidateTelemetrySchema(
                loadedAssemblies,
                out int eventCount,
                out int metricCount
            );
            string? normalizedTelemetryJson =
                telemetryDoc != null ? FormatJson(telemetryDoc, settings.Minify) : null;
            string? telemetryHash =
                normalizedTelemetryJson != null ? ComputeSha256(normalizedTelemetryJson) : null;
            bool telemetryChanged =
                normalizedTelemetryJson != null
                && HasFileChanged(settings.TelemetryOutputPath, telemetryHash!);

            // Artifact B: Egress Driver Manifest
            var driverDoc = ConsolidateDriverManifest(
                loadedAssemblies,
                out int driverCount,
                out int slotCount,
                out int errorCount
            );
            string? normalizedDriverJson =
                driverDoc != null ? FormatJson(driverDoc, settings.Minify) : null;
            string? driverHash =
                normalizedDriverJson != null ? ComputeSha256(normalizedDriverJson) : null;
            bool driverChanged =
                normalizedDriverJson != null
                && HasFileChanged(settings.DriverOutputPath, driverHash!);

            // Artifact C: ClickHouse SQL DDL
            string? mergedSql = !string.IsNullOrWhiteSpace(settings.SqlOutputPath)
                ? ConsolidateClickHouseSql(loadedAssemblies)
                : null;
            string? sqlHash = mergedSql != null ? ComputeSha256(mergedSql) : null;
            bool sqlChanged =
                mergedSql != null && HasFileChanged(settings.SqlOutputPath!, sqlHash!);

            // Artifact D: Unified Schema (Optional)
            string? normalizedUnifiedJson = null;
            string? unifiedHash = null;
            bool unifiedChanged = false;

            if (
                !string.IsNullOrWhiteSpace(settings.UnifiedOutputPath)
                && (telemetryDoc != null || driverDoc != null)
            )
            {
                var unifiedDoc = new JsonObject
                {
                    ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
                    ["version"] = "1.0.0",
                    ["events"] =
                        telemetryDoc?["events"] != null
                            ? JsonNode.Parse(telemetryDoc["events"]!.ToJsonString())
                            : new JsonArray(),
                    ["metrics"] =
                        telemetryDoc?["metrics"] != null
                            ? JsonNode.Parse(telemetryDoc["metrics"]!.ToJsonString())
                            : new JsonArray(),
                    ["drivers"] =
                        driverDoc?["drivers"] != null
                            ? JsonNode.Parse(driverDoc["drivers"]!.ToJsonString())
                            : new JsonArray(),
                };
                normalizedUnifiedJson = FormatJson(unifiedDoc, settings.Minify);
                unifiedHash = ComputeSha256(normalizedUnifiedJson);
                unifiedChanged = HasFileChanged(settings.UnifiedOutputPath, unifiedHash);
            }

            // 4. Verify Drift Mode (CI Gate)
            if (settings.VerifyOnly)
            {
                stopwatch.Stop();
                bool hasDrift = telemetryChanged || driverChanged || sqlChanged || unifiedChanged;

                if (!isHeadless)
                {
                    RenderDockerVerifyView(
                        resolvedAssemblies,
                        settings,
                        telemetryDoc != null,
                        telemetryChanged,
                        driverDoc != null,
                        driverChanged,
                        mergedSql != null,
                        sqlChanged,
                        normalizedUnifiedJson != null,
                        unifiedChanged,
                        stopwatch.Elapsed
                    );
                }

                return hasDrift ? ExitDriftDetected : ExitSuccess;
            }

            // 5. Atomic File Writes
            bool telemetryWritten = false;
            if (telemetryChanged && normalizedTelemetryJson != null)
            {
                WriteFileAtomically(settings.TelemetryOutputPath, normalizedTelemetryJson);
                telemetryWritten = true;
            }

            bool driverWritten = false;
            if (driverChanged && normalizedDriverJson != null)
            {
                WriteFileAtomically(settings.DriverOutputPath, normalizedDriverJson);
                driverWritten = true;
            }

            bool sqlWritten = false;
            if (
                sqlChanged
                && mergedSql != null
                && !string.IsNullOrWhiteSpace(settings.SqlOutputPath)
            )
            {
                WriteFileAtomically(settings.SqlOutputPath, mergedSql);
                sqlWritten = true;
            }

            bool unifiedWritten = false;
            if (
                unifiedChanged
                && normalizedUnifiedJson != null
                && !string.IsNullOrWhiteSpace(settings.UnifiedOutputPath)
            )
            {
                WriteFileAtomically(settings.UnifiedOutputPath, normalizedUnifiedJson);
                unifiedWritten = true;
            }

            stopwatch.Stop();

            // 6. Docker-style BuildKit Presentation
            if (!isHeadless)
            {
                RenderDockerExportView(
                    resolvedAssemblies,
                    settings,
                    eventCount,
                    metricCount,
                    driverCount,
                    slotCount,
                    errorCount,
                    telemetryHash,
                    driverHash,
                    sqlHash,
                    unifiedHash,
                    telemetryWritten,
                    driverWritten,
                    sqlWritten,
                    unifiedWritten,
                    stopwatch.Elapsed
                );
            }

            return ExitSuccess;
        }
        catch (FileNotFoundException ex)
        {
            if (!isHeadless)
            {
                AnsiConsole.MarkupLine("[bold red]ERROR:[/] File not found.");
                AnsiConsole.WriteLine(ex.Message);
            }

            return ExitArgumentError;
        }
        catch (BadImageFormatException ex)
        {
            if (!isHeadless)
            {
                AnsiConsole.MarkupLine("[bold red]ERROR:[/] Failed to load assembly binary.");
                AnsiConsole.WriteLine(ex.Message);
            }

            return ExitAssemblyLoadError;
        }
        catch (InvalidDataException ex)
        {
            if (!isHeadless)
            {
                AnsiConsole.MarkupLine(
                    "[bold red]ERROR:[/] Schema collision or integrity failure."
                );
                AnsiConsole.WriteLine(ex.Message);
            }

            return ExitManifestError;
        }
        catch (Exception ex)
        {
            if (!isHeadless)
            {
                AnsiConsole.WriteException(ex);
            }

            return ExitManifestError;
        }
    }

    #region Docker-Style CLI Renderers

    private static void RenderDockerExportView(
        List<string> assemblies,
        ExportCommandSettings settings,
        int eventCount,
        int metricCount,
        int driverCount,
        int slotCount,
        int errorCount,
        string? telemetryHash,
        string? driverHash,
        string? sqlHash,
        string? unifiedHash,
        bool telemetryWritten,
        bool driverWritten,
        bool sqlWritten,
        bool unifiedWritten,
        TimeSpan elapsed
    )
    {
        int exportSteps = 0;
        if (telemetryHash != null)
            exportSteps++;
        if (driverHash != null)
            exportSteps++;
        if (!string.IsNullOrWhiteSpace(settings.SqlOutputPath))
            exportSteps++;
        if (!string.IsNullOrWhiteSpace(settings.UnifiedOutputPath))
            exportSteps++;

        int totalActions = 1 + exportSteps; // 1 internal load + export steps
        int currentStep = 1;

        // Docker BuildKit Header: [+] <Action> <Time> (<Completed>/<Total>) DONE
        AnsiConsole.MarkupLine(
            $"[bold cyan][[+]][/] [bold white]Exporting observability schemas[/] [dim]{elapsed.TotalSeconds:F2}s ({totalActions}/{totalActions})[/] [bold green]DONE[/]"
        );

        // [internal] Load target assemblies
        PrintDockerLine(
            $" [bold blue]=>[/] [[internal]] load {assemblies.Count} target {(assemblies.Count == 1 ? "assembly" : "assemblies")}",
            $"{elapsed.TotalSeconds * 0.2:F2}s",
            "dim"
        );
        foreach (var asm in assemblies)
        {
            PrintDockerSubLine(
                $" [bold blue]=>[/]   [dim]•[/] loaded [white]{Markup.Escape(Path.GetFileName(asm))}[/]",
                "cached",
                "dim"
            );
        }

        // Export 1: Telemetry Schema
        if (telemetryHash != null)
        {
            string status = telemetryWritten ? "updated" : "unchanged";
            string statusStyle = telemetryWritten ? "bold green" : "dim";

            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{exportSteps}]] export telemetry schema -> [dim]{Markup.Escape(settings.TelemetryOutputPath)}[/]",
                status,
                statusStyle
            );
            PrintDockerMetadata(
                $"{eventCount} events, {metricCount} metrics [dim](sha256:{telemetryHash[..8]})[/]"
            );
        }

        // Export 2: Egress Driver Manifest
        if (driverHash != null)
        {
            string status = driverWritten ? "updated" : "unchanged";
            string statusStyle = driverWritten ? "bold green" : "dim";

            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{exportSteps}]] export egress manifest -> [dim]{Markup.Escape(settings.DriverOutputPath)}[/]",
                status,
                statusStyle
            );
            PrintDockerMetadata(
                $"{driverCount} drivers, {slotCount} slots, {errorCount} errors [dim](sha256:{driverHash[..8]})[/]"
            );
        }

        // Export 3: ClickHouse SQL
        if (!string.IsNullOrWhiteSpace(settings.SqlOutputPath))
        {
            string status = sqlWritten ? "updated" : "unchanged";
            string statusStyle = sqlWritten ? "bold green" : "dim";

            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{exportSteps}]] export clickhouse sql -> [dim]{Markup.Escape(settings.SqlOutputPath)}[/]",
                status,
                statusStyle
            );
            if (sqlHash != null)
            {
                PrintDockerMetadata($"ddl migration statements [dim](sha256:{sqlHash[..8]})[/]");
            }
        }

        // Export 4: Unified Schema
        if (!string.IsNullOrWhiteSpace(settings.UnifiedOutputPath))
        {
            string status = unifiedWritten ? "updated" : "unchanged";
            string statusStyle = unifiedWritten ? "bold green" : "dim";

            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep}/{exportSteps}]] export unified schema -> [dim]{Markup.Escape(settings.UnifiedOutputPath)}[/]",
                status,
                statusStyle
            );
            if (unifiedHash != null)
            {
                PrintDockerMetadata($"consolidated schema [dim](sha256:{unifiedHash[..8]})[/]");
            }
        }

        AnsiConsole.WriteLine();
    }

    private static void RenderDockerVerifyView(
        List<string> assemblies,
        ExportCommandSettings settings,
        bool hasTelemetry,
        bool telemetryDrift,
        bool hasDriver,
        bool driverDrift,
        bool hasSql,
        bool sqlDrift,
        bool hasUnified,
        bool unifiedDrift,
        TimeSpan elapsed
    )
    {
        int verifySteps = 0;
        if (hasTelemetry)
            verifySteps++;
        if (hasDriver)
            verifySteps++;
        if (hasSql)
            verifySteps++;
        if (hasUnified)
            verifySteps++;

        int totalActions = 1 + verifySteps;
        int currentStep = 1;
        bool hasAnyDrift = telemetryDrift || driverDrift || sqlDrift || unifiedDrift;

        string headerBadge = hasAnyDrift ? "[bold red]FAILED[/]" : "[bold green]VERIFIED[/]";
        AnsiConsole.MarkupLine(
            $"[bold cyan][[+]][/] [bold white]Verifying schema contracts[/] [dim]{elapsed.TotalSeconds:F2}s ({totalActions}/{totalActions})[/] {headerBadge}"
        );

        PrintDockerLine(
            $" [bold blue]=>[/] [[internal]] inspect {assemblies.Count} target {(assemblies.Count == 1 ? "assembly" : "assemblies")}",
            "cached",
            "dim"
        );

        if (hasTelemetry)
        {
            string status = telemetryDrift ? "DRIFT" : "match";
            string style = telemetryDrift ? "bold red" : "green";
            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{verifySteps}]] verify telemetry schema: [dim]{Markup.Escape(settings.TelemetryOutputPath)}[/]",
                status,
                style
            );
        }

        if (hasDriver)
        {
            string status = driverDrift ? "DRIFT" : "match";
            string style = driverDrift ? "bold red" : "green";
            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{verifySteps}]] verify driver manifest: [dim]{Markup.Escape(settings.DriverOutputPath)}[/]",
                status,
                style
            );
        }

        if (hasSql)
        {
            string status = sqlDrift ? "DRIFT" : "match";
            string style = sqlDrift ? "bold red" : "green";
            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep++}/{verifySteps}]] verify clickhouse sql: [dim]{Markup.Escape(settings.SqlOutputPath ?? "")}[/]",
                status,
                style
            );
        }

        if (hasUnified)
        {
            string status = unifiedDrift ? "DRIFT" : "match";
            string style = unifiedDrift ? "bold red" : "green";
            PrintDockerLine(
                $" [bold blue]=>[/] [[{currentStep}/{verifySteps}]] verify unified schema: [dim]{Markup.Escape(settings.UnifiedOutputPath ?? "")}[/]",
                status,
                style
            );
        }

        AnsiConsole.WriteLine();

        if (hasAnyDrift)
        {
            AnsiConsole.MarkupLine(
                "[bold red]ERROR:[/] On-disk schema drift detected against compiled assemblies.\n"
                    + "[dim]Re-run exporter without --verify-only to synchronize artifacts with code.[/]\n"
            );
        }
    }

    private static void PrintDockerLine(string rawLeft, string rawRight, string rightStyle)
    {
        int targetWidth = Math.Clamp(AnsiConsole.Profile.Width - 4, 60, 100);
        string plainLeft = Markup.Remove(rawLeft);
        string plainRight = Markup.Remove(rawRight);

        int padding = Math.Max(2, targetWidth - plainLeft.Length - plainRight.Length);
        string rightPart = string.IsNullOrEmpty(rawRight)
            ? string.Empty
            : $"[{rightStyle}]{Markup.Escape(rawRight)}[/]";

        AnsiConsole.MarkupLine($"{rawLeft}{new string(' ', padding)}{rightPart}");
    }

    private static void PrintDockerSubLine(string rawLeft, string rawRight, string rightStyle)
    {
        PrintDockerLine($"  {rawLeft}", rawRight, rightStyle);
    }

    private static void PrintDockerMetadata(string rawText)
    {
        // Clean 8-space indentation under the arrow step for secondary metadata
        AnsiConsole.MarkupLine($"        [dim]{rawText}[/]");
    }

    #endregion

    #region Consolidation & File Helpers

    private static JsonObject? ConsolidateTelemetrySchema(
        IEnumerable<Assembly> assemblies,
        out int totalEvents,
        out int totalMetrics
    )
    {
        totalEvents = 0;
        totalMetrics = 0;

        var eventList = new List<JsonNode>();
        var metricList = new List<JsonNode>();

        var seenTemplateIds = new Dictionary<uint, (string Identifier, string Assembly)>();
        var seenMetricIds =
            new Dictionary<uint, (string StructName, string TableName, string Assembly)>();
        bool foundAny = false;

        foreach (var assembly in assemblies)
        {
            string assemblyName = assembly.GetName().Name ?? "UnknownAssembly";
            Type? telemetryType = assembly.GetType("Observability.Generated.TelemetryManifest");
            if (telemetryType == null)
                continue;

            FieldInfo? jsonField = telemetryType.GetField(
                "JsonSchema",
                BindingFlags.Public | BindingFlags.Static
            );
            if (
                jsonField?.GetRawConstantValue() is not string tJson
                || string.IsNullOrWhiteSpace(tJson)
            )
                continue;

            foundAny = true;
            using var doc = JsonDocument.Parse(tJson);
            var root = doc.RootElement;

            if (root.TryGetProperty("events", out var evArray))
            {
                foreach (var ev in evArray.EnumerateArray())
                {
                    uint id = ev.GetProperty("templateId").GetUInt32();
                    string groupName = ev.TryGetProperty("groupName", out var g)
                        ? g.GetString() ?? ""
                        : "";
                    string methodName = ev.TryGetProperty("methodName", out var m)
                        ? m.GetString() ?? ""
                        : "";
                    string identifier = !string.IsNullOrEmpty(groupName)
                        ? $"{groupName}.{methodName}"
                        : methodName;

                    if (seenTemplateIds.TryGetValue(id, out var existing))
                    {
                        throw new InvalidDataException(
                            $"Duplicate TemplateId Collision: 0x{id:X8} ({id})\n"
                                + $"  • Existing declaration: {existing.Identifier} in {existing.Assembly}\n"
                                + $"  • Colliding definition: {identifier} in {assemblyName}\n\n"
                                + $"How to resolve: Set an explicit override in your event attribute:\n"
                                + $"  [TelemetryEvent(..., OverrideId = 0x{id + 1:X8})]"
                        );
                    }

                    seenTemplateIds.Add(id, (identifier, assemblyName));

                    if (ev.TryGetProperty("parameters", out var paramsArray))
                    {
                        foreach (var p in paramsArray.EnumerateArray())
                        {
                            if (
                                p.TryGetProperty("bitOffset", out var offsetProp)
                                && p.TryGetProperty("bitWidth", out var widthProp)
                            )
                            {
                                int offset = offsetProp.GetInt32();
                                int width = widthProp.GetInt32();
                                if (offset + width > 64)
                                {
                                    string pName = p.TryGetProperty("name", out var n)
                                        ? n.GetString() ?? "unknown"
                                        : "unknown";
                                    throw new InvalidDataException(
                                        $"BitField overflow on event '{identifier}' (0x{id:X8}): parameter '{pName}' (offset: {offset}, width: {width}) exceeds 64-bit register capacity."
                                    );
                                }
                            }
                        }
                    }

                    eventList.Add(JsonNode.Parse(ev.GetRawText())!);
                }
            }

            if (root.TryGetProperty("metrics", out var mtArray))
            {
                foreach (var m in mtArray.EnumerateArray())
                {
                    uint mId = m.GetProperty("metricTypeId").GetUInt32();
                    string structName = m.TryGetProperty("structName", out var sn)
                        ? sn.GetString() ?? "unknown"
                        : "unknown";
                    string tableName = m.TryGetProperty("tableName", out var tn)
                        ? tn.GetString() ?? "unknown"
                        : "unknown";

                    if (seenMetricIds.TryGetValue(mId, out var existingMetric))
                    {
                        throw new InvalidDataException(
                            $"Duplicate MetricTypeId Collision: 0x{mId:X8} ({mId})\n"
                                + $"  • Existing declaration: {existingMetric.StructName} (`{existingMetric.TableName}`) in {existingMetric.Assembly}\n"
                                + $"  • Colliding definition: {structName} (`{tableName}`) in {assemblyName}\n\n"
                                + $"How to resolve: Set an explicit override in your metric attribute:\n"
                                + $"  [TelemetryMetric(\"{tableName}\", OverrideId = 0x{mId + 1:X8})]"
                        );
                    }

                    seenMetricIds.Add(mId, (structName, tableName, assemblyName));

                    if (m.TryGetProperty("payloadSize", out var psProp))
                    {
                        int payloadSize = psProp.GetInt32();
                        if (payloadSize > 64)
                        {
                            throw new InvalidDataException(
                                $"Metric '{structName}' (0x{mId:X8}) payload size ({payloadSize}B) exceeds the 64-byte Cache Line 1 data plane capacity."
                            );
                        }
                    }

                    metricList.Add(JsonNode.Parse(m.GetRawText())!);
                }
            }
        }

        if (!foundAny)
            return null;

        totalEvents = eventList.Count;
        totalMetrics = metricList.Count;

        var aggregatedEvents = new JsonArray(
            eventList.OrderBy(e => e!["templateId"]!.GetValue<uint>()).ToArray()
        );

        var aggregatedMetrics = new JsonArray(
            metricList.OrderBy(m => m!["metricTypeId"]!.GetValue<uint>()).ToArray()
        );

        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["version"] = "1.0.0",
            ["events"] = aggregatedEvents,
            ["metrics"] = aggregatedMetrics,
        };
    }

    private static JsonObject? ConsolidateDriverManifest(
        IEnumerable<Assembly> assemblies,
        out int totalDrivers,
        out int totalSlots,
        out int totalErrors
    )
    {
        totalDrivers = 0;
        totalSlots = 0;
        totalErrors = 0;

        var driverList = new List<JsonNode>();
        var seenDriverIds = new Dictionary<ushort, (string Name, string Assembly)>();
        var seenErrorCodes = new Dictionary<int, (string ScopedName, string Assembly)>();
        bool foundAny = false;

        foreach (var assembly in assemblies)
        {
            string assemblyName = assembly.GetName().Name ?? "UnknownAssembly";
            Type? egressType = assembly.GetType("Observability.Generated.EgressManifest");
            if (egressType == null)
                continue;

            FieldInfo? jsonField = egressType.GetField(
                "JsonSchema",
                BindingFlags.Public | BindingFlags.Static
            );
            if (
                jsonField?.GetRawConstantValue() is not string eJson
                || string.IsNullOrWhiteSpace(eJson)
            )
                continue;

            foundAny = true;
            using var doc = JsonDocument.Parse(eJson);
            var root = doc.RootElement;

            if (root.TryGetProperty("drivers", out var drvArray))
            {
                foreach (var d in drvArray.EnumerateArray())
                {
                    ushort dId = (ushort)d.GetProperty("driverTypeId").GetUInt32();
                    string dName = d.GetProperty("name").GetString() ?? $"Driver_{dId}";

                    if (seenDriverIds.TryGetValue(dId, out var existingDriver))
                    {
                        throw new InvalidDataException(
                            $"Duplicate DriverTypeId Collision: 0x{dId:X4} ({dId})\n"
                                + $"  • Existing declaration: {existingDriver.Name} in {existingDriver.Assembly}\n"
                                + $"  • Colliding definition: {dName} in {assemblyName}"
                        );
                    }

                    seenDriverIds.Add(dId, (dName, assemblyName));

                    if (d.TryGetProperty("errors", out var errArray))
                    {
                        foreach (var err in errArray.EnumerateArray())
                        {
                            int code = err.GetProperty("code").GetInt32();
                            string errName = err.GetProperty("name").GetString() ?? $"Error_{code}";
                            string scopedName = $"{dName}.{errName}";

                            if (seenErrorCodes.TryGetValue(code, out var existingErr))
                            {
                                throw new InvalidDataException(
                                    $"Duplicate Driver Error Code Collision: 0x{code:X4} ({code})\n"
                                        + $"  • Existing error: {existingErr.ScopedName} in {existingErr.Assembly}\n"
                                        + $"  • Colliding error: {scopedName} in {assemblyName}"
                                );
                            }

                            seenErrorCodes.Add(code, (scopedName, assemblyName));
                            totalErrors++;
                        }
                    }

                    var driverNode = JsonNode.Parse(d.GetRawText())!;
                    if (driverNode["slots"] is JsonArray slotsArray)
                    {
                        totalSlots += slotsArray.Count;
                        var sortedSlots = slotsArray
                            .OrderBy(s => s!["slotIndex"]!.GetValue<int>())
                            .Select(s => JsonNode.Parse(s!.ToJsonString()))
                            .ToArray();
                        driverNode["slots"] = new JsonArray(sortedSlots!);
                    }

                    if (driverNode["errors"] is JsonArray errorsArray)
                    {
                        var sortedErrors = errorsArray
                            .OrderBy(e => e!["code"]!.GetValue<int>())
                            .Select(e => JsonNode.Parse(e!.ToJsonString()))
                            .ToArray();
                        driverNode["errors"] = new JsonArray(sortedErrors!);
                    }

                    driverList.Add(driverNode);
                }
            }
        }

        if (!foundAny)
            return null;

        totalDrivers = driverList.Count;

        var aggregatedDrivers = new JsonArray(
            driverList.OrderBy(d => d!["driverTypeId"]!.GetValue<ushort>()).ToArray()
        );

        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["version"] = "1.0.0",
            ["drivers"] = aggregatedDrivers,
        };
    }

    private static string? ConsolidateClickHouseSql(IEnumerable<Assembly> assemblies)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- <auto-generated />");
        sb.AppendLine("-- ClickHouse Schema Definitions Migration Artifact");
        sb.AppendLine();

        bool foundAny = false;

        foreach (
            var assembly in assemblies.OrderBy(
                a => a.GetName().Name,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            Type? ddlType =
                assembly.GetType(
                    "Observability.Egress.ClickHouse.Generated.ClickHouseSchemaDefinitions"
                ) ?? assembly.GetType("Observability.Generated.ClickHouseSchemaDefinitions");

            if (ddlType == null)
                continue;

            var ddlFields = ddlType
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType.FullName == "System.String")
                .OrderByDescending(f =>
                    f.Name.Equals("BaseEventsTable", StringComparison.OrdinalIgnoreCase)
                )
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var field in ddlFields)
            {
                if (field.GetRawConstantValue() is string ddl && !string.IsNullOrWhiteSpace(ddl))
                {
                    foundAny = true;
                    string statement = ddl.Trim().TrimEnd(';');
                    sb.AppendLine(statement);
                    sb.AppendLine(";");
                    sb.AppendLine();
                }
            }
        }

        return foundAny ? sb.ToString().TrimEnd() + Environment.NewLine : null;
    }

    private static string FormatJson(JsonNode node, bool minify)
    {
        var options = new JsonSerializerOptions { WriteIndented = !minify };
        return node.ToJsonString(options);
    }

    private static bool HasFileChanged(string path, string newHash)
    {
        if (!File.Exists(path))
            return true;
        string existingContent = File.ReadAllText(path, Utf8NoBom);
        return !string.Equals(
            ComputeSha256(existingContent),
            newHash,
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static void WriteFileAtomically(string destinationPath, string content)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempFilePath = Path.Combine(
            directory ?? ".",
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp"
        );
        try
        {
            File.WriteAllText(tempFilePath, content, Utf8NoBom);
            File.Move(tempFilePath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempFilePath))
            {
                try
                {
                    File.Delete(tempFilePath);
                }
                catch { }
            }
        }
    }

    private static string ComputeSha256(string input)
    {
        byte[] bytes = SHA256.HashData(Utf8NoBom.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    #endregion
}
