using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Observability.Generators.Tests.Diagnostics;

internal static class AnalyzerTestHelper
{
    public static ImmutableArray<Diagnostic> RunAnalyzer<TAnalyzer>(
        string source,
        IEnumerable<MetadataReference>? references = null
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        return RunAnalyzers(source, [new TAnalyzer()], references);
    }

    public static ImmutableArray<Diagnostic> RunAnalyzers(
        string source,
        DiagnosticAnalyzer[] analyzers,
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = TestCompilationHelper.CreateCompilation(source, references);

        var compilationWithAnalyzers = compilation.WithAnalyzers(
            [.. analyzers],
            new AnalyzerOptions([])
        );

        return compilationWithAnalyzers
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }
}
