using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Core.Egress;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Drivers;

public sealed class DriversShowCommand : DataPlaneCommand<DriversShowSettings>
{
    protected override int Execute(
        CommandContext context,
        DriversShowSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        if (!obsContext.Session.TrySampleDriverMetrics(settings.NodeId, settings.DriverId, out EgressDriverMetrics metrics))
        {
            if (settings.Json)
            {
                AnsiConsole.WriteLine(JsonSerializer.Serialize(new { error = $"Driver slot {settings.DriverId} on node {settings.NodeId} not found or inactive." }));
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Egress driver slot [white]{settings.DriverId}[/] on node [bold cyan]N{settings.NodeId:D2}[/] is not registered or currently inactive.");
            }
            return 2;
        }

        string driverName = obsContext.Drivers.GetDriverName(metrics.DriverTypeId);
        obsContext.Drivers.TryGetDriver(metrics.DriverTypeId, out var driverDef);

        double transitMs = (metrics.LastTransitDurationTicks * 1000.0) / Stopwatch.Frequency;

        string slot0Name = driverDef?.Slots.FirstOrDefault(s => s.SlotIndex == 0)?.Name ?? "Custom0";
        string slot1Name = driverDef?.Slots.FirstOrDefault(s => s.SlotIndex == 1)?.Name ?? "Custom1";
        string slot2Name = driverDef?.Slots.FirstOrDefault(s => s.SlotIndex == 2)?.Name ?? "Custom2";

        if (settings.Json)
        {
            var jsonPayload = new
            {
                nodeId = settings.NodeId,
                driverId = metrics.DriverId,
                driverTypeId = metrics.DriverTypeId,
                driverTypeHex = $"0x{metrics.DriverTypeId:X4}",
                driverName,
                seqlockVersion = metrics.Version,
                throughput = new
                {
                    batchesProcessed = metrics.BatchesProcessed,
                    itemsProcessed = metrics.ItemsProcessed,
                    bytesEgressed = metrics.BytesEgressed,
                    lastTransitDurationTicks = metrics.LastTransitDurationTicks,
                    lastTransitMs = transitMs
                },
                customSlots = new[]
                {
                    new { slotIndex = 0, name = slot0Name, value = metrics.Custom0 },
                    new { slotIndex = 1, name = slot1Name, value = metrics.Custom1 },
                    new { slotIndex = 2, name = slot2Name, value = metrics.Custom2 }
                }
            };

            AnsiConsole.WriteLine(JsonSerializer.Serialize(jsonPayload, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.Title($"[bold aqua]Egress Driver Telemetry Slot - N{settings.NodeId:D2} Slot {settings.DriverId}[/]");
        table.AddColumn(new TableColumn("[bold]FIELD[/]"));
        table.AddColumn(new TableColumn("[bold]VALUE[/]"));

        table.AddRow("Node ID", $"[cyan]N{settings.NodeId:D2}[/]");
        table.AddRow("Driver Slot", settings.DriverId.ToString());
        table.AddRow("Driver Type", $"[bold white]{driverName}[/] [dim](0x{metrics.DriverTypeId:X4})[/]");
        table.AddRow("Seqlock Version", metrics.Version.ToString());
        table.AddRow("Batches Processed", $"{metrics.BatchesProcessed:N0}");
        table.AddRow("Items Processed", $"{metrics.ItemsProcessed:N0}");
        table.AddRow("Bytes Egressed", $"{metrics.BytesEgressed:N0} [dim]({FormatBytes(metrics.BytesEgressed)})[/]");
        table.AddRow("Last Transit Duration", transitMs < 1.0 ? $"{transitMs * 1000:F0}µs" : $"{transitMs:F2}ms");

        table.AddRow($"[dim]Custom Slot 0 ({slot0Name})[/]", $"[yellow]{metrics.Custom0:N0}[/]");
        table.AddRow($"[dim]Custom Slot 1 ({slot1Name})[/]", $"[yellow]{metrics.Custom1:N0}[/]");
        table.AddRow($"[dim]Custom Slot 2 ({slot2Name})[/]", $"[yellow]{metrics.Custom2:N0}[/]");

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
}
