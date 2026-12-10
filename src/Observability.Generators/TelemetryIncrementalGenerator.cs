using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Observability.Generators.Diagnostics;
using Observability.Generators.Emitters;
using Observability.Generators.Models;
using Observability.Generators.Parsing;

namespace Observability.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class TelemetryIncrementalGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // MSBuild Options Pipeline (Cached by value)
        var optionsProvider = context.AnalyzerConfigOptionsProvider.Select(
            static (opt, _) => GeneratorOptions.FromAnalyzerConfig(opt.GlobalOptions)
        );

        // Events Pipeline
        var eventsPipeline = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                "Observability.Core.Attributes.TelemetryEventAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, ct) => EventParser.Parse(ctx, ct)
            )
            .Where(static m => m.HasValue)
            .Select(static (m, _) => m!.Value)
            .Collect();

        // Metrics Pipeline
        var metricsPipeline = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                "Observability.Core.Attributes.TelemetryMetricAttribute",
                predicate: static (node, _) => node is StructDeclarationSyntax,
                transform: static (ctx, ct) => MetricParser.Parse(ctx, ct)
            )
            .Where(static m => m.HasValue)
            .Select(static (m, _) => m!.Value)
            .Collect();

        // Drivers Pipeline
        var driversPipeline = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                "Observability.Core.Egress.Attributes.EgressDriverAttribute",
                predicate: static (node, _) =>
                    node is ClassDeclarationSyntax or StructDeclarationSyntax,
                transform: static (ctx, ct) => DriverParser.Parse(ctx, ct)
            )
            .Where(static m => m is not null)
            .Select(static (m, _) => m!)
            .Collect();

        // Combine Models and Options
        var modelsCombined = eventsPipeline.Combine(metricsPipeline).Combine(driversPipeline);
        var pipeline = modelsCombined.Combine(optionsProvider);

        // Registered Source Output
        context.RegisterSourceOutput(
            pipeline,
            static (spc, source) =>
            {
                var (((events, metrics), drivers), options) = source;
                bool hasErrors = false;

                // Diagnostics: Events
                foreach (var ev in events)
                {
                    foreach (var diag in ev.Diagnostics)
                    {
                        spc.ReportDiagnostic(diag.ToDiagnostic());
                        if (diag.Descriptor.DefaultSeverity == DiagnosticSeverity.Error)
                            hasErrors = true;
                    }
                }

                // Diagnostics: Metrics
                foreach (var m in metrics)
                {
                    foreach (var diag in m.Diagnostics)
                    {
                        spc.ReportDiagnostic(diag.ToDiagnostic());
                        if (diag.Descriptor.DefaultSeverity == DiagnosticSeverity.Error)
                            hasErrors = true;
                    }
                }

                // Diagnostics: Drivers
                foreach (var d in drivers)
                {
                    foreach (var diag in d.Diagnostics)
                    {
                        spc.ReportDiagnostic(diag.ToDiagnostic());
                        if (diag.Descriptor.DefaultSeverity == DiagnosticSeverity.Error)
                            hasErrors = true;
                    }
                }

                // Global Collision Check: Event TemplateId (32-bit uint)
                var eventIds = new Dictionary<uint, string>();
                foreach (var ev in events)
                {
                    if (ev.EffectiveTemplateId == 0)
                        continue;

                    string identifier = $"{ev.ContainingClass}.{ev.MethodName}";
                    if (eventIds.TryGetValue(ev.EffectiveTemplateId, out string existing))
                    {
                        spc.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.DuplicateTemplateId,
                                Location.None,
                                messageArgs: new object[]
                                {
                                    identifier,
                                    ev.EffectiveTemplateId,
                                    existing,
                                }
                            )
                        );
                        hasErrors = true;
                    }
                    else
                    {
                        eventIds.Add(ev.EffectiveTemplateId, identifier);
                    }
                }

                // Global Collision Check: MetricTypeId (32-bit uint)
                var metricIds = new Dictionary<uint, string>();
                foreach (var m in metrics)
                {
                    if (m.MetricTypeId == 0)
                        continue;

                    if (metricIds.TryGetValue(m.MetricTypeId, out string existing))
                    {
                        spc.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.DuplicateMetricTypeId,
                                Location.None,
                                messageArgs: new object[] { m.StructName, m.MetricTypeId, existing }
                            )
                        );
                        hasErrors = true;
                    }
                    else
                    {
                        metricIds.Add(m.MetricTypeId, m.StructName);
                    }
                }

                // Global Collision Check: DriverTypeId
                var driverIds = new Dictionary<ushort, string>();
                foreach (var d in drivers)
                {
                    if (d.DriverTypeId == 0)
                        continue;

                    if (driverIds.TryGetValue(d.DriverTypeId, out string existing))
                    {
                        spc.ReportDiagnostic(
                            Diagnostic.Create(
                                ObservabilityDiagnostics.DuplicateDriverTypeId,
                                Location.None,
                                messageArgs: new object[] { d.Name, d.DriverTypeId, existing }
                            )
                        );
                        hasErrors = true;
                    }
                    else
                    {
                        driverIds.Add(d.DriverTypeId, d.Name);
                    }
                }

                // Global Collision Check: Driver ErrorCode Domain Disjointness
                var errorIds = new Dictionary<int, string>();
                foreach (var d in drivers)
                {
                    foreach (var err in d.Errors)
                    {
                        if (err.Code == 0)
                            continue;

                        string identifier = $"{d.Name}.{err.Name}";
                        if (errorIds.TryGetValue(err.Code, out string existing))
                        {
                            spc.ReportDiagnostic(
                                Diagnostic.Create(
                                    ObservabilityDiagnostics.DuplicateDriverErrorCode,
                                    Location.None,
                                    messageArgs: new object[]
                                    {
                                        d.Name,
                                        $"0x{err.Code:X4} (already defined by {existing})",
                                    }
                                )
                            );
                            hasErrors = true;
                        }
                        else
                        {
                            errorIds.Add(err.Code, identifier);
                        }
                    }
                }

                if (hasErrors)
                    return;

                // -------------------------------------------------------------
                // CONDITIONAL EMITTERS
                // -------------------------------------------------------------

                // Metric Structs: Completes partial struct definitions with ITelemetryMetric
                if (options.EmitMetricDeclarations && !metrics.IsEmpty)
                {
                    MetricStructEmitter.Emit(spc, metrics);
                }

                // Probe Extensions: Generates partial event methods and TryEmit bit-packing
                if (options.EmitProbeExtensions && !events.IsEmpty)
                {
                    ProbeExtensionsEmitter.Emit(spc, events);
                }

                // ClickHouse DDL & Queries: Generates CREATE TABLE/VIEW SQL and queries
                if (options.EmitClickHouseDdl)
                {
                    ClickHouseDdlEmitter.Emit(spc, events, metrics);
                }

                // ClickHouse Driver Wiring: Generates PopulateTable, encoders, and EventRowBinaryDispatcher
                if (options.EmitClickHouseDriverWiring)
                {
                    ClickHouseDriverWiringEmitter.Emit(spc, metrics);
                }

                // Telemetry Manifest JSON: Opt-in (CLI and diagnostics reader tooling)
                if (options.EmitTelemetryManifest && (!events.IsEmpty || !metrics.IsEmpty))
                {
                    TelemetryManifestEmitter.Emit(spc, events, metrics);
                }

                // Egress Driver Manifest JSON: Opt-in (CLI and remote monitoring dashboards)
                if (options.EmitEgressManifest && !drivers.IsEmpty)
                {
                    EgressManifestEmitter.Emit(spc, drivers);
                }
            }
        );
    }
}
