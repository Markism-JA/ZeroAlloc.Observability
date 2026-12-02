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

public sealed class NodeWatchCommand : DataPlaneCommand<NodesWatchSettings>
{
    protected override int Execute(
        CommandContext context,
        NodesWatchSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var transitions = new NodeTransition[obsContext.Session.MaxNodes];
        var transitionLog = new List<string>(64);

        if (settings.Json)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int transitionCount = obsContext.Session.PollTopology(transitions);
                for (int i = 0; i < transitionCount; i++)
                {
                    ref readonly var t = ref transitions[i];
                    var record = new
                    {
                        timestampUtc = DateTime.UtcNow,
                        nodeId = t.NodeId,
                        transition = t.Transition.ToString(),
                        liveness = t.LivenessState.ToString()
                    };
                    Console.WriteLine(JsonSerializer.Serialize(record));
                }
                Thread.Sleep(settings.IntervalMs);
            }
            return 0;
        }

        if (Console.IsOutputRedirected)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int transitionCount = obsContext.Session.PollTopology(transitions);
                for (int i = 0; i < transitionCount; i++)
                {
                    ref readonly var t = ref transitions[i];
                    Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] Node {t.NodeId:D2}: {t.Transition} -> {t.LivenessState}");
                }
                Thread.Sleep(settings.IntervalMs);
            }
            return 0;
        }

        return AnsiConsole
            .Live(new Text("Watching cluster topology transitions..."))
            .AutoClear(false)
            .Start(liveContext =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    int transitionCount = obsContext.Session.PollTopology(transitions);
                    for (int i = 0; i < transitionCount; i++)
                    {
                        ref readonly var t = ref transitions[i];
                        string color = t.Transition switch
                        {
                            NodeTransitionType.Attached => "green",
                            NodeTransitionType.BecameStale => "yellow",
                            NodeTransitionType.BecameDead => "red",
                            NodeTransitionType.Detached => "grey",
                            _ => "white"
                        };
                        transitionLog.Add($"[{DateTime.Now:HH:mm:ss.fff}] [bold {color}]{t.Transition}[/] Node [cyan]N{t.NodeId:D2}[/] (State: {t.LivenessState})");
                        if (transitionLog.Count > 15)
                        {
                            transitionLog.RemoveAt(0);
                        }
                    }

                    var layout = BuildWatchLayout(obsContext, settings.ShowAll, transitionLog);
                    liveContext.UpdateTarget(layout);
                    Thread.Sleep(settings.IntervalMs);
                }
                return 0;
            });
    }

    private static Layout BuildWatchLayout(ObservabilityContext obsContext, bool showAll, List<string> transitionLog)
    {
        var root = new Layout("Root").SplitRows(
            new Layout("NodesTable"),
            new Layout("TransitionLog") { Size = Math.Min(transitionLog.Count + 3, 10) }
        );

        var table = new Table().Border(TableBorder.Rounded);
        table.Title("[bold aqua]Cluster Nodes Topology & Liveness Monitor[/]");
        table.AddColumn(new TableColumn("[bold]NODE[/]"));
        table.AddColumn(new TableColumn("[bold]STATUS[/]"));
        table.AddColumn(new TableColumn("[bold]HEARTBEAT[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DAEM[/]").Centered());
        table.AddColumn(new TableColumn("[bold]DEVT[/]").Centered());
        table.AddColumn(new TableColumn("[bold]DRVM[/]").Centered());
        table.AddColumn(new TableColumn("[bold]METR[/]").Centered());
        table.AddColumn(new TableColumn("[bold]EVNT[/]").Centered());
        table.AddColumn(new TableColumn("[bold]RINGS[/]").RightAligned());

        Span<ushort> activeScratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int activeCount = obsContext.Session.GetActiveNodeIds(activeScratch);
        var activeSet = new HashSet<ushort>();
        for (int i = 0; i < activeCount; i++) activeSet.Add(activeScratch[i]);

        var allCandidateNodes = new HashSet<ushort>(activeSet);
        if (showAll)
        {
            for (ushort id = 0; id < obsContext.Session.MaxNodes; id++)
            {
                if (obsContext.Session.TryInspectNode(id, out _))
                    allCandidateNodes.Add(id);
            }
        }

        Span<byte> hwyScratch = stackalloc byte[256];

        foreach (ushort nodeId in allCandidateNodes.OrderBy(id => id))
        {
            bool isActive = obsContext.Session.IsNodeActive(nodeId);
            bool hasDaemon = obsContext.Session.TrySampleDaemonMetrics(nodeId, out var daemonMetrics);
            int activeRings = obsContext.Session.GetActiveHighways(nodeId, hwyScratch);

            string heartbeatStr = hasDaemon
                ? TelemetryTimeFormatter.FormatHeartbeat(daemonMetrics.LastSweepTimestampTicks)
                : "Never";

            bool hasDaem = hasDaemon;
            bool hasDevt = false;
            bool hasDrvm = false;
            bool hasMetr = false;
            bool hasEvnt = false;

            if (obsContext.Session.TryInspectNode(nodeId, out var report))
            {
                foreach (var p in report.Partitions)
                {
                    if (p.Tag is Segments.DaemonMetricsSegment or "DAEM") hasDaem = true;
                    else if (p.Tag is Segments.DaemonEventSegment or "DEVT") hasDevt = true;
                    else if (p.Tag is Segments.DriverMetricsSegment or "DRVM") hasDrvm = true;
                    else if (p.Tag is Segments.MetricSlabSegment or "METR") hasMetr = true;
                    else if (p.Tag is Segments.EventWindowSegment or "EVNT") hasEvnt = true;
                }
            }

            string statusMarkup = isActive ? "[bold green]ACTIVE[/]" : "[bold yellow]STALE[/]";

            table.AddRow(
                $"[bold cyan]N{nodeId:D2}[/]",
                statusMarkup,
                heartbeatStr,
                hasDaem ? "[green]✓[/]" : "[dim]·[/]",
                hasDevt ? "[green]✓[/]" : "[dim]·[/]",
                hasDrvm ? "[green]✓[/]" : "[dim]·[/]",
                hasMetr ? "[green]✓[/]" : "[dim]·[/]",
                hasEvnt ? "[green]✓[/]" : "[dim]·[/]",
                activeRings.ToString()
            );
        }

        root["NodesTable"].Update(table);

        var logPanel = new Panel(new Markup(transitionLog.Count > 0 ? string.Join("\n", transitionLog) : "[dim]No recent topology transitions.[/]"))
        {
            Header = new PanelHeader("[bold yellow]Recent Liveness Transitions[/]"),
            Border = BoxBorder.Rounded
        };
        root["TransitionLog"].Update(logPanel);

        return root;
    }
}
