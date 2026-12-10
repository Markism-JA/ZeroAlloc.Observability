using Observability.Cli.Commands.Config;
using Observability.Cli.Commands.Ctl;
using Observability.Cli.Commands.Daemon;
using Observability.Cli.Commands.Doctor;
using Observability.Cli.Commands.Drivers;
using Observability.Cli.Commands.Grep;
using Observability.Cli.Commands.Metrics;
using Observability.Cli.Commands.Nodes;
using Observability.Cli.Commands.Tail;
using Observability.Cli.Commands.Top;
using Observability.Cli.Formatting;
using Spectre.Console.Cli;

namespace Observability.Cli.Configuration;

public static class CliAppConfigurator
{
    public static void Configure(IConfigurator config)
    {
        config.SetApplicationName("obs-cli");
        config.SetHelpProvider(new ObsHelpProvider());
        config.ValidateExamples();

        // 0. Project Scaffolding
        config
            .AddCommand<InitCommand>("init")
            .WithDescription("Create a local obs.config.json in the current project directory.")
            .WithExample(["init"])
            .WithExample(["init", "--scope", "echoes", "--prefix", "echoes"]);

        config
            .AddCommand<DoctorCommand>("doctor")
            .WithDescription(
                "Run comprehensive pre-flight verification of /dev/shm, ABI versions, and partition alignments."
            )
            .WithExample(["doctor"])
            .WithExample(["doctor", "-v"])
            .WithExample(["doctor", "--json"]);

        // 1. Nodes Topology & Superblocks
        config.AddBranch(
            "nodes",
            nodes =>
            {
                nodes.SetDescription(
                    "Inspect and discover cluster nodes and shared memory superblocks."
                );

                nodes
                    .AddCommand<NodesListCommand>("list")
                    .WithAlias("ls")
                    .WithDescription("List all active or registered nodes in shared memory.")
                    .WithExample(["nodes", "list"])
                    .WithExample(["nodes", "ls", "--all"])
                    .WithExample(["nodes", "list", "--json"]);

                nodes
                    .AddCommand<NodesShowCommand>("show")
                    .WithDescription(
                        "Detailed inspection of a specific node superblock and memory regions."
                    )
                    .WithExample(["nodes", "show", "0"])
                    .WithExample(["nodes", "show", "1", "--json"]);

                nodes
                    .AddCommand<NodeWatchCommand>("watch")
                    .WithDescription(
                        "Monitor real-time cluster node discovery and liveness state transitions."
                    )
                    .WithExample(["nodes", "watch"])
                    .WithExample(["nodes", "watch", "--interval", "250"])
                    .WithExample(["nodes", "watch", "--json"]);
            }
        );

        // 2. Real-Time Merged Event Tail
        config
            .AddCommand<TailCommand>("tail")
            .WithDescription(
                "Stream merged chronological events forward across active cluster nodes."
            )
            .WithExample(["tail"])
            .WithExample(["tail", "-e", "PeerConnected"])
            .WithExample(["tail", "-l", "Warning", "-g", "timeout"])
            .WithExample(["tail", "-n", "0", "-w", "1", "-c", "50"]);

        // 3. Circular Ring Buffer Historical Grep
        config
            .AddCommand<GrepCommand>("grep")
            .WithDescription(
                "Query historical events stored across cluster circular ring buffers (T_new -> T_old)."
            )
            .WithExample(["grep", "-e", "CombatHit"])
            .WithExample(["grep", "-g", "timeout", "-i"])
            .WithExample(["grep", "--since", "5m", "-c", "50"])
            .WithExample(["grep", "--since", "1h", "--until", "10m", "-o", "json"])
            .WithExample(["grep", "-l", "Error", "-r"]);

        // 4. Double-Buffered Metrics
        config.AddBranch(
            "metrics",
            metrics =>
            {
                metrics.SetDescription(
                    "Sample and observe double-buffered metric frames across cluster nodes."
                );

                metrics
                    .AddCommand<MetricsListCommand>("list")
                    .WithAlias("ls")
                    .WithDescription(
                        "List all metric types registered in the schema manifest."
                    )
                    .WithExample(["metrics", "list"])
                    .WithExample(["metrics", "ls", "--json"]);

                metrics
                    .AddCommand<MetricsShowCommand>("show")
                    .WithDescription(
                        "Inspect detailed definition and field layout of a metric struct."
                    )
                    .WithExample(["metrics", "show", "0x0001"])
                    .WithExample(["metrics", "show", "WorldSimulationMetric"]);

                metrics
                    .AddCommand<MetricsSweepCommand>("sweep")
                    .WithDescription(
                        "Sweep all active double-buffer metric slots across active nodes."
                    )
                    .WithExample(["metrics", "sweep"])
                    .WithExample(["metrics", "sweep", "-m", "-w"])
                    .WithExample(["metrics", "sweep", "-n", "0", "--interval", "1000", "-j"]);

                metrics
                    .AddCommand<MetricsShowCommand>("get")
                    .WithDescription("Alias for 'metrics show'.")
                    .WithExample(["metrics", "get", "WorldSimulationMetric"]);

                metrics
                    .AddCommand<MetricsSweepCommand>("watch")
                    .WithDescription("Alias for 'metrics sweep -w'.")
                    .WithExample(["metrics", "watch"]);

                metrics
                    .AddCommand<DaemonStatusCommand>("daemon")
                    .WithDescription("Sample background daemon pipeline metrics.")
                    .WithExample(["metrics", "daemon"]);
            }
        );

        // 5. Registered Egress Drivers (DRVM)
        config.AddBranch(
            "drivers",
            drivers =>
            {
                drivers.SetDescription("Sample and inspect seqlock telemetry of registered egress drivers (DRVM).");

                drivers
                    .AddCommand<DriversListCommand>("list")
                    .WithAlias("ls")
                    .WithDescription("List all active egress drivers across the cluster or target node.")
                    .WithExample(["drivers", "list"])
                    .WithExample(["drivers", "ls", "-n", "0"])
                    .WithExample(["drivers", "list", "--json"]);

                drivers
                    .AddCommand<DriversShowCommand>("show")
                    .WithDescription("O(1) point snapshot of an isolated driver telemetry slot.")
                    .WithExample(["drivers", "show", "0", "0"])
                    .WithExample(["drivers", "show", "0", "1", "--json"]);

                drivers
                    .AddCommand<DriversSweepCommand>("sweep")
                    .WithDescription("Execute continuous or delta mutation sweeps of active driver slots.")
                    .WithExample(["drivers", "sweep"])
                    .WithExample(["drivers", "sweep", "-m"])
                    .WithExample(["drivers", "sweep", "-w", "--interval", "250"]);
            }
        );

        // 6. Egress Pipeline & Daemon Diagnostics
        config.AddBranch(
            "daemon",
            daemon =>
            {
                daemon.SetDescription(
                    "Inspect background egress pipeline metrics, queue latencies, and daemon diagnostics."
                );

                daemon
                    .AddCommand<DaemonStatusCommand>("status")
                    .WithDescription(
                        "Sample background egress batch rates, worker loop times, and memory queue depth."
                    )
                    .WithExample(["daemon", "status"])
                    .WithExample(["daemon", "status", "-w", "--interval", "250"])
                    .WithExample(["daemon", "status", "-n", "0", "--json"]);

                daemon
                    .AddCommand<DaemonEventsCommand>("events")
                    .WithDescription("Drain or follow internal daemon diagnostic event logs (DEVT).")
                    .WithExample(["daemon", "events"])
                    .WithExample(["daemon", "events", "-f"])
                    .WithExample(["daemon", "events", "-e"])
                    .WithExample(["daemon", "events", "-n", "1", "--json"]);

                daemon
                    .AddCommand<DriversListCommand>("drivers")
                    .WithDescription("List registered egress drivers (DRVM seqlock partition).")
                    .WithExample(["daemon", "drivers"]);
            }
        );

        // 7. Synchronous Control Plane RPC (UDS)
        config.AddBranch(
            "ctl",
            ctl =>
            {
                ctl.SetDescription("Synchronous Unix Domain Socket control plane RPC client.");

                ctl
                    .AddCommand<CtlStatusCommand>("status")
                    .WithDescription("Query node diagnostic gate levels and active highway overrides (OpCode 0x13).")
                    .WithExample(["ctl", "status", "0"])
                    .WithExample(["ctl", "status", "1", "--json"]);

                ctl
                    .AddCommand<CtlSetLevelCommand>("set-level")
                    .WithDescription("Set the global diagnostic severity level across an entire node (OpCode 0x10).")
                    .WithExample(["ctl", "set-level", "0", "Debug"])
                    .WithExample(["ctl", "set-level", "1", "Warn"]);

                ctl
                    .AddCommand<CtlSetHighwayCommand>("set-highway")
                    .WithDescription("Set an isolated diagnostic level override on a specific highway lane (OpCode 0x11).")
                    .WithExample(["ctl", "set-highway", "0", "2", "Trace"])
                    .WithExample(["ctl", "set-highway", "1", "0", "Info"]);

                ctl
                    .AddCommand<CtlClearCommand>("clear")
                    .WithDescription("Clear dynamic diagnostic highway overrides and reset to global baseline (OpCode 0x12).")
                    .WithExample(["ctl", "clear", "0"])
                    .WithExample(["ctl", "clear", "1", "-w", "2"]);
            }
        );

        // 8. Interactive Multi-Tab TUI Cockpit
        config
            .AddCommand<TopCommand>("top")
            .WithAlias("tui")
            .WithAlias("cockpit")
            .WithDescription(
                "Launch the full multi-tab Lazygit-style interactive cluster cockpit dashboard."
            )
            .WithExample(["top"])
            .WithExample(["top", "-n", "1"])
            .WithExample(["top", "--interval", "100", "-l", "Warn"]);
    }
}
