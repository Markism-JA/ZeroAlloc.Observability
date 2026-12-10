using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Observability.Core;
using Observability.Core.Metrics;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Runtime.Egress.Drivers;

namespace Observability.Generators.Tests;

public static class TestCompilationHelper
{
    public static readonly MetadataReference[] DefinitionsOnlyReferences =
        GetDefinitionsOnlyReferences();
    public static readonly MetadataReference[] AllReferences = GetAllReferences();
    public static readonly MetadataReference[] BaseReferences = AllReferences;

    #region Reference Discovery

    private static MetadataReference[] GetDefinitionsOnlyReferences()
    {
        var references = new Dictionary<string, MetadataReference>(
            StringComparer.OrdinalIgnoreCase
        );

        void AddReference(Assembly? assembly)
        {
            if (
                assembly != null
                && !assembly.IsDynamic
                && !string.IsNullOrWhiteSpace(assembly.Location)
            )
            {
                references[assembly.Location] = MetadataReference.CreateFromFile(assembly.Location);
            }
        }

        void TryLoadAndAdd(string assemblyName)
        {
            try
            {
                AddReference(Assembly.Load(assemblyName));
            }
            catch
            {
                // Optional assembly
            }
        }

        // BCL & Standard Library
        AddReference(typeof(object).Assembly);
        AddReference(typeof(Attribute).Assembly);
        AddReference(typeof(System.Runtime.CompilerServices.Unsafe).Assembly);
        AddReference(typeof(System.Buffers.IBufferWriter<>).Assembly);
        AddReference(typeof(System.Buffers.ArrayBufferWriter<>).Assembly);

        // Core & Probe Primitives ONLY (Pure Contracts)
        AddReference(typeof(DiagnosticLevel).Assembly);
        AddReference(typeof(ITelemetryMetric).Assembly);
        AddReference(typeof(HighwayProbeContext).Assembly);

        TryLoadAndAdd("System.Runtime");
        TryLoadAndAdd("System.Memory");
        TryLoadAndAdd("System.Collections");
        TryLoadAndAdd("netstandard");

        // Sweep AppDomain to resolve forwarded BCL types
        foreach (var loadedAssembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            string name = loadedAssembly.GetName().Name ?? string.Empty;
            if (
                name.Contains("ClickHouse", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Egress", StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            AddReference(loadedAssembly);
        }

        return references.Values.ToArray();
    }

    private static MetadataReference[] GetAllReferences()
    {
        var list = new List<MetadataReference>(DefinitionsOnlyReferences)
        {
            MetadataReference.CreateFromFile(typeof(ClickHouseMetricDescriptor).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EgressDriverRegistry).Assembly.Location),
        };

        return list.ToArray();
    }

    #endregion

    #region Compilation Factory

    /// <summary>
    /// Creates a standardized C# compilation configured with LanguageVersion.Latest, unsafe code, and all core metadata references.
    /// </summary>
    public static CSharpCompilation CreateCompilation(
        string sourceText,
        IEnumerable<MetadataReference>? references = null
    )
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var syntaxTree = CSharpSyntaxTree.ParseText(sourceText, parseOptions);

        return CSharpCompilation.Create(
            assemblyName: $"TestAssembly_{Guid.NewGuid():N}",
            syntaxTrees: [syntaxTree],
            references: references ?? AllReferences,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: true,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
    }

    #endregion

    #region Analyzer Execution

    /// <summary>
    /// Runs a single DiagnosticAnalyzer against the source code using the unified compilation environment.
    /// </summary>
    public static ImmutableArray<Diagnostic> RunAnalyzer<TAnalyzer>(
        string sourceText,
        IEnumerable<MetadataReference>? references = null
    )
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        return RunAnalyzers(sourceText, [new TAnalyzer()], references);
    }

    /// <summary>
    /// Runs multiple DiagnosticAnalyzers concurrently against the compilation.
    /// </summary>
    public static ImmutableArray<Diagnostic> RunAnalyzers(
        string sourceText,
        DiagnosticAnalyzer[] analyzers,
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = CreateCompilation(sourceText, references);

        var compilationWithAnalyzers = compilation.WithAnalyzers(
            analyzers.ToImmutableArray(),
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty)
        );

        return compilationWithAnalyzers
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    #endregion

    #region Generator & Assembly Emitters

    public static (
        ImmutableArray<Diagnostic> Diagnostics,
        ImmutableArray<GeneratedSourceResult> GeneratedSources,
        Compilation OutputCompilation
    ) RunGenerator(
        string sourceText,
        IDictionary<string, string>? buildProperties = null,
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = CreateCompilation(sourceText, references);
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var optionsProvider = new TestAnalyzerConfigOptionsProvider(buildProperties);
        var generator = new TelemetryIncrementalGenerator();

        GeneratorDriver driver = CSharpGeneratorDriver
            .Create(
                generators: [generator.AsSourceGenerator()],
                optionsProvider: optionsProvider,
                parseOptions: parseOptions
            )
            .RunGeneratorsAndUpdateCompilation(
                compilation,
                out var outputCompilation,
                out var driverDiagnostics
            );

        var runResult = driver.GetRunResult();
        var allDiagnostics = driverDiagnostics.AddRange(runResult.Diagnostics);
        var sources = runResult.Results.SelectMany(r => r.GeneratedSources).ToImmutableArray();

        return (allDiagnostics, sources, outputCompilation);
    }

    public static Assembly CompileToAssembly(Compilation compilation)
    {
        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);

        if (!emitResult.Success)
        {
            var errors = string.Join(
                "\n",
                emitResult
                    .Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString())
            );
            throw new InvalidOperationException($"Dynamic compilation failed:\n{errors}");
        }

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    #endregion
}
