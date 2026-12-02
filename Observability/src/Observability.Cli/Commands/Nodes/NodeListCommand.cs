using System.Diagnostics;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Core.Egress;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Nodes;

public sealed class NodesListCommand : DataPlaneCommand<NodesListSettings>
{
    protected override int Execute(
        CommandContext context,
        NodesListSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        Span<NodeTransition> transitions = stackalloc NodeTransition[obsContext.Session.MaxNodes];
        obsContext.Session.PollTopology(transitions);

        var candidateNodeIds = new HashSet<ushort>();

        // 1. Gather active nodes
        Span<ushort> activeScratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int activeCount = obsContext.Session.GetActiveNodeIds(activeScratch);
        for (int i = 0; i < activeCount; i++)
        {
            candidateNodeIds.Add(activeScratch[i]);
        }

        // 2. If --all is requested, scan all addressable slots for mapped superblocks
        if (settings.ShowAll)
        {
            for (ushort id = 0; id < obsContext.Session.MaxNodes; id++)
            {
                if (obsContext.Session.TryInspectNode(id, out _))
                {
                    candidateNodeIds.Add(id);
                }
            }
        }

        if (candidateNodeIds.Count == 0)
        {
            if (settings.Json)
            {
                AnsiConsole.WriteLine("[]");
            }
            else
            {
                AnsiConsole.MarkupLine(
                    "[dim]No observability nodes discovered in shared memory.[/]"
                );
            }
            return 1;
        }

        var results = new List<NodeRowRecord>(candidateNodeIds.Count);
        Span<byte> highwayScratch = stackalloc byte[256];

        foreach (ushort nodeId in candidateNodeIds.OrderBy(id => id))
        {
            bool isActive = obsContext.Session.IsNodeActive(nodeId);
            bool hasDaemon = obsContext.Session.TrySampleDaemonMetrics(
                nodeId,
                out EgressDaemonMetrics daemonMetrics
            );
            int activeRings = obsContext.Session.GetActiveHighways(nodeId, highwayScratch);

            string heartbeatStr = hasDaemon
                ? TelemetryTimeFormatter.FormatHeartbeat(daemonMetrics.LastSweepTimestampTicks)
                : "Never";

            // Real partition validation via superblock inspection
            bool hasDaem = hasDaemon;
            bool hasDevt = false;
            bool hasDrvm = false;
            bool hasMetr = false;
            bool hasEvnt = false;

            if (obsContext.Session.TryInspectNode(nodeId, out NodeInspectionReport report))
            {
                foreach (var p in report.Partitions)
                {
                    if (p.Tag == Segments.DaemonMetricsSegment || p.Tag == "DAEM")
                        hasDaem = true;
                    else if (p.Tag == Segments.DaemonEventSegment || p.Tag == "DEVT")
                        hasDevt = true;
                    else if (p.Tag == Segments.DriverMetricsSegment || p.Tag == "DRVM")
                        hasDrvm = true;
                    else if (p.Tag == Segments.MetricSlabSegment || p.Tag == "METR")
                        hasMetr = true;
                    else if (p.Tag == Segments.EventWindowSegment || p.Tag == "EVNT")
                        hasEvnt = true;
                }
            }

            results.Add(
                new NodeRowRecord(
                    NodeId: nodeId,
                    State: isActive ? "ACTIVE" : "STALE",
                    Heartbeat: heartbeatStr,
                    Daem: hasDaem,
                    Devt: hasDevt,
                    Drvm: hasDrvm,
                    Metr: hasMetr,
                    Evnt: hasEvnt,
                    ActiveRings: activeRings
                )
            );
        }

        if (settings.Json)
        {
            AnsiConsole.WriteLine(
                JsonSerializer.Serialize(
                    results,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return 0;
        }

        // Minimal, borderless terminal-native layout
        var table = new Table().Border(TableBorder.None);

        table.AddColumn(new TableColumn("[bold]NODE[/]"));
        table.AddColumn(new TableColumn("[bold]STATUS[/]"));
        table.AddColumn(new TableColumn("[bold]HEARTBEAT[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DAEM[/]").Centered());
        table.AddColumn(new TableColumn("[bold]DEVT[/]").Centered());
        table.AddColumn(new TableColumn("[bold]DRVM[/]").Centered());
        table.AddColumn(new TableColumn("[bold]METR[/]").Centered());
        table.AddColumn(new TableColumn("[bold]EVNT[/]").Centered());
        table.AddColumn(new TableColumn("[bold]RINGS[/]").RightAligned());

        foreach (var r in results)
        {
            string statusMarkup =
                r.State == "ACTIVE" ? "[bold green]ACTIVE[/]" : "[bold yellow]STALE[/]";

            table.AddRow(
                $"[bold cyan]N{r.NodeId:D2}[/]",
                statusMarkup,
                r.Heartbeat,
                r.Daem ? "[green]✓[/]" : "[dim]·[/]",
                r.Devt ? "[green]✓[/]" : "[dim]·[/]",
                r.Drvm ? "[green]✓[/]" : "[dim]·[/]",
                r.Metr ? "[green]✓[/]" : "[dim]·[/]",
                r.Evnt ? "[green]✓[/]" : "[dim]·[/]",
                r.ActiveRings.ToString()
            );
        }

        AnsiConsole.Write(table);
        return 0;
    }

    private sealed record NodeRowRecord(
        ushort NodeId,
        string State,
        string Heartbeat,
        bool Daem,
        bool Devt,
        bool Drvm,
        bool Metr,
        bool Evnt,
        int ActiveRings
    );
}
