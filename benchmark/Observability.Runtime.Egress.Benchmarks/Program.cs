using BenchmarkDotNet.Running;
using Observability.Runtime.Egress.Benchmarks.Configs;

namespace Observability.Runtime.Egress.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        var config = EgressBenchmarkConfig.Create();
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
    }
}
