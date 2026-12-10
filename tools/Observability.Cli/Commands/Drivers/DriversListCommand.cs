using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Reader.Client;
using Observability.Reader.Filtering;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Drivers;

public sealed class DriversListCommand : DataPlaneCommand<DriversListSettings>
{
    private const int BatchCapacity = 256;

    protected override int Execute(
        CommandContext context,
        DriversListSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var filter = DriverMetricFilterDescriptor.CreateDefault();
        if (settings.NodeId.HasValue)
        {
            filter.TargetNodeId = settings.NodeId.Value;
        }
        filter.OnlyWithTraffic = settings.OnlyWithTraffic;

        Span<DriverMetricRecord> batch = stackalloc DriverMetricRecord[BatchCapacity];
        int swept = settings.NodeId.HasValue
            ? obsContext.Session.SweepNodeDriverMetrics(settings.NodeId.Value, batch, in filter)
            : obsContext.Session.SweepClusterDriverMetrics(batch, in filter);

        if (swept == 0)
        {
            if (settings.Json)
            {
                AnsiConsole.WriteLine("[]");
            }
            else
            {
                AnsiConsole.MarkupLine("[dim]No active egress drivers discovered in shared memory.[/]");
            }
            return 1;
        }

        var records = new List<DriverRecordModel>(swept);
        for (int i = 0; i < swept; i++)
        {
            ref readonly var r = ref batch[i];
            string driverName = obsContext.Drivers.GetDriverName(r.DriverTypeId);

            double transitMs = (r.Snapshot.LastTransitDurationTicks * 1000.0) / Stopwatch.Frequency;

            records.Add(new DriverRecordModel(
                NodeId: r.NodeId,
                DriverId: r.DriverId,
                DriverTypeId: r.DriverTypeId,
                DriverTypeHex: $"0x{r.DriverTypeId:X4}",
                DriverName: driverName,
                BatchesProcessed: r.Snapshot.BatchesProcessed,
                ItemsProcessed: r.Snapshot.ItemsProcessed,
                BytesEgressed: r.Snapshot.BytesEgressed,
                LastTransitMs: transitMs,
                Custom0: r.Snapshot.Custom0,
                Custom1: r.Snapshot.Custom1,
                Custom2: r.Snapshot.Custom2
            ));
        }

        if (settings.Json)
        {
            AnsiConsole.WriteLine(JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var table = new Table().Border(TableBorder.None);
        table.AddColumn(new TableColumn("[bold]NODE[/]"));
        table.AddColumn(new TableColumn("[bold]SLOT[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DRIVER NAME[/]"));
        table.AddColumn(new TableColumn("[bold]TYPE[/]"));
        table.AddColumn(new TableColumn("[bold]BATCHES[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]ITEMS[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]BYTES[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]TRANSIT[/]").RightAligned());

        foreach (var r in records.OrderBy(r => r.NodeId).ThenBy(r => r.DriverId))
        {
            table.AddRow(
                $"[bold cyan]N{r.NodeId:D2}[/]",
                r.DriverId.ToString(),
                $"[white]{r.DriverName}[/]",
                $"[dim]{r.DriverTypeHex}[/]",
                $"{r.BatchesProcessed:N0}",
                $"{r.ItemsProcessed:N0}",
                FormatBytes(r.BytesEgressed),
                r.LastTransitMs < 1.0 ? $"{r.LastTransitMs * 1000:F0}µs" : $"{r.LastTransitMs:F2}ms"
            );
        }

        AnsiConsole.Write(table);
        return 0;
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private sealed record DriverRecordModel(
        ushort NodeId,
        ushort DriverId,
        ushort DriverTypeId,
        string DriverTypeHex,
        string DriverName,
        ulong BatchesProcessed,
        ulong ItemsProcessed,
        ulong BytesEgressed,
        double LastTransitMs,
        ulong Custom0,
        ulong Custom1,
        ulong Custom2
    );
}
