using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Core.Metrics;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed unsafe class MetricsSweepCommand : DataPlaneCommand<MetricsSweepSettings>
{
    private const int SweepBatchCapacity = 512;

    protected override int Execute(
        CommandContext context,
        MetricsSweepSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var filter = MetricFilterDescriptor.CreateDefault();
        if (settings.NodeId.HasValue)
        {
            filter.TargetNodeId = settings.NodeId.Value;
        }

        var batch = new MetricRecord[SweepBatchCapacity];
        bool isInteractiveWatch = settings.Watch && !Console.IsOutputRedirected && !settings.Json;

        // 1. Interactive TUI Live Mode
        if (isInteractiveWatch)
        {
            return AnsiConsole
                .Live(new Text("Beginning cluster metric sweep..."))
                .AutoClear(false)
                .Start(liveContext =>
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        int swept = PerformSweep(obsContext, batch, in filter, settings);
                        var filteredRecords = FilterBatch(batch.AsSpan(0, swept), settings);

                        var table = BuildSweepTable(
                            filteredRecords,
                            obsContext.Schema,
                            settings.MutatedOnly,
                            settings.IntervalMs
                        );

                        liveContext.UpdateTarget(table);
                        Thread.Sleep(settings.IntervalMs);
                    }
                    return 0;
                });
        }

        // 2. Single-Shot or Headless Streaming Loop
        do
        {
            int swept = PerformSweep(obsContext, batch, in filter, settings);
            var filteredRecords = FilterBatch(batch.AsSpan(0, swept), settings);

            if (filteredRecords.Count > 0)
            {
                if (settings.Json)
                {
                    RenderJsonBatch(filteredRecords, obsContext.Schema);
                }
                else
                {
                    var table = BuildSweepTable(
                        filteredRecords,
                        obsContext.Schema,
                        settings.MutatedOnly,
                        settings.IntervalMs
                    );
                    AnsiConsole.Write(table);
                }
            }
            else if (!settings.Watch && !settings.Json)
            {
                AnsiConsole.MarkupLine(
                    "[dim]No matching active metric records captured during sweep pass.[/]"
                );
                return 0;
            }

            if (!settings.Watch)
                break;

            Thread.Sleep(settings.IntervalMs);
        } while (!cancellationToken.IsCancellationRequested);

        return 0;
    }

    private static int PerformSweep(
        ObservabilityContext obsContext,
        MetricRecord[] batch,
        in MetricFilterDescriptor filter,
        MetricsSweepSettings settings
    )
    {
        return settings.MutatedOnly
            ? obsContext.Session.SweepMutatedMetrics(batch.AsSpan(), in filter)
            : obsContext.Session.SweepAllMetrics(batch.AsSpan(), in filter);
    }

    private static List<MetricRecord> FilterBatch(
        ReadOnlySpan<MetricRecord> records,
        MetricsSweepSettings settings
    )
    {
        var result = new List<MetricRecord>(records.Length);

        for (int i = 0; i < records.Length; i++)
        {
            ref readonly var rec = ref records[i];

            // Ignore uninitialized or empty slots
            if (rec.MetricTypeId == 0 || rec.Frame.TimestampNs <= 0 || rec.Frame.PayloadSize == 0)
                continue;

            // In-memory filters for Highway and MetricTypeId
            if (settings.HighwayId.HasValue && rec.Frame.HighwayId != settings.HighwayId.Value)
                continue;

            if (settings.MetricTypeId.HasValue && rec.MetricTypeId != settings.MetricTypeId.Value)
                continue;

            result.Add(rec);
        }

        return result;
    }

    private static Table BuildSweepTable(
        List<MetricRecord> records,
        SchemaRepository? schema,
        bool mutatedOnly,
        int intervalMs
    )
    {
        var table = new Table().Border(TableBorder.None);

        string mode = mutatedOnly ? "[yellow]MUTATED[/]" : "[cyan]SNAPSHOT[/]";
        table.Title(
            new TableTitle(
                $"[bold aqua]METRIC SWEEP[/] [dim]•[/] Mode: {mode} [dim]•[/] Slots: [bold white]{records.Count}[/] [dim]• Interval: {intervalMs}ms[/]\n"
            )
        );

        table.AddColumn(new TableColumn("[bold]SENDER[/]").PadRight(2));
        table.AddColumn(new TableColumn("[bold]TYPE[/]").PadRight(2));
        table.AddColumn(new TableColumn("[bold]STRUCT[/]").PadRight(2));
        table.AddColumn(new TableColumn("[bold]AGE[/]").RightAligned().PadRight(3));
        table.AddColumn(new TableColumn("[bold]VITALS / DECODED PAYLOAD[/]"));

        if (records.Count == 0)
        {
            table.AddRow(
                "[dim]—[/]",
                "[dim]—[/]",
                "[dim]—[/]",
                "[dim]—[/]",
                "[dim]No active metric updates detected.[/]"
            );
            return table;
        }

        foreach (var rec in records)
        {
            ushort originNode = rec.Frame.NodeId != 0 ? rec.Frame.NodeId : rec.NodeId;
            byte highwayId = rec.Frame.HighwayId;

            string senderMarkup = $"[bold cyan]N{originNode:D2}[/]:[bold yellow]H{highwayId:D2}[/]";
            string typeMarkup = $"[dim]0x{rec.MetricTypeId:X4}[/]";
            string structName = $"0x{rec.MetricTypeId:X4}";
            string formattedFields = string.Empty;

            string ageStr = FormatMetricAge(rec.Frame.TimestampNs);

            MetricSnapshotFrame frame = rec.Frame;
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, 64);
            var payloadSpan = new ReadOnlySpan<byte>(&frame.Payload[0], payloadLen);

            if (
                schema != null
                && schema.TryGetMetric(rec.MetricTypeId, out var metricDef)
                && metricDef != null
            )
            {
                structName = metricDef.StructName ?? structName;

                if (
                    schema.TryUnpackMetricFields(rec.MetricTypeId, payloadSpan, out var fields)
                    && fields != null
                )
                {
                    formattedFields = string.Join(
                        "  ",
                        fields.Select(kvp =>
                            $"[silver]{Markup.Escape(kvp.Key)}:[/] {FormatFieldValue(kvp.Value)}"
                        )
                    );
                }
            }

            if (string.IsNullOrWhiteSpace(formattedFields))
            {
                formattedFields = $"[dim]{payloadLen}B raw binary payload[/]";
            }

            table.AddRow(
                senderMarkup,
                typeMarkup,
                $"[bold white]{Markup.Escape(structName)}[/]",
                $"[dim]{ageStr}[/]",
                formattedFields
            );
        }

        return table;
    }

    private static void RenderJsonBatch(List<MetricRecord> records, SchemaRepository? schema)
    {
        foreach (var rec in records)
        {
            string? structName = null;
            Dictionary<string, object>? unpackedFields = null;

            MetricSnapshotFrame frame = rec.Frame;
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, 64);
            var payloadSpan = new ReadOnlySpan<byte>(&frame.Payload[0], payloadLen);

            if (
                schema != null
                && schema.TryGetMetric(rec.MetricTypeId, out var metricDef)
                && metricDef != null
            )
            {
                structName = metricDef.StructName;
                schema.TryUnpackMetricFields(rec.MetricTypeId, payloadSpan, out unpackedFields);
            }

            var entry = new
            {
                nodeId = frame.NodeId != 0 ? frame.NodeId : rec.NodeId,
                highwayId = frame.HighwayId,
                hostEgressNodeId = rec.NodeId,
                metricTypeId = rec.MetricTypeId,
                structName,
                timestampNs = frame.TimestampNs,
                payloadSize = payloadLen,
                fields = unpackedFields,
            };

            AnsiConsole.WriteLine(JsonSerializer.Serialize(entry));
        }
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
            bool b => b ? "[green]true[/]" : "[red]false[/]",
            string str => $"[silver]\"{Markup.Escape(str)}\"[/]",
            _ => Markup.Escape(val.ToString() ?? string.Empty),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatMetricAge(long timestampNs)
    {
        if (timestampNs <= 0)
            return "never";

        long currentStopwatch = Stopwatch.GetTimestamp();

        // 1. Monotonic Stopwatch ticks
        if (
            timestampNs <= currentStopwatch
            && (currentStopwatch - timestampNs) < (Stopwatch.Frequency * 86400L)
        )
        {
            double elapsedSec = (double)(currentStopwatch - timestampNs) / Stopwatch.Frequency;
            return FormatSeconds(elapsedSec);
        }

        // 2. Monotonic or Unix nanoseconds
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
}
