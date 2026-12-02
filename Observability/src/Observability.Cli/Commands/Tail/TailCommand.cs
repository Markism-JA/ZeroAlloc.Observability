using System.Runtime.CompilerServices;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Core;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Tail;

public sealed unsafe class TailCommand : DataPlaneCommand<TailSettings>
{
    private const int BatchCapacity = 128;
    private const int EventColumnWidth = 20;

    protected override int Execute(
        CommandContext context,
        TailSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        // 1. Compile Tier 1 Hardware Filter
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.TargetNodeId = settings.NodeId ?? 0xFFFF;
        tier1.TargetHighwayId = settings.HighwayId ?? 0xFF;

        if (settings.MinLevel != DiagnosticLevel.Off && settings.MinLevel != DiagnosticLevel.Trace)
        {
            tier1.MinLevel = settings.MinLevel;
        }

        if (
            settings.MaxLevel != DiagnosticLevel.Off
            && settings.MaxLevel != DiagnosticLevel.Critical
            && settings.MaxLevel != default
        )
        {
            tier1.MaxLevel = settings.MaxLevel;
        }

        if (settings.TemplateId.HasValue)
        {
            tier1.SingleTemplateId = settings.TemplateId.Value;
        }
        else if (!string.IsNullOrEmpty(settings.EventName))
        {
            if (
                obsContext.Schema != null
                && obsContext.Schema.TryGetEventByName(settings.EventName, out var eventDef)
            )
            {
                tier1.SingleTemplateId = eventDef!.TemplateId;
            }
            else
            {
                Console.Error.WriteLine(
                    $"\u001b[31mError:\u001b[0m Event '{settings.EventName}' was not found in the loaded schema."
                );
                return 2;
            }
        }

        tier1.InvertMatch = settings.InvertMatch;

        if (!string.IsNullOrEmpty(settings.Arg0Mask))
        {
            tier1.Arg0Bitmask = ParseHex(settings.Arg0Mask);
            tier1.Arg0Expected = ParseHex(settings.Arg0Expected);
        }
        if (!string.IsNullOrEmpty(settings.Arg1Mask))
        {
            tier1.Arg1Bitmask = ParseHex(settings.Arg1Mask);
            tier1.Arg1Expected = ParseHex(settings.Arg1Expected);
        }

        // 2. Compile Tier 2 Semantic Grep Filter
        EventSemanticGrepDescriptor tier2 = string.IsNullOrEmpty(settings.Grep)
            ? default
            : new EventSemanticGrepDescriptor(
                settings.Grep.AsSpan(),
                settings.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal,
                settings.InvertMatch
            );

        delegate* <uint, ulong, ulong, char*, int, int> formatterPtr =
            &DefaultEventFormatter.Format;

        // 3. Pre-allocate buffers matching runtime heap layout
        var transitions = new NodeTransition[obsContext.Session.MaxNodes];
        var batch = new EventEnvelope[BatchCapacity];
        var activeNodesScratch = new ushort[obsContext.Session.MaxNodes];

        obsContext.Session.PollTopology(transitions.AsSpan());

        bool isPipedOrJson = Console.IsOutputRedirected || settings.IsJsonOutput;
        bool useColors = !settings.NoColor && !Console.IsOutputRedirected && !isPipedOrJson;
        int topologyTickCounter = 0;
        int emittedCount = 0;
        int maxCount = settings.Count ?? int.MaxValue;
        int sleepMs = settings.PollIntervalMs > 0 ? settings.PollIntervalMs : 10;

        int nodeCount = obsContext.Session.GetActiveNodeIds(activeNodesScratch.AsSpan());

        if (!isPipedOrJson)
        {
            string countMsg = settings.Count.HasValue ? $" (limit: {settings.Count})" : "";
            if (nodeCount > 0)
            {
                Console.Error.WriteLine(
                    $"\u001b[90mStreaming live events from {nodeCount} active node(s){countMsg}. Press Ctrl+C to stop.\u001b[0m"
                );
            }
            else
            {
                Console.Error.WriteLine(
                    $"\u001b[33mWarning: No active nodes discovered. Waiting for producers{countMsg}...\u001b[0m"
                );
            }
        }

        // 4. Polling Event Stream Loop
        while (!cancellationToken.IsCancellationRequested && emittedCount < maxCount)
        {
            if (++topologyTickCounter >= 10)
            {
                topologyTickCounter = 0;
                obsContext.Session.PollTopology(transitions.AsSpan());
            }

            int read = obsContext.Session.ReadMergedEvents(
                batch.AsSpan(),
                in tier1,
                in tier2,
                formatterPtr,
                out long droppedFrames
            );

            if (droppedFrames > 0)
            {
                Console.Error.WriteLine(
                    $"\u001b[33m[WARN]\u001b[0m Data-plane overrun: {droppedFrames:N0} frames overwritten by fast producers."
                );
            }

            if (read > 0)
            {
                for (int i = 0; i < read && emittedCount < maxCount; i++)
                {
                    ref readonly var env = ref batch[i];
                    emittedCount++;

                    if (settings.IsJsonOutput)
                    {
                        RenderJson(in env, obsContext.Schema);
                    }
                    else if (
                        string.Equals(
                            settings.Output,
                            "raw",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        RenderRaw(in env);
                    }
                    else if (
                        string.Equals(
                            settings.Output,
                            "compact",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        RenderCompact(in env, obsContext.Schema, useColors);
                    }
                    else
                    {
                        RenderText(in env, obsContext.Schema, useColors);
                    }
                }
            }
            else
            {
                Thread.Sleep(sleepMs);
            }
        }

        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderText(in EventEnvelope env, SchemaRepository? schema, bool useColors)
    {
        string ts = FormatTimestamp(env.TimestampNs);
        var (levelTag, color) = GetLevelDisplay((DiagnosticLevel)env.Level);

        string eventName;
        string message;

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
        {
            eventName = evtDef.MethodName ?? $"TID:{env.TemplateId}";
            message =
                schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1)
                ?? $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }
        else
        {
            eventName = $"TID:{env.TemplateId:D5}";
            message = $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }

        if (eventName.Length > EventColumnWidth)
        {
            eventName = string.Concat(eventName.AsSpan(0, EventColumnWidth - 3), "...");
        }

        if (useColors)
        {
            Console.WriteLine(
                $"\u001b[90m{ts}\u001b[0m  \u001b[36mN{env.NodeId:D2}\u001b[0m:\u001b[33mH{env.HighwayId:D2}\u001b[0m  {color}[{levelTag}]\u001b[0m  \u001b[1;37m[{eventName, -20}]\u001b[0m  {message}"
            );
        }
        else
        {
            Console.WriteLine(
                $"{ts}  N{env.NodeId:D2}:H{env.HighwayId:D2}  [{levelTag}]  [{eventName, -20}]  {message}"
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderCompact(
        in EventEnvelope env,
        SchemaRepository? schema,
        bool useColors
    )
    {
        string levelChar = ((DiagnosticLevel)env.Level).ToString()[..1].ToUpperInvariant();
        var (_, color) = GetLevelDisplay((DiagnosticLevel)env.Level);

        string name =
            schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null
                ? evtDef.MethodName ?? env.TemplateId.ToString()
                : env.TemplateId.ToString();

        if (name.Length > EventColumnWidth)
        {
            name = string.Concat(name.AsSpan(0, EventColumnWidth - 3), "...");
        }

        if (useColors)
        {
            Console.WriteLine(
                $"{env.TimestampNs, -19}  \u001b[36mN{env.NodeId:D2}\u001b[0m:\u001b[33mH{env.HighwayId:D2}\u001b[0m  {color}{levelChar}\u001b[0m  \u001b[1;37m{name, -20}\u001b[0m  0x{env.Arg0:X16} 0x{env.Arg1:X16}"
            );
        }
        else
        {
            Console.WriteLine(
                $"{env.TimestampNs, -19}  N{env.NodeId:D2}:H{env.HighwayId:D2}  {levelChar}  {name, -20}  0x{env.Arg0:X16} 0x{env.Arg1:X16}"
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderJson(in EventEnvelope env, SchemaRepository? schema)
    {
        string? eventName = null;
        Dictionary<string, object>? fields = null;

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef))
        {
            eventName = evtDef?.MethodName;
            schema.TryUnpackEventFields(env.TemplateId, env.Arg0, env.Arg1, out fields);
        }

        var record = new
        {
            timestampNs = env.TimestampNs,
            nodeId = env.NodeId,
            highwayId = env.HighwayId,
            level = ((DiagnosticLevel)env.Level).ToString(),
            templateId = env.TemplateId,
            @event = eventName,
            fields,
            arg0 = env.Arg0,
            arg1 = env.Arg1,
        };

        Console.WriteLine(JsonSerializer.Serialize(record));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatTimestamp(long timestampNs)
    {
        if (timestampNs <= 0)
            return "0000-00-00T00:00:00.000000Z";

        long unixTicks = timestampNs / 100;
        long totalTicks =
            unixTicks > 500_000_000_000_000_000L ? unixTicks : DateTime.UnixEpoch.Ticks + unixTicks;

        if (
            totalTicks < DateTimeOffset.MinValue.Ticks
            || totalTicks > DateTimeOffset.MaxValue.Ticks
        )
            return $"{timestampNs, -27}";

        var dto = new DateTimeOffset(totalTicks, TimeSpan.Zero);
        return dto.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (string Label, string AnsiColor) GetLevelDisplay(DiagnosticLevel level) =>
        level switch
        {
            DiagnosticLevel.Critical => ("CRIT ", "\u001b[1;35m"),
            DiagnosticLevel.Error => ("ERROR", "\u001b[1;31m"),
            DiagnosticLevel.Warning => ("WARN ", "\u001b[1;33m"),
            DiagnosticLevel.Info => ("INFO ", "\u001b[32m"),
            DiagnosticLevel.Debug => ("DEBUG", "\u001b[34m"),
            DiagnosticLevel.Trace => ("TRACE", "\u001b[90m"),
            _ => ("UNKN ", "\u001b[0m"),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderRaw(in EventEnvelope env)
    {
        Console.WriteLine(
            $"{env.TimestampNs} {env.NodeId} {env.HighwayId} {env.Level} {env.TemplateId} 0x{env.Arg0:X16} 0x{env.Arg1:X16}"
        );
    }

    private static ulong ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return 0;
        string clean = hex.Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean[2..];
        return ulong.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong val) ? val : 0;
    }
}
