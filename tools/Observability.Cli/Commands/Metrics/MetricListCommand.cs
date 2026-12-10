using System.Text.Json;
using Observability.Cli.Commands.Common;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed class MetricsListCommand : DataPlaneCommand<MetricsListSettings>
{
    protected override int Execute(
        CommandContext context,
        MetricsListSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        if (obsContext.Schema == null || obsContext.Schema.MetricsCount == 0)
        {
            if (settings.Json)
            {
                AnsiConsole.WriteLine("[]");
            }
            else
            {
                AnsiConsole.MarkupLine("[dim]No metrics defined in the loaded schema manifest.[/]");
            }
            return 1;
        }

        var allMetrics = obsContext.Schema.GetAllMetrics();

        // Apply optional pattern filtering across struct name and table name
        var metrics = allMetrics
            .Where(m =>
                string.IsNullOrWhiteSpace(settings.Filter)
                || (
                    m.StructName?.Contains(settings.Filter, StringComparison.OrdinalIgnoreCase)
                    ?? false
                )
                || (
                    m.TableName?.Contains(settings.Filter, StringComparison.OrdinalIgnoreCase)
                    ?? false
                )
                || m.MetricTypeId.ToString()
                    .Contains(settings.Filter, StringComparison.OrdinalIgnoreCase)
                || $"0x{m.MetricTypeId:X4}".Contains(
                    settings.Filter,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .OrderBy(m => m.MetricTypeId)
            .ToList();

        if (metrics.Count == 0)
        {
            if (settings.Json)
            {
                AnsiConsole.WriteLine("[]");
            }
            else
            {
                AnsiConsole.MarkupLine(
                    $"[dim]No metric schemas matched filter '[white]{Markup.Escape(settings.Filter!)}[/]'.[/]"
                );
            }
            return 0;
        }

        if (settings.Json)
        {
            var jsonPayload = metrics.Select(m => new
            {
                metricTypeId = m.MetricTypeId,
                typeHex = $"0x{m.MetricTypeId:X4}",
                structName = m.StructName,
                payloadSize = m.PayloadSize,
                fieldCount = m.Fields.Count,
                clickHouseTable = m.TableName,
                fields = m.Fields.Select(f => new { name = f.Name, type = f.TypeName }),
            });

            AnsiConsole.WriteLine(
                JsonSerializer.Serialize(
                    jsonPayload,
                    new JsonSerializerOptions { WriteIndented = true }
                )
            );
            return 0;
        }

        // Minimal, high-density terminal layout
        var table = new Table().Border(TableBorder.None);

        table.AddColumn(new TableColumn("[bold]TYPE[/]").PadRight(2));
        table.AddColumn(new TableColumn("[bold]STRUCT NAME[/]").PadRight(3));
        table.AddColumn(new TableColumn("[bold]SIZE[/]").RightAligned().PadRight(2));
        table.AddColumn(new TableColumn("[bold]FIELDS[/]").RightAligned().PadRight(3));
        table.AddColumn(new TableColumn("[bold]CLICKHOUSE TABLE[/]").PadRight(2));

        if (settings.Wide)
        {
            table.AddColumn(new TableColumn("[bold]FIELD SIGNATURES[/]"));
        }

        foreach (var m in metrics)
        {
            string typeMarkup = $"[bold aqua]0x{m.MetricTypeId:X4}[/] [dim]({m.MetricTypeId})[/]";
            string structMarkup = $"[bold white]{Markup.Escape(m.StructName ?? "Unknown")}[/]";

            // 64B boundary enforcement
            string sizeMarkup =
                m.PayloadSize > 64
                    ? $"[bold red]{m.PayloadSize}B[/]"
                    : $"[white]{m.PayloadSize}B[/]";

            string tableMarkup = !string.IsNullOrWhiteSpace(m.TableName)
                ? $"[cyan]{Markup.Escape(m.TableName)}[/]"
                : "[dim]—[/]";

            if (settings.Wide)
            {
                string fieldsSignature = string.Join(
                    "  ",
                    m.Fields.Select(f =>
                        $"[silver]{Markup.Escape(f.Name)}:[/][cyan]{Markup.Escape(f.TypeName)}[/]"
                    )
                );

                if (string.IsNullOrWhiteSpace(fieldsSignature))
                {
                    fieldsSignature = "[dim]none[/]";
                }

                table.AddRow(
                    typeMarkup,
                    structMarkup,
                    sizeMarkup,
                    $"[white]{m.Fields.Count}[/]",
                    tableMarkup,
                    fieldsSignature
                );
            }
            else
            {
                table.AddRow(
                    typeMarkup,
                    structMarkup,
                    sizeMarkup,
                    $"[white]{m.Fields.Count}[/]",
                    tableMarkup
                );
            }
        }

        AnsiConsole.Write(table);
        return 0;
    }
}
