using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Core.Egress;
using Observability.Core.Metrics;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Nodes;

public sealed unsafe class NodesShowCommand : DataPlaneCommand<NodesShowSettings>
{
    protected override int Execute(
        CommandContext context,
        NodesShowSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        Span<NodeTransition> transitions = stackalloc NodeTransition[obsContext.Session.MaxNodes];
        obsContext.Session.PollTopology(transitions);

        // Safe unboxing to resolve CS8629
        ushort targetNodeId = settings.NodeId ?? (obsContext.Config.DefaultNodeId ?? 0);

        if (!obsContext.Session.TryInspectNode(targetNodeId, out NodeInspectionReport report))
        {
            if (settings.Json)
            {
                AnsiConsole.Console.WriteLine(
                    JsonSerializer.Serialize(
                        new
                        {
                            error = $"Node {targetNodeId} not found or unmapped in shared memory.",
                        }
                    )
                );
            }
            else
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] Node [bold white]N{targetNodeId:D2}[/] is not registered or currently unmapped."
                );
            }
            return 2;
        }

        var discoveredSenders = DiscoverSenders(obsContext, targetNodeId, settings.HighwayId);

        bool hasDaemon = obsContext.Session.TrySampleDaemonMetrics(
            targetNodeId,
            out EgressDaemonMetrics daemonMetrics
        );

        if (settings.Json)
        {
            var jsonPayload = new
            {
                superblock = new
                {
                    nodeId = report.NodeId,
                    isActive = report.IsActive,
                    magic = $"0x{report.Magic:X8}",
                    abiVersion = report.AbiVersion,
                    totalByteLength = (ulong)report.TotalByteLength,
                    activeRings = report.ActiveRings,
                    heartbeatTicks = report.HeartbeatTicks,
                    partitions = report.Partitions.Select(p => new
                    {
                        tag = p.Tag,
                        offset = (ulong)p.Offset,
                        length = (ulong)p.Length,
                        alignment = p.Alignment,
                        capacity = (ulong)p.Capacity,
                    }),
                },
                egressAggregator = hasDaemon
                    ? new
                    {
                        nodeId = daemonMetrics.NodeId,
                        currentEpoch = daemonMetrics.CurrentEpoch,
                        activeRingCount = daemonMetrics.ActiveRingCount,
                        maxRingFillBps = daemonMetrics.MaxRingFillBps,
                        totalBatchesDrained = daemonMetrics.TotalBatchesDrained,
                        totalBytesDrained = daemonMetrics.TotalBytesDrained,
                        totalIdleSweeps = daemonMetrics.TotalIdleSweeps,
                        lastSweepDurationTicks = daemonMetrics.LastSweepDurationTicks,
                        lastFlushDurationTicks = daemonMetrics.LastFlushDurationTicks,
                        totalFlushes = daemonMetrics.TotalFlushes,
                        driverErrorsTotal = daemonMetrics.DriverErrorsTotal,
                    }
                    : null,
                senders = discoveredSenders,
            };

            AnsiConsole.WriteLine(
                JsonSerializer.Serialize(
                    jsonPayload,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return 0;
        }

        // Minimal CLI Layout
        if (!settings.SendersOnly)
        {
            RenderEgressOverview(report, hasDaemon ? daemonMetrics : null);
            RenderPartitionsList(report);
        }

        if (!settings.EgressOnly)
        {
            RenderSendersList(discoveredSenders, settings.HighwayId, obsContext);
        }

        if (settings.Raw)
        {
            RenderRawMemory(report);
        }

        return 0;
    }

    private static void RenderEgressOverview(
        in NodeInspectionReport report,
        EgressDaemonMetrics? daemon
    )
    {
        bool isMagicValid = report.Magic == MemDefaults.DefaultExpectedMagic;
        string magicStr = isMagicValid
            ? $"[green]0x{report.Magic:X8}[/] [dim]('EGRS')[/]"
            : $"[bold red]0x{report.Magic:X8} (INVALID)[/]";

        bool isAbiValid = report.AbiVersion == MemDefaults.DefaultExpectedAbiVersion;
        string abiStr = isAbiValid
            ? $"[green]v{report.AbiVersion}[/]"
            : $"[bold red]v{report.AbiVersion} (MISMATCH)[/]";

        string livenessStr = report.IsActive
            ? "[bold green]● Active[/]"
            : "[bold red]✖ Inactive / Stale[/]";

        ulong totalBytes = report.TotalByteLength;
        double mbSize = (double)totalBytes / (1024 * 1024);
        string heartbeatStr = FormatHeartbeatDelta(report.HeartbeatTicks);

        AnsiConsole.MarkupLine(
            $"[bold aqua]Node E{report.NodeId:D2}[/] [dim]— Egress Aggregator & Superblock[/]"
        );
        AnsiConsole.MarkupLine(
            $"  [dim]Topology:[/]     {livenessStr}  [dim](Heartbeat: {heartbeatStr})[/]"
        );
        AnsiConsole.MarkupLine($"  [dim]Contract:[/]     {magicStr}  •  ABI: {abiStr}");
        AnsiConsole.MarkupLine(
            $"  [dim]Footprint:[/]    [white]{totalBytes:N0} B[/] [dim]({mbSize:F2} MB)[/] across [white]{report.Partitions.Length}[/] partition(s)"
        );

        if (daemon.HasValue)
        {
            var d = daemon.Value;
            double sweepUs = (d.LastSweepDurationTicks * 1_000_000.0) / Stopwatch.Frequency;
            double flushMs = (d.LastFlushDurationTicks * 1000.0) / Stopwatch.Frequency;
            double fillPercent = d.MaxRingFillBps / 100.0;

            string fillMarkup =
                fillPercent >= 80.0 ? $"[bold red]{fillPercent:F1}%[/]"
                : fillPercent >= 50.0 ? $"[yellow]{fillPercent:F1}%[/]"
                : $"[green]{fillPercent:F1}%[/]";

            string errMarkup =
                d.DriverErrorsTotal > 0
                    ? $"[bold red]{d.DriverErrorsTotal:N0} errs[/]"
                    : "[dim]0 errs[/]";

            AnsiConsole.MarkupLine(
                $"  [dim]Daemon:[/]       Sweep: [cyan]{sweepUs:F0}µs[/]  •  Flush: [cyan]{flushMs:F2}ms[/]  •  Epoch: [bold white]{d.CurrentEpoch}[/]"
            );
            AnsiConsole.MarkupLine(
                $"  [dim]Pipeline:[/]     Lanes: [white]{d.ActiveRingCount}[/] ring(s)  •  Fill: {fillMarkup}  •  Drained: [white]{d.TotalBatchesDrained:N0}[/]  •  {errMarkup}"
            );
        }
        else
        {
            AnsiConsole.MarkupLine(
                "  [dim]Daemon:[/]       [dim red]DAEM metrics inactive or not sampled[/]"
            );
        }

        AnsiConsole.WriteLine();
    }

    private static void RenderPartitionsList(in NodeInspectionReport report)
    {
        AnsiConsole.MarkupLine("[bold white]Partitions[/]");

        foreach (var p in report.Partitions)
        {
            string desc = ResolvePartitionDescription(p.Tag);
            string offsetHex = $"0x{(ulong)p.Offset:X8}";
            string sizeStr = FormatBytes(p.Length);
            ulong capacity = p.Capacity;

            AnsiConsole.MarkupLine(
                $"  [bold cyan]{p.Tag, -4}[/]  [dim]{offsetHex}[/]  {sizeStr, 10}  [dim]align:{p.Alignment, -2}B[/]  [silver]{capacity, 6:N0} slots[/]  [dim]—[/] [dim]{desc}[/]"
            );
        }

        AnsiConsole.WriteLine();
    }

    private static void RenderSendersList(
        List<DiscoveredSender> senders,
        byte? filterHighwayId,
        ObservabilityContext obsContext
    )
    {
        string header = filterHighwayId.HasValue
            ? $"Workload Senders (Highway H{filterHighwayId.Value:D2})"
            : "Workload Senders";

        AnsiConsole.MarkupLine($"[bold white]{header}[/]");

        if (senders.Count == 0)
        {
            AnsiConsole.MarkupLine("  [dim]No active senders discovered in METR slab.[/]");
            return;
        }

        long now = Stopwatch.GetTimestamp();

        foreach (var s in senders.OrderBy(x => x.SenderNodeId).ThenBy(x => x.HighwayId))
        {
            double elapsedSec = (double)(now - s.LastSeenLocalTicks) / Stopwatch.Frequency;
            string ageStr =
                elapsedSec < 1.0 ? $"{elapsedSec * 1000:F0}ms ago" : $"{elapsedSec:F1}s ago";

            var metricNames = s.MetricTypeIds.Select(id =>
            {
                if (
                    obsContext.Schema != null
                    && obsContext.Schema.TryGetMetric(id, out var def)
                    && def != null
                )
                {
                    return def.StructName ?? $"0x{id:X8}";
                }
                return $"0x{id:X8}";
            });

            string metricsJoined = string.Join("[dim], [/]", metricNames);

            AnsiConsole.MarkupLine(
                $"  [bold cyan]N{s.SenderNodeId:D2}[/]:[bold yellow]H{s.HighwayId:D2}[/]  [bold green]● ACTIVE[/]  [dim]last seen:[/] {ageStr}  [dim](ts: {s.LatestTimestampNs:N0})[/]"
            );
            AnsiConsole.MarkupLine($"             [dim]metrics:[/] [silver]{metricsJoined}[/]");
        }

        AnsiConsole.WriteLine();
    }

    private static void RenderRawMemory(in NodeInspectionReport report)
    {
        AnsiConsole.MarkupLine("[bold white]Raw Superblock Footprint[/]");
        AnsiConsole.MarkupLine($"  [dim]0x00:[/] Magic:          0x{report.Magic:X8}");
        AnsiConsole.MarkupLine($"  [dim]0x04:[/] ABI Version:    0x{report.AbiVersion:X8}");
        AnsiConsole.MarkupLine(
            $"  [dim]0x08:[/] Total Bytes:    0x{(ulong)report.TotalByteLength:X16}"
        );
        AnsiConsole.MarkupLine($"  [dim]0x10:[/] Heartbeat Ticks:0x{report.HeartbeatTicks:X16}");
        AnsiConsole.MarkupLine($"  [dim]0x18:[/] Active Rings:   0x{report.ActiveRings:X8}");
        AnsiConsole.WriteLine();
    }

    private static List<DiscoveredSender> DiscoverSenders(
        ObservabilityContext obsContext,
        ushort egressNodeId,
        byte? filterHighwayId
    )
    {
        var senders = new Dictionary<(ushort SenderId, byte HighwayId), DiscoveredSender>();
        Span<uint> activeTypeIds = stackalloc uint[256]; // 32-bit type IDs
        int activeCount = obsContext.Session.GetActiveMetricTypeIds(egressNodeId, activeTypeIds);
        long now = Stopwatch.GetTimestamp();

        for (int i = 0; i < activeCount; i++)
        {
            uint typeId = activeTypeIds[i]; // Retain full 32-bit hash
            if (
                obsContext.Session.TryGetMetric(egressNodeId, typeId, out MetricSnapshotFrame frame)
                && frame.MetricTypeId != 0
                && frame.TimestampNs > 0
            )
            {
                ushort senderNodeId = frame.NodeId;
                byte highwayId = frame.HighwayId;

                if (filterHighwayId.HasValue && highwayId != filterHighwayId.Value)
                    continue;

                var key = (senderNodeId, highwayId);
                if (!senders.TryGetValue(key, out var sender))
                {
                    sender = new DiscoveredSender
                    {
                        SenderNodeId = senderNodeId,
                        HighwayId = highwayId,
                        LatestTimestampNs = frame.TimestampNs,
                        LastSeenLocalTicks = now,
                        MetricTypeIds = new List<uint>(),
                    };
                    senders[key] = sender;
                }

                sender.MetricTypeIds.Add(typeId);
                if (frame.TimestampNs > sender.LatestTimestampNs)
                {
                    sender.LatestTimestampNs = frame.TimestampNs;
                }
            }
        }

        return senders.Values.ToList();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatHeartbeatDelta(long heartbeatTicks)
    {
        if (heartbeatTicks <= 0)
            return "Never";

        long elapsedTicks = Stopwatch.GetTimestamp() - heartbeatTicks;
        if (elapsedTicks < 0)
            return "Just now";

        double elapsedSec = (double)elapsedTicks / Stopwatch.Frequency;
        return elapsedSec switch
        {
            < 1.0 => $"{elapsedSec * 1000.0:F1}ms ago",
            < 5.0 => $"{elapsedSec:F2}s ago",
            _ => $"{elapsedSec:F1}s ago",
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatBytes(ulong bytes)
    {
        return bytes switch
        {
            >= 1024 * 1024 => $"{(double)bytes / (1024 * 1024):F2} MB",
            >= 1024 => $"{(double)bytes / 1024:F1} KB",
            _ => $"{bytes} B",
        };
    }

    private static string ResolvePartitionDescription(string tag) =>
        tag switch
        {
            Segments.DaemonMetricsSegment => "Sweeper Metrics",
            Segments.DaemonEventSegment => "Diagnostic Events",
            Segments.MetricSlabSegment => "Seqlock Metric Slab",
            Segments.EventWindowSegment => "High-Frequency Event Ring",
            _ => "Shared Memory Region",
        };

    private sealed class DiscoveredSender
    {
        public ushort SenderNodeId { get; init; }
        public byte HighwayId { get; init; }
        public long LatestTimestampNs { get; set; }
        public long LastSeenLocalTicks { get; set; }
        public List<uint> MetricTypeIds { get; init; } = new();
    }
}
