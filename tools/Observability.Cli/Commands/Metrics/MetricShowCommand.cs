using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Core.Metrics;
using Observability.TelemetryManifest.Schema.Models;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed unsafe class MetricsShowCommand : DataPlaneCommand<MetricsShowSettings>
{
    protected override int Execute(
        CommandContext context,
        MetricsShowSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        if (obsContext.Schema == null)
        {
            AnsiConsole.MarkupLine(
                "[red]Error:[/] A telemetry schema must be loaded to decode metric frames."
            );
            return 1;
        }

        if (
            !TryResolveMetric(settings.MetricNameOrId, obsContext.Schema, out var metricDef)
            || metricDef == null
        )
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Unknown metric '[white]{Markup.Escape(settings.MetricNameOrId)}[/]'."
            );
            return 1;
        }

        Span<ushort> scratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int nodeCount = obsContext.Session.GetActiveNodeIds(scratch);

        if (nodeCount == 0)
        {
            AnsiConsole.MarkupLine("[dim]No active egress nodes discovered in shared memory.[/]");
            return 1;
        }

        ushort[] activeNodes = scratch[..nodeCount].ToArray();

        // 1. Interactive Continuous Watch Loop
        if (settings.Watch && !Console.IsOutputRedirected && !settings.Json)
        {
            return AnsiConsole
                .Live(new Text("Sampling metrics..."))
                .AutoClear(false)
                .Start(liveContext =>
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var samples = CollectSamples(obsContext, metricDef, activeNodes, settings);
                        var panel = BuildRenderableSnapshot(metricDef, samples, settings.Raw);

                        liveContext.UpdateTarget(panel);
                        Thread.Sleep(settings.IntervalMs);
                    }
                    return 0;
                });
        }

        // 2. Headless JSON Output
        if (settings.Json)
        {
            var samples = CollectSamples(obsContext, metricDef, activeNodes, settings);
            var jsonPayload = new
            {
                metricTypeId = metricDef.MetricTypeId,
                structName = metricDef.StructName,
                sampleCount = samples.Count,
                samples = samples.Select(s => new
                {
                    originNodeId = s.OriginNodeId,
                    highwayId = s.HighwayId,
                    hostEgressNodeId = s.HostEgressNodeId,
                    timestampNs = s.Frame.TimestampNs,
                    payloadSize = s.Frame.PayloadSize,
                    fields = s.Fields,
                }),
            };

            AnsiConsole.WriteLine(
                JsonSerializer.Serialize(
                    jsonPayload,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return 0;
        }

        // 3. One-Shot Snapshot View
        var staticSamples = CollectSamples(obsContext, metricDef, activeNodes, settings);
        RenderSnapshot(metricDef, staticSamples, settings.Raw);

        return 0;
    }

    private static bool TryResolveMetric(
        string input,
        SchemaRepository schema,
        out MetricDefinition? metricDef
    )
    {
        if (ushort.TryParse(input, out ushort decId))
        {
            return schema.TryGetMetric(decId, out metricDef);
        }

        if (
            input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(
                input.AsSpan(2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out ushort hexId
            )
        )
        {
            return schema.TryGetMetric(hexId, out metricDef);
        }

        return schema.TryGetMetricByName(input, out metricDef);
    }

    private static List<MetricSample> CollectSamples(
        ObservabilityContext obsContext,
        MetricDefinition metricDef,
        ushort[] hostNodes,
        MetricsShowSettings settings
    )
    {
        var samples = new List<MetricSample>();

        foreach (ushort hostNodeId in hostNodes)
        {
            if (
                obsContext.Session.TryGetMetric(
                    hostNodeId,
                    metricDef.MetricTypeId,
                    out MetricSnapshotFrame frame
                )
                && frame.MetricTypeId != 0
                && frame.TimestampNs > 0
                && frame.PayloadSize > 0
            )
            {
                ushort originNodeId = frame.NodeId != 0 ? frame.NodeId : hostNodeId;
                byte highwayId = frame.HighwayId;

                // Apply node/highway isolation filters
                if (
                    settings.NodeId.HasValue
                    && hostNodeId != settings.NodeId.Value
                    && originNodeId != settings.NodeId.Value
                )
                {
                    continue;
                }

                if (settings.HighwayId.HasValue && highwayId != settings.HighwayId.Value)
                {
                    continue;
                }

                int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, 64);
                var payloadSpan = new ReadOnlySpan<byte>(&frame.Payload[0], payloadLen);

                var fields = new Dictionary<string, object>();
                if (obsContext.Schema != null)
                {
                    obsContext.Schema.TryUnpackMetricFields(
                        metricDef.MetricTypeId,
                        payloadSpan,
                        out var unpacked
                    );
                    if (unpacked != null)
                    {
                        fields = unpacked;
                    }
                }

                samples.Add(
                    new MetricSample
                    {
                        HostEgressNodeId = hostNodeId,
                        OriginNodeId = originNodeId,
                        HighwayId = highwayId,
                        Frame = frame,
                        Fields = fields,
                    }
                );
            }
        }

        return samples;
    }

    private static void RenderSnapshot(
        MetricDefinition metricDef,
        List<MetricSample> samples,
        bool showRawHex
    )
    {
        AnsiConsole.MarkupLine(
            $"[bold aqua]{Markup.Escape(metricDef.StructName ?? "Metric")}[/] [dim](0x{metricDef.MetricTypeId:X4})[/]  •  [white]{samples.Count}[/] active producer lane(s)"
        );
        AnsiConsole.WriteLine();

        if (samples.Count == 0)
        {
            AnsiConsole.MarkupLine(
                "  [dim]No active telemetry frames recorded in shared memory.[/]"
            );
            AnsiConsole.WriteLine();
            return;
        }

        foreach (var sample in samples.OrderBy(s => s.OriginNodeId).ThenBy(s => s.HighwayId))
        {
            RenderSampleLane(sample, showRawHex);
        }
    }

    private static Panel BuildRenderableSnapshot(
        MetricDefinition metricDef,
        List<MetricSample> samples,
        bool showRawHex
    )
    {
        var grid = new Grid().Expand();
        grid.AddColumn(new GridColumn());

        grid.AddRow(
            $"[bold aqua]{Markup.Escape(metricDef.StructName ?? "Metric")}[/] [dim](0x{metricDef.MetricTypeId:X4})[/]  •  [white]{samples.Count}[/] active producer lane(s)"
        );
        grid.AddRow(new Rule().RuleStyle("grey30"));

        if (samples.Count == 0)
        {
            grid.AddRow("  [dim]No active telemetry frames recorded in shared memory.[/]");
        }
        else
        {
            foreach (var sample in samples.OrderBy(s => s.OriginNodeId).ThenBy(s => s.HighwayId))
            {
                grid.AddRow(BuildSampleSummaryMarkup(sample));

                var fieldStrings = sample.Fields.Select(kvp =>
                    $"[silver]{Markup.Escape(kvp.Key)}:[/] {FormatFieldValue(kvp.Value)}"
                );
                grid.AddRow($"    {string.Join("   ", fieldStrings)}");

                if (showRawHex)
                {
                    grid.AddRow(new Text(FormatRawHex(sample.Frame)));
                }

                grid.AddRow(string.Empty);
            }
        }

        return new Panel(grid)
        {
            Border = BoxBorder.None,
            Padding = new Padding(0),
            Expand = true,
        };
    }

    private static void RenderSampleLane(MetricSample sample, bool showRawHex)
    {
        AnsiConsole.MarkupLine(BuildSampleSummaryMarkup(sample));

        var fieldStrings = sample.Fields.Select(kvp =>
            $"[silver]{Markup.Escape(kvp.Key)}:[/] {FormatFieldValue(kvp.Value)}"
        );

        AnsiConsole.MarkupLine($"    {string.Join("   ", fieldStrings)}");

        if (showRawHex)
        {
            AnsiConsole.WriteLine(FormatRawHex(sample.Frame));
        }

        AnsiConsole.WriteLine();
    }

    private static string BuildSampleSummaryMarkup(MetricSample sample)
    {
        string age = FormatMetricAge(sample.Frame.TimestampNs);
        string hostNotice =
            sample.HostEgressNodeId != sample.OriginNodeId
                ? $" [dim](Host: E{sample.HostEgressNodeId:D2})[/]"
                : string.Empty;

        return $"  [bold green]●[/] [bold cyan]N{sample.OriginNodeId:D2}[/]:[bold yellow]H{sample.HighwayId:D2}[/]{hostNotice}  [dim]•[/]  [dim]Age:[/] [white]{age}[/]  [dim]•[/]  [dim]Size:[/] [white]{sample.Frame.PayloadSize}B[/]";
    }

    private static string FormatRawHex(MetricSnapshotFrame frame)
    {
        int size = Math.Clamp((int)frame.PayloadSize, 0, 64);
        var hexLines = new List<string>();

        // frame is on the stack; its payload buffer is already fixed in memory
        byte* ptr = frame.Payload;

        for (int line = 0; line < size; line += 16)
        {
            int chunk = Math.Min(16, size - line);
            string hex = string.Empty;
            string ascii = string.Empty;

            for (int b = 0; b < chunk; b++)
            {
                byte val = ptr[line + b];
                hex += $"{val:X2} ";
                ascii += (val >= 32 && val <= 126) ? (char)val : '.';
            }

            hexLines.Add(
                $"      [dim]{line:X4}:[/]  [cyan]{hex, -48}[/]  [dim]|{Markup.Escape(ascii)}|[/]"
            );
        }

        return string.Join(Environment.NewLine, hexLines);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatFieldValue(object? val) =>
        val switch
        {
            null => "[dim]null[/]",
            float f => $"[cyan]{f:F2}[/]",
            double d => $"[cyan]{d:F2}[/]",
            ulong ul => $"[white]{ul:N0}[/]",
            long l => $"[white]{l:N0}[/]",
            uint u => $"[white]{u:N0}[/]",
            int i => $"[white]{i:N0}[/]",
            ushort us => $"[white]{us:N0}[/]",
            short s => $"[white]{s:N0}[/]",
            byte b => $"[white]{b}[/]",
            bool b => b ? "[bold green]true[/]" : "[bold red]false[/]",
            string str => $"[silver]\"{Markup.Escape(str)}\"[/]",
            _ => Markup.Escape(val.ToString() ?? string.Empty),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatMetricAge(long timestampNs)
    {
        if (timestampNs <= 0)
            return "never";

        long currentStopwatch = Stopwatch.GetTimestamp();

        if (
            timestampNs <= currentStopwatch
            && (currentStopwatch - timestampNs) < (Stopwatch.Frequency * 86400L)
        )
        {
            double elapsedSec = (double)(currentStopwatch - timestampNs) / Stopwatch.Frequency;
            return FormatSeconds(elapsedSec);
        }

        long nowUnixNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
        if (timestampNs > 1_000_000_000_000_000_000L && timestampNs <= (nowUnixNs + 5_000_000_000L))
        {
            double elapsedSec = Math.Max(0, (nowUnixNs - timestampNs) / 1_000_000_000.0);
            return FormatSeconds(elapsedSec);
        }

        return "live";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatSeconds(double sec) =>
        sec switch
        {
            < 1.0 => $"{sec * 1000.0:F0}ms ago",
            < 60.0 => $"{sec:F1}s ago",
            < 3600.0 => $"{sec / 60.0:F1}m ago",
            _ => $"{sec / 3600.0:F1}h ago",
        };

    private sealed class MetricSample
    {
        public ushort HostEgressNodeId { get; init; }
        public ushort OriginNodeId { get; init; }
        public byte HighwayId { get; init; }
        public MetricSnapshotFrame Frame { get; init; }
        public Dictionary<string, object> Fields { get; init; } = new();
    }
}
