using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Configuration;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Doctor;

public sealed class DoctorCommand : Command<DoctorSettings>
{
    private sealed record CheckResult(
        string Category,
        string Name,
        StatusLevel Status,
        string Message,
        string? Remediation = null
    );

    private enum StatusLevel
    {
        Pass,
        Warn,
        Fail,
    }

    protected override int Execute(
        CommandContext context,
        DoctorSettings settings,
        CancellationToken cancellationToken
    )
    {
        var results = new List<CheckResult>();

        // 1. Run Pre-flight Checks
        CheckSystemEnvironment(results);
        var config = CheckConfiguration(results, settings);
        var schema = CheckTelemetrySchema(results, config);
        CheckSharedMemoryNodes(results, config, schema);

        // 2. Machine-Readable JSON Export
        if (settings.Json)
        {
            var jsonPayload = new
            {
                timestampUtc = DateTime.UtcNow,
                passed = results.All(r => r.Status != StatusLevel.Fail),
                summary = new
                {
                    passCount = results.Count(r => r.Status == StatusLevel.Pass),
                    warnCount = results.Count(r => r.Status == StatusLevel.Warn),
                    failCount = results.Count(r => r.Status == StatusLevel.Fail),
                },
                checks = results.Select(r => new
                {
                    category = r.Category,
                    name = r.Name,
                    status = r.Status.ToString().ToUpperInvariant(),
                    message = r.Message,
                    remediation = r.Remediation,
                }),
            };

            Console.WriteLine(
                JsonSerializer.Serialize(
                    jsonPayload,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return results.Any(r => r.Status == StatusLevel.Fail) ? 1 : 0;
        }

        // 3. Render Spectre Tree UI
        var tree = new Tree("[bold aqua]Observability Pre-Flight Diagnostics (obs doctor)[/]");

        var categories = results.GroupBy(r => r.Category);
        foreach (var group in categories)
        {
            var catNode = tree.AddNode($"[bold white]{group.Key}[/]");
            foreach (var check in group)
            {
                if (!settings.Verbose && check.Status == StatusLevel.Pass)
                {
                    // In non-verbose mode, show concise passes
                    catNode.AddNode($"[green]✓[/] {check.Name}");
                    continue;
                }

                string icon = check.Status switch
                {
                    StatusLevel.Pass => "[green]✓ PASS[/]",
                    StatusLevel.Warn => "[yellow]! WARN[/]",
                    StatusLevel.Fail => "[red]✗ FAIL[/]",
                    _ => "[dim]?[/]",
                };

                var itemNode = catNode.AddNode($"{icon} [bold]{check.Name}[/]: {check.Message}");
                if (!string.IsNullOrEmpty(check.Remediation) && check.Status != StatusLevel.Pass)
                {
                    itemNode.AddNode($"[dim silver]Action:[/] [cyan]{check.Remediation}[/]");
                }
            }
        }

        AnsiConsole.Write(tree);
        AnsiConsole.WriteLine();

        int passCount = results.Count(r => r.Status == StatusLevel.Pass);
        int warnCount = results.Count(r => r.Status == StatusLevel.Warn);
        int failCount = results.Count(r => r.Status == StatusLevel.Fail);

        if (failCount > 0)
        {
            AnsiConsole.MarkupLine(
                $"[bold red]Result:[/] [red]{failCount} check(s) failed[/], {warnCount} warning(s), {passCount} passed."
            );
            return 1;
        }

        if (warnCount > 0)
        {
            AnsiConsole.MarkupLine(
                $"[bold yellow]Result:[/] Pre-flight passed with [yellow]{warnCount} warning(s)[/], {passCount} passed."
            );
            return 0;
        }

        AnsiConsole.MarkupLine(
            $"[bold green]Result:[/] All {passCount} pre-flight diagnostic checks passed successfully."
        );
        return 0;
    }

    private static void CheckSystemEnvironment(List<CheckResult> results)
    {
        const string cat = "System & IPC Runtime";

        if (OperatingSystem.IsLinux())
        {
            const string shmPath = "/dev/shm";
            if (!Directory.Exists(shmPath))
            {
                results.Add(
                    new CheckResult(
                        cat,
                        "/dev/shm Mount",
                        StatusLevel.Fail,
                        "POSIX shared memory directory /dev/shm was not found.",
                        "Ensure tmpfs is mounted at /dev/shm ('sudo mount -t tmpfs tmpfs /dev/shm')."
                    )
                );
                return;
            }

            // Test Read/Write permissions
            string probeFile = Path.Combine(
                shmPath,
                $".obs_doctor_probe_{Process.GetCurrentProcess().Id}"
            );
            try
            {
                File.WriteAllBytes(probeFile, [0xDE, 0xAD, 0xBE, 0xEF]);
                File.Delete(probeFile);
                results.Add(
                    new CheckResult(
                        cat,
                        "POSIX SHM Permissions",
                        StatusLevel.Pass,
                        "Read/write access to /dev/shm verified successfully."
                    )
                );
            }
            catch (Exception ex)
            {
                results.Add(
                    new CheckResult(
                        cat,
                        "POSIX SHM Permissions",
                        StatusLevel.Fail,
                        $"Failed to write probe file to /dev/shm: {ex.Message}",
                        "Check permissions on /dev/shm. Current user must have read/write permissions."
                    )
                );
            }

            // Check Available Capacity
            try
            {
                var drive = new DriveInfo(shmPath);
                double totalMb = drive.TotalSize / (1024.0 * 1024.0);
                double freeMb = drive.AvailableFreeSpace / (1024.0 * 1024.0);
                double freePercent = (drive.AvailableFreeSpace / (double)drive.TotalSize) * 100.0;

                if (freePercent < 10.0 || freeMb < 128.0)
                {
                    results.Add(
                        new CheckResult(
                            cat,
                            "SHM Capacity",
                            StatusLevel.Warn,
                            $"/dev/shm is running low on space ({freeMb:F0} MB free of {totalMb:F0} MB, {freePercent:F1}% remaining).",
                            "Clean up orphaned shared memory files in /dev/shm or remount tmpfs with larger size."
                        )
                    );
                }
                else
                {
                    results.Add(
                        new CheckResult(
                            cat,
                            "SHM Capacity",
                            StatusLevel.Pass,
                            $"{freeMb:F0} MB free of {totalMb:F0} MB ({freePercent:F1}% available)."
                        )
                    );
                }
            }
            catch
            {
                // DriveInfo might fail on some containerized runtimes
            }
        }
        else
        {
            results.Add(
                new CheckResult(
                    cat,
                    "OS Compatibility",
                    StatusLevel.Pass,
                    $"Running on {Environment.OSVersion.Platform}. Windows Named Shared Memory will be used."
                )
            );
        }
    }

    private static ObsConfig CheckConfiguration(List<CheckResult> results, DoctorSettings settings)
    {
        const string cat = "Project Configuration";
        var config = ProjectConfigResolver.Resolve(settings.ConfigPath, settings.SchemaPath);

        if (config.ConfigFilePath != null)
        {
            results.Add(
                new CheckResult(
                    cat,
                    "obs.config.json",
                    StatusLevel.Pass,
                    $"Discovered configuration at '{config.ConfigFilePath}'. Scope: '{config.AppScope}', Prefix: '{config.SegmentPrefix}'."
                )
            );
        }
        else
        {
            results.Add(
                new CheckResult(
                    cat,
                    "obs.config.json",
                    StatusLevel.Warn,
                    "No obs.config.json discovered in directory tree. Using fallback defaults.",
                    "Run 'obs-cli init' in your project root to persist workspace settings."
                )
            );
        }

        return config;
    }

    private static SchemaRepository? CheckTelemetrySchema(
        List<CheckResult> results,
        ObsConfig config
    )
    {
        const string cat = "Telemetry Schema Manifest";

        if (
            string.IsNullOrEmpty(config.ResolvedSchemaPath)
            || !File.Exists(config.ResolvedSchemaPath)
        )
        {
            results.Add(
                new CheckResult(
                    cat,
                    "Schema Manifest",
                    StatusLevel.Warn,
                    "No telemetry-schema.json resolved. CLI will fall back to raw register hex dumps.",
                    "Pass --schema <path> or run 'obs-cli init --schema <path>' to register the schema manifest."
                )
            );
            return null;
        }

        SchemaRepository schema;
        try
        {
            schema = SchemaRepository.Load(config.ResolvedSchemaPath);
            results.Add(
                new CheckResult(
                    cat,
                    "Schema Syntax & Load",
                    StatusLevel.Pass,
                    $"Loaded '{Path.GetFileName(config.ResolvedSchemaPath)}' ({schema.EventsCount} events, {schema.MetricsCount} metrics)."
                )
            );
        }
        catch (Exception ex)
        {
            results.Add(
                new CheckResult(
                    cat,
                    "Schema Syntax & Load",
                    StatusLevel.Fail,
                    $"Failed to parse schema JSON: {ex.Message}",
                    "Validate the JSON formatting in telemetry-schema.json."
                )
            );
            return null;
        }

        // Validate Metric Payload Field Offsets
        bool hasOffsetViolations = false;
        foreach (var metric in schema.GetAllMetrics())
        {
            foreach (var field in metric.Fields)
            {
                if (field.ByteOffset + field.ByteSize > metric.PayloadSize)
                {
                    hasOffsetViolations = true;
                    results.Add(
                        new CheckResult(
                            cat,
                            $"Metric Layout: {metric.StructName}",
                            StatusLevel.Fail,
                            $"Field '{field.Name}' at offset {field.ByteOffset} with size {field.ByteSize} exceeds declared payload size of {metric.PayloadSize} bytes.",
                            "Correct the byteOffset or byteSize in the schema definition."
                        )
                    );
                }
            }
        }

        if (!hasOffsetViolations && schema.MetricsCount > 0)
        {
            results.Add(
                new CheckResult(
                    cat,
                    "Metric Layout Bounds",
                    StatusLevel.Pass,
                    "All metric field offsets are strictly contained within their 64-byte payload bounds."
                )
            );
        }

        return schema;
    }

    private static void CheckSharedMemoryNodes(
        List<CheckResult> results,
        ObsConfig config,
        SchemaRepository? schema
    )
    {
        const string cat = "Cluster Nodes & Shared Memory";

        var discoveryOptions = ClusterDiscoveryOptions.Default with
        {
            SegmentPrefix = config.SegmentPrefix,
        };

        using var session = new ClusterReaderSession(in discoveryOptions);

        Span<ushort> activeNodes = stackalloc ushort[session.MaxNodes];
        int nodeCount = session.GetActiveNodeIds(activeNodes);

        if (nodeCount == 0)
        {
            results.Add(
                new CheckResult(
                    cat,
                    "Discovered Nodes",
                    StatusLevel.Warn,
                    $"No active cluster nodes discovered matching prefix '{config.SegmentPrefix}'.",
                    "Ensure engine daemon or producer node is actively running and mapping shared memory."
                )
            );
            return;
        }

        results.Add(
            new CheckResult(
                cat,
                "Discovered Nodes",
                StatusLevel.Pass,
                $"Found {nodeCount} active node(s) mapped under prefix '{config.SegmentPrefix}'."
            )
        );

        for (int i = 0; i < nodeCount; i++)
        {
            ushort nodeId = activeNodes[i];
            string nodeCat = $"Node {nodeId:D4} Memory Layout";

            if (!session.TryInspectNode(nodeId, out var report))
            {
                results.Add(
                    new CheckResult(
                        nodeCat,
                        "Node Inspection",
                        StatusLevel.Fail,
                        $"Failed to read superblock metadata for Node {nodeId:D4}.",
                        "The shared memory segment may be corrupted or unmapped mid-read."
                    )
                );
                continue;
            }

            // 1. Superblock Magic & ABI
            if (report.Magic == 0)
            {
                results.Add(
                    new CheckResult(
                        nodeCat,
                        "Superblock Magic",
                        StatusLevel.Fail,
                        $"Invalid superblock magic (0x{report.Magic:X8}). Expected valid FourCC magic.",
                        "Verify segment was initialized by an authentic systems engine producer."
                    )
                );
            }
            else
            {
                results.Add(
                    new CheckResult(
                        nodeCat,
                        "Superblock Magic",
                        StatusLevel.Pass,
                        $"Magic: 0x{report.Magic:X8} | ABI Version: v{report.AbiVersion}."
                    )
                );
            }

            // 2. Heartbeat Freshness
            if (report.HeartbeatTicks > 0)
            {
                long deltaTicks = Stopwatch.GetTimestamp() - report.HeartbeatTicks;
                double deltaMs = (deltaTicks * 1000.0) / Stopwatch.Frequency;

                if (deltaMs > 5000.0)
                {
                    results.Add(
                        new CheckResult(
                            nodeCat,
                            "Heartbeat Freshness",
                            StatusLevel.Warn,
                            $"Heartbeat is stale ({deltaMs / 1000.0:F1}s since last update). Node may be hung or crashing.",
                            "Check engine node process status and thread responsiveness."
                        )
                    );
                }
                else
                {
                    results.Add(
                        new CheckResult(
                            nodeCat,
                            "Heartbeat Freshness",
                            StatusLevel.Pass,
                            $"Heartbeat active ({deltaMs:F0}ms ago)."
                        )
                    );
                }
            }

            // 3. Cache Line (64-byte) Alignment & Partition Invariants
            bool allPartitionsAligned = true;
            foreach (var part in report.Partitions)
            {
                if (part.Offset % 64 != 0)
                {
                    allPartitionsAligned = false;
                    results.Add(
                        new CheckResult(
                            nodeCat,
                            $"Alignment ({part.Tag})",
                            StatusLevel.Fail,
                            $"Partition {part.Tag} offset (0x{part.Offset:X}) is not 64-byte cache line aligned (remainder: {part.Offset % 64}).",
                            "Align all partition memory offsets to 64-byte multiples in the producer layout descriptor."
                        )
                    );
                }
            }

            if (allPartitionsAligned)
            {
                results.Add(
                    new CheckResult(
                        nodeCat,
                        "Cache Line Alignment",
                        StatusLevel.Pass,
                        "All FourCC partitions (DAEM, DEVT, METR, EVNT) are strictly 64-byte cache line aligned."
                    )
                );
            }
        }
    }
}
