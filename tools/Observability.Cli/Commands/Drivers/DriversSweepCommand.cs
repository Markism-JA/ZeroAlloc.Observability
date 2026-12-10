using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Reader.Client;
using Observability.Reader.Filtering;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Drivers;

public sealed class DriversSweepCommand : DataPlaneCommand<DriversSweepSettings>
{
    private const int SweepCapacity = 256;

    protected override int Execute(
        CommandContext context,
        DriversSweepSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var filter = DriverMetricFilterDescriptor.CreateDefault();
        if (settings.NodeId.HasValue)
        {
            filter.TargetNodeId = settings.NodeId.Value;
        }

        var batch = new DriverMetricRecord[SweepCapacity];

        if (settings.Watch && !Console.IsOutputRedirected && !settings.Json)
        {
            return AnsiConsole
                .Live(new Text("Sampling egress driver metrics..."))
                .AutoClear(false)
                .Start(liveContext =>
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        int count = PerformSweep(obsContext, batch.AsSpan(), in filter, settings.MutatedOnly);
                        var table = BuildSweepTable(obsContext, batch.AsSpan(0, count), settings.MutatedOnly);
                        liveContext.UpdateTarget(table);
                        Thread.Sleep(settings.IntervalMs);
                    }
                    return 0;
                });
        }

        do
        {
            int count = PerformSweep(obsContext, batch.AsSpan(), in filter, settings.MutatedOnly);
            if (count > 0)
            {
                if (settings.Json)
                {
                    RenderJson(obsContext, batch.AsSpan(0, count));
                }
                else
                {
                    var table = BuildSweepTable(obsContext, batch.AsSpan(0, count), settings.MutatedOnly);
                    AnsiConsole.Write(table);
                }
            }
            else if (!settings.Watch && !settings.Json)
            {
                AnsiConsole.MarkupLine("[dim]No matching active driver metric records captured during sweep pass.[/]");
                return 0;
            }

            if (!settings.Watch) break;
            Thread.Sleep(settings.IntervalMs);
        } while (!cancellationToken.IsCancellationRequested);

        return 0;
    }

    private static int PerformSweep(
        ObservabilityContext obsContext,
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter,
        bool mutatedOnly
    )
    {
        return mutatedOnly
            ? obsContext.Session.SweepMutatedClusterDriverMetrics(destination, in filter)
            : obsContext.Session.SweepClusterDriverMetrics(destination, in filter);
    }

    private static Table BuildSweepTable(ObservabilityContext obsContext, ReadOnlySpan<DriverMetricRecord> records, bool mutatedOnly)
    {
        var table = new Table().Border(TableBorder.Rounded);
        string modeStr = mutatedOnly ? "Mutated Driver Slots (Delta)" : "All Active Driver Slots";
        table.Title($"[bold aqua]Egress Driver Telemetry Sweep - {modeStr}[/]");

        table.AddColumn(new TableColumn("[bold]NODE[/]"));
        table.AddColumn(new TableColumn("[bold]SLOT[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DRIVER[/]"));
        table.AddColumn(new TableColumn("[bold]VER[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]BATCHES[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]ITEMS[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]BYTES[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]TRANSIT[/]").RightAligned());

        foreach (var r in records)
        {
            string name = obsContext.Drivers.GetDriverName(r.DriverTypeId);
            double transitMs = (r.Snapshot.LastTransitDurationTicks * 1000.0) / Stopwatch.Frequency;

            table.AddRow(
                $"[bold cyan]N{r.NodeId:D2}[/]",
                r.DriverId.ToString(),
                $"[white]{name}[/]",
                r.Snapshot.Version.ToString(),
                $"{r.Snapshot.BatchesProcessed:N0}",
                $"{r.Snapshot.ItemsProcessed:N0}",
                FormatBytes(r.Snapshot.BytesEgressed),
                transitMs < 1.0 ? $"{transitMs * 1000:F0}µs" : $"{transitMs:F2}ms"
            );
        }

        return table;
    }

    private static void RenderJson(ObservabilityContext obsContext, ReadOnlySpan<DriverMetricRecord> records)
    {
        var items = new List<object>(records.Length);
        foreach (var r in records)
        {
            string name = obsContext.Drivers.GetDriverName(r.DriverTypeId);
            items.Add(new
            {
                nodeId = r.NodeId,
                driverId = r.DriverId,
                driverTypeId = r.DriverTypeId,
                driverName = name,
                version = r.Snapshot.Version,
                batchesProcessed = r.Snapshot.BatchesProcessed,
                itemsProcessed = r.Snapshot.ItemsProcessed,
                bytesEgressed = r.Snapshot.BytesEgressed,
                lastTransitDurationTicks = r.Snapshot.LastTransitDurationTicks,
                custom0 = r.Snapshot.Custom0,
                custom1 = r.Snapshot.Custom1,
                custom2 = r.Snapshot.Custom2
            });
        }
        Console.WriteLine(JsonSerializer.Serialize(items));
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
