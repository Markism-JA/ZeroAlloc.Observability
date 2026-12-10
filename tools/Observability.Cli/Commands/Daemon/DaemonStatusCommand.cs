using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Core.Egress;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Daemon;

public sealed class DaemonStatusSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    public ushort? NodeId { get; init; }

    [CommandOption("-w|--watch")]
    public bool Watch { get; init; }

    [CommandOption("--interval <ms>")]
    public int IntervalMs { get; init; } = 500;

    [CommandOption("-j|--json")]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}

public sealed class DaemonStatusCommand : DataPlaneCommand<DaemonStatusSettings>
{
    protected override int Execute(
        CommandContext context,
        DaemonStatusSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        Span<ushort> scratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int nodeCount = obsContext.Session.GetActiveNodeIds(scratch);

        if (nodeCount == 0)
        {
            if (settings.Json)
                Console.WriteLine("[]");
            else
                AnsiConsole.MarkupLine(
                    "[yellow]No active observability nodes discovered in shared memory.[/]"
                );
            return 1;
        }

        ushort[] activeNodes = scratch[..nodeCount].ToArray();

        if (settings.Watch && !Console.IsOutputRedirected && !settings.Json)
        {
            return AnsiConsole
                .Live(new Text("Sampling egress daemons..."))
                .Start(liveContext =>
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var table = BuildDaemonTable(obsContext, activeNodes, settings.NodeId);
                        liveContext.UpdateTarget(table);
                        Thread.Sleep(settings.IntervalMs);
                    }
                    return 0;
                });
        }

        if (settings.Json)
        {
            var records = CollectDaemonMetrics(obsContext, activeNodes, settings.NodeId);
            Console.WriteLine(
                JsonSerializer.Serialize(
                    records,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return 0;
        }

        var staticTable = BuildDaemonTable(obsContext, activeNodes, settings.NodeId);
        AnsiConsole.Write(staticTable);
        return 0;
    }

    private static Table BuildDaemonTable(
        ObservabilityContext obsContext,
        ReadOnlySpan<ushort> nodes,
        ushort? filterNodeId
    )
    {
        var table = new Table().Border(TableBorder.Rounded);
        table.Title("[bold aqua]Egress Daemon Pipeline State (DAEM)[/]");

        table.AddColumn(new TableColumn("[bold]NODE[/]").Centered());
        table.AddColumn(new TableColumn("[bold]EPOCH[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]RINGS[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]FILL[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]SWEEP DUR[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]FLUSH (CURR/PEAK)[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DRAINED (BATCHES/BYTES)[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]ERRORS[/]").RightAligned());

        bool foundAny = false;

        foreach (ushort nodeId in nodes)
        {
            if (filterNodeId.HasValue && nodeId != filterNodeId.Value)
                continue;

            if (obsContext.Session.TrySampleDaemonMetrics(nodeId, out EgressDaemonMetrics m))
            {
                foundAny = true;

                // Cache Line 0: Sweep Duration
                double sweepDurationUs =
                    (m.LastSweepDurationTicks * 1_000_000.0) / Stopwatch.Frequency;
                string sweepDurationStr =
                    sweepDurationUs < 1000
                        ? $"{sweepDurationUs:F0}µs"
                        : $"{sweepDurationUs / 1000.0:F2}ms";

                // Cache Line 0: Ring Fill (0..10000 bps -> 0.00%..100.00%)
                double fillPercent = m.MaxRingFillBps / 100.0;
                string fillMarkup = fillPercent switch
                {
                    >= 90.0 => $"[bold red]{fillPercent:F1}%[/]",
                    >= 70.0 => $"[yellow]{fillPercent:F1}%[/]",
                    _ => $"[green]{fillPercent:F1}%[/]",
                };

                // Cache Line 1: Flush Latencies (Current / Peak)
                double flushMs = (m.LastFlushDurationTicks * 1000.0) / Stopwatch.Frequency;
                double peakFlushMs = (m.PeakFlushDurationTicks * 1000.0) / Stopwatch.Frequency;
                string flushStr = $"{flushMs:F1}ms / [dim]{peakFlushMs:F1}ms[/]";

                // Cache Line 1: Driver Errors
                string errorsMarkup =
                    m.DriverErrorsTotal > 0
                        ? $"[bold red]{m.DriverErrorsTotal:N0}[/]"
                        : "[dim]0[/]";

                string drainedStr =
                    $"{m.TotalBatchesDrained:N0} [dim]({FormatBytes(m.TotalBytesDrained)})[/]";

                table.AddRow(
                    $"{nodeId:D4}",
                    $"[cyan]{m.CurrentEpoch:N0}[/]",
                    m.ActiveRingCount.ToString(),
                    fillMarkup,
                    sweepDurationStr,
                    flushStr,
                    drainedStr,
                    errorsMarkup
                );
            }
        }

        if (!foundAny)
        {
            table.Caption("[yellow]No active daemon metrics recorded for target nodes.[/]");
        }

        return table;
    }

    private static List<object> CollectDaemonMetrics(
        ObservabilityContext obsContext,
        ReadOnlySpan<ushort> nodes,
        ushort? filterNodeId
    )
    {
        var list = new List<object>();

        foreach (ushort nodeId in nodes)
        {
            if (filterNodeId.HasValue && nodeId != filterNodeId.Value)
                continue;

            if (obsContext.Session.TrySampleDaemonMetrics(nodeId, out EgressDaemonMetrics m))
            {
                list.Add(
                    new
                    {
                        nodeId = nodeId,
                        version = m.Version,
                        flags = m.Flags,
                        currentEpoch = m.CurrentEpoch,
                        activeRingCount = m.ActiveRingCount,
                        maxRingFillPercent = m.MaxRingFillBps / 100.0,
                        lastSweepDurationUs = (m.LastSweepDurationTicks * 1_000_000.0)
                            / Stopwatch.Frequency,
                        lastFlushDurationMs = (m.LastFlushDurationTicks * 1000.0)
                            / Stopwatch.Frequency,
                        peakFlushDurationMs = (m.PeakFlushDurationTicks * 1000.0)
                            / Stopwatch.Frequency,
                        totalBatchesDrained = m.TotalBatchesDrained,
                        totalBytesDrained = m.TotalBytesDrained,
                        totalIdleSweeps = m.TotalIdleSweeps,
                        totalFlushes = m.TotalFlushes,
                        driverErrorsTotal = m.DriverErrorsTotal,
                    }
                );
            }
        }

        return list;
    }

    private static string FormatBytes(ulong bytes)
    {
        return bytes switch
        {
            >= 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB",
            >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} MB",
            >= 1024 => $"{bytes / 1024.0:F0} KB",
            _ => $"{bytes} B",
        };
    }
}
