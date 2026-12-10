using System.Diagnostics;
using Observability.Runtime.Egress.MacroHarness.Probes;

namespace Observability.Runtime.Egress.MacroHarness;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // 1. Elevate process priority for deterministic core-pinning & timer measurements
        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
        }
        catch
        {
            Console.WriteLine(
                "[WARN] Could not elevate process priority (run with sudo/admin for best results)."
            );
        }

        // 2. Parse Execution Arguments
        string chHost = GetArg(args, "--host", "127.0.0.1");
        int chPort = int.Parse(GetArg(args, "--port", "8123"));
        string chUrl = $"http://{chHost}:{chPort}";

        // Available modes:
        // Memory-only: "e2e", "transit", "batch", "pingpong", "contention"
        // ClickHouse:  "ch-paced", "ch-saturated", "ch-both" (or legacy "paced", "saturated", "both")
        // Comprehensive: "all"
        string mode = GetArg(args, "--mode", "all").ToLowerInvariant();
        int targetOps = int.Parse(GetArg(args, "--rate", "2500000"));
        int durationMs = int.Parse(GetArg(args, "--duration", "5000"));

        int prodCpu = int.Parse(GetArg(args, "--producer-cpu", "0"));
        int daemonCpu = int.Parse(GetArg(args, "--daemon-cpu", "1"));
        int netCpu = int.Parse(GetArg(args, "--network-cpu", "2"));
        int readerCpu = int.Parse(GetArg(args, "--reader-cpu", "3"));

        Console.WriteLine("==================================================================");
        Console.WriteLine(" Observability Bare-Metal Macro Benchmark Harness");
        Console.WriteLine($" Mode: {mode.ToUpperInvariant()} | Duration: {durationMs:N0} ms");
        Console.WriteLine(
            $" Topology: Prod(C{prodCpu}) -> Daemon(C{daemonCpu}) -> Net(C{netCpu}) -> Reader(C{readerCpu})"
        );
        Console.WriteLine("==================================================================");

        // 3. Standalone Memory & Micro-Architecture Probes (Zero External Dependencies)
        if (mode is "pingpong" or "all")
        {
            CorePingPongProbe.Run(prodCpu, daemonCpu, iterations: 500_000);
        }

        if (mode is "contention" or "all")
        {
            ContentionProbe.Run(prodCpu, daemonCpu, saturatorCpu: netCpu);
        }

        if (mode is "batch" or "all")
        {
            BatchScalingSweep.Run(prodCpu, daemonCpu);
        }

        if (mode is "transit" or "all")
        {
            OpenLoopTransitProbe.Run(
                targetOpsPerSec: 1_000_000,
                producerCpu: prodCpu,
                daemonCpu: daemonCpu,
                readerCpu: readerCpu,
                durationMs: Math.Min(durationMs, 5000)
            );
        }

        if (mode is "e2e" or "all")
        {
            EndToEndPipelineProbe.RunAll(
                producerCpu: prodCpu,
                daemonCpu: daemonCpu,
                readerCpu: readerCpu,
                durationMs: Math.Min(durationMs, 5000)
            );
        }

        // 4. ClickHouse Network & Sinking Probes
        bool runChPaced = mode is "ch-paced" or "paced" or "ch-both" or "both" or "all";
        bool runChSaturated = mode is "ch-saturated" or "saturated" or "ch-both" or "both" or "all";

        if (runChPaced || runChSaturated)
        {
            bool chAvailable = false;
            try
            {
                Console.Write("\n[INIT] Checking ClickHouse connectivity at {0}... ", chUrl);
                await ClickHouseVerificationHelper.ResetTablesAsync(chUrl);
                Console.WriteLine("OK");
                chAvailable = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"UNAVAILABLE ({ex.Message})");
                if (mode != "all")
                {
                    Console.WriteLine(
                        "[ERROR] ClickHouse is required for mode '{0}'. Run: docker run -d --net=host clickhouse/clickhouse-server:latest",
                        mode
                    );
                    return 1;
                }
                Console.WriteLine(
                    "[INFO] Skipping ClickHouse benchmarks and completing memory probes."
                );
            }

            if (chAvailable && runChPaced)
            {
                Console.WriteLine(
                    $"\n>>> RUNNING: Paced Transit Benchmark ({targetOps:N0} events/sec)"
                );
                await ClickHouseVerificationHelper.ResetTablesAsync(chUrl);

                ClickHouseStressProbe.Run(
                    clickHouseHost: chHost,
                    clickHousePort: chPort,
                    mode: ClickHouseStressMode.PacedTransit,
                    targetOpsPerSec: targetOps,
                    producerCpu: prodCpu,
                    daemonCpu: daemonCpu,
                    networkWorkerCpu: netCpu,
                    durationMs: durationMs
                );

                ulong serverRows = await ClickHouseVerificationHelper.QueryServerRowCountAsync(
                    chUrl,
                    "telemetry_events"
                );
                Console.WriteLine($"[VERIFICATION] Physical Server Row Count: {serverRows:N0}");
            }

            if (chAvailable && runChSaturated)
            {
                Console.WriteLine(
                    "\n>>> RUNNING: Saturated Saturation Benchmark (Max Throughput Ceiling)"
                );
                await ClickHouseVerificationHelper.ResetTablesAsync(chUrl);

                ClickHouseStressProbe.Run(
                    clickHouseHost: chHost,
                    clickHousePort: chPort,
                    mode: ClickHouseStressMode.SaturatedPush,
                    producerCpu: prodCpu,
                    daemonCpu: daemonCpu,
                    networkWorkerCpu: netCpu,
                    durationMs: durationMs
                );

                ulong serverRows = await ClickHouseVerificationHelper.QueryServerRowCountAsync(
                    chUrl,
                    "telemetry_events"
                );
                Console.WriteLine($"[VERIFICATION] Physical Server Row Count: {serverRows:N0}");
            }
        }

        Console.WriteLine("\nMacro harness run completed successfully.");
        return 0;
    }

    private static string GetArg(string[] args, string flag, string fallback)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return fallback;
    }
}
