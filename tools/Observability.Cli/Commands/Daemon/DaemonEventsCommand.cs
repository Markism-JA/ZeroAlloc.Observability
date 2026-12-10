using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Core.Egress;
using Observability.Reader.Filtering;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Daemon;

public sealed class DaemonEventsSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    public ushort? NodeId { get; init; }

    [CommandOption("-d|--driver <driverId>")]
    public ushort? DriverId { get; init; }

    [CommandOption("-e|--errors")]
    public bool ErrorsOnly { get; init; }

    [CommandOption("--min-failures <number>")]
    public int MinFailures { get; init; } = 0;

    [CommandOption("-f|--follow")]
    public bool Follow { get; init; }

    [CommandOption("--poll-interval <ms>")]
    public int PollIntervalMs { get; init; } = 10;

    [CommandOption("-j|--json")]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}

public sealed unsafe class DaemonEventsCommand : DataPlaneCommand<DaemonEventsSettings>
{
    private const int BatchSize = 64;

    protected override int Execute(
        CommandContext context,
        DaemonEventsSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        Span<ushort> scratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int nodeCount = obsContext.Session.GetActiveNodeIds(scratch);

        if (nodeCount == 0)
        {
            if (settings.Json)
                Console.WriteLine("[]");
            else
                AnsiConsole.MarkupLine(
                    "[yellow]No active observability nodes discovered in shared memory.[/]"
                );
            return 1;
        }

        ushort[] activeNodes = scratch[..nodeCount].ToArray();
        Span<DaemonDiagnosticEvent> batch = stackalloc DaemonDiagnosticEvent[BatchSize];
        var filter = DaemonEventFilterDescriptor.CreateDefault();
        if (settings.DriverId.HasValue) filter.TargetDriverId = settings.DriverId.Value;
        if (settings.ErrorsOnly) filter.OnlyErrors = true;
        if (settings.MinFailures > 0) filter.MinConsecutiveFailures = (uint)settings.MinFailures;

        bool isPipedOrJson = Console.IsOutputRedirected || settings.Json;

        if (!isPipedOrJson)
        {
            string mode = settings.Follow ? "Streaming live" : "Draining";
            Console.Error.WriteLine(
                $"\u001b[90m{mode} daemon diagnostic events (DEVT)... (Ctrl+C to stop)\u001b[0m"
            );
        }

        do
        {
            bool readAny = false;

            foreach (ushort nodeId in activeNodes)
            {
                if (settings.NodeId.HasValue && nodeId != settings.NodeId.Value)
                    continue;

                int read = obsContext.Session.ReadDaemonEvents(
                    nodeId,
                    batch,
                    in filter,
                    out long dropped
                );

                if (dropped > 0)
                {
                    Console.Error.WriteLine(
                        $"\u001b[33m[WARN] Node {nodeId:D4} DEVT overrun: {dropped:N0} diagnostic events overwritten.\u001b[0m"
                    );
                }

                if (read > 0)
                {
                    readAny = true;
                    for (int i = 0; i < read; i++)
                    {
                        RenderDaemonEvent(nodeId, in batch[i], settings.Json);
                    }
                }
            }

            if (!settings.Follow)
                break;

            if (!readAny)
            {
                Thread.Sleep(settings.PollIntervalMs);
            }
        } while (!cancellationToken.IsCancellationRequested);

        return 0;
    }

    private static void RenderDaemonEvent(ushort nodeId, in DaemonDiagnosticEvent evt, bool json)
    {
        string tag = ExtractMessageTag(in evt);

        if (json)
        {
            Console.WriteLine(
                JsonSerializer.Serialize(
                    new
                    {
                        nodeId,
                        timestampTicks = evt.TimestampTicks,
                        currentEpoch = evt.CurrentEpoch,
                        kind = evt.Kind.ToString(),
                        driverId = evt.DriverId,
                        consecutiveFailures = evt.ConsecutiveFailures,
                        lastErrorCode = evt.LastErrorCode,
                        contextData = evt.ContextData,
                        messageTag = tag,
                    }
                )
            );
            return;
        }

        string ageStr = TelemetryTimeFormatter.FormatHeartbeat(evt.TimestampTicks);

        string kindColor =
            evt.ConsecutiveFailures > 0 || evt.LastErrorCode != 0
                ? "\u001b[31m" // Red
                : "\u001b[35m"; // Magenta

        string failureNotice =
            evt.ConsecutiveFailures > 0
                ? $" \u001b[31m(Failures: {evt.ConsecutiveFailures}, ErrCode: {evt.LastErrorCode})\u001b[0m"
                : "";

        Console.WriteLine(
            $"[dim]{ageStr, -9}[/] \u001b[90m[\u001b[0mNODE:{nodeId:D4}\u001b[90m]\u001b[0m {kindColor}[{evt.Kind, -18}]\u001b[0m Epoch:{evt.CurrentEpoch} Driver:{evt.DriverId} Tag:\u001b[36m\"{tag}\"\u001b[0m Ctx:0x{evt.ContextData:X8}{failureNotice}"
        );
    }

    private static string ExtractMessageTag(in DaemonDiagnosticEvent evt)
    {
        fixed (byte* ptr = evt.MessageTag)
        {
            var span = new ReadOnlySpan<byte>(ptr, 32);
            int nullTermIndex = span.IndexOf((byte)0);
            if (nullTermIndex >= 0)
            {
                span = span[..nullTermIndex];
            }
            return Encoding.UTF8.GetString(span);
        }
    }
}
