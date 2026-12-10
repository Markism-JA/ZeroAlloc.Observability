using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Order;

namespace Observability.Runtime.Egress.Benchmarks.Configs;

public static class EgressBenchmarkConfig
{
    public static IConfig Create()
    {
        return ManualConfig
            .Create(DefaultConfig.Instance)
            .AddLogger(ConsoleLogger.Default)
            .AddExporter(MarkdownExporter.GitHub)
            .AddDiagnoser(MemoryDiagnoser.Default)
            .AddDiagnoser(
                new DisassemblyDiagnoser(
                    new DisassemblyDiagnoserConfig(
                        maxDepth: 3,
                        printSource: true,
                        exportCombinedDisassemblyReport: true,
                        exportDiff: false
                    )
                )
            )
            .AddJob(Job.Default.WithWarmupCount(5).WithIterationCount(15).AsDefault())
            .WithOrderer(new DefaultOrderer(SummaryOrderPolicy.FastestToSlowest));
    }
}
