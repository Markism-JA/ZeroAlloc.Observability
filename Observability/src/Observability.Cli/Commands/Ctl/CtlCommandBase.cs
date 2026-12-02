using System.Net.Sockets;
using System.Text.Json;
using Observability.Cli.Configuration;
using Observability.Control.Client;
using Observability.Core;
using Observability.Core.Control;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public abstract class CtlCommandBase<TSettings> : AsyncCommand<TSettings>
    where TSettings : CtlBaseSettings
{
    protected static DiagnosticControlClient CreateClient(CtlBaseSettings settings, ushort nodeId)
    {
        string socketPath = CliSocketResolver.ResolveClientSocket(nodeId, settings.Scope, settings.SocketPath);
        return DiagnosticControlClient.CreateUds(socketPath);
    }

    protected static bool TryParseLevel(string levelStr, out DiagnosticLevel level)
    {
        if (byte.TryParse(levelStr, out byte num))
        {
            if (num <= (byte)DiagnosticLevel.Trace)
            {
                level = (DiagnosticLevel)num;
                return true;
            }

            level = DiagnosticLevel.Off;
            return false;
        }

        if (Enum.TryParse<DiagnosticLevel>(levelStr, ignoreCase: true, out var parsed) && Enum.IsDefined(typeof(DiagnosticLevel), parsed))
        {
            level = parsed;
            return true;
        }

        if (string.Equals(levelStr, "Warn", StringComparison.OrdinalIgnoreCase))
        {
            level = DiagnosticLevel.Warning;
            return true;
        }

        level = DiagnosticLevel.Off;
        return false;
    }

    protected static string GetStatusDescription(sbyte statusCode) =>
        statusCode switch
        {
            DiagnosticStatusCode.Ok => "Ok",
            DiagnosticStatusCode.OkNoOp => "OkNoOp (state already active)",
            DiagnosticStatusCode.OkQueued => "OkQueued (asynchronously queued)",
            DiagnosticStatusCode.UnknownError => "UnknownError - Unspecified failure",
            DiagnosticStatusCode.InvalidMagic => "InvalidMagic - Corrupted wire frame magic",
            DiagnosticStatusCode.AbiVersionMismatch => "AbiVersionMismatch - Incompatible wire protocol version",
            DiagnosticStatusCode.TargetNodeMismatch => "TargetNodeMismatch - Frame routed to wrong node ID",
            DiagnosticStatusCode.SubsystemNotFound => "SubsystemNotFound - Target subsystem slot inactive",
            DiagnosticStatusCode.UnknownOpcode => "UnknownOpcode - Opcode not recognized",
            DiagnosticStatusCode.MalformedPayload => "MalformedPayload - Incorrect length or alignment",
            DiagnosticStatusCode.PreconditionFailed => "PreconditionFailed - Subsystem not ready",
            DiagnosticStatusCode.HighwayOutOfRange => "HighwayOutOfRange - Target highway ID exceeds node configured ring capacity",
            DiagnosticStatusCode.InvalidLevel => "InvalidLevel - Severity level out of bounds",
            _ => $"StatusCode: {statusCode}",
        };

    protected static void RenderAck(
        ushort nodeId,
        string operation,
        in DiagnosticAckWireFrame ack,
        bool isJson
    )
    {
        bool isSuccess = ack.StatusCode >= 0;

        if (isJson)
        {
            var json = new
            {
                success = isSuccess,
                nodeId,
                respondingNodeId = ack.RespondingNodeId,
                correlationId = ack.CorrelationId,
                opCode = ack.OpCode,
                statusCode = ack.StatusCode,
                statusText = GetStatusDescription(ack.StatusCode),
                activeLevel = ((DiagnosticLevel)ack.ActiveLevel).ToString(),
                activeLevelValue = ack.ActiveLevel,
                hasOverrides = ack.HasOverrides != 0
            };
            Console.WriteLine(JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        if (isSuccess)
        {
            string overridesBadge = ack.HasOverrides != 0 ? " [yellow](Overrides Active)[/]" : string.Empty;
            AnsiConsole.MarkupLine(
                $"[green]OK:[/] Node [bold cyan]{ack.RespondingNodeId}[/] {operation} " +
                $"(ActiveLevel: [bold white]{(DiagnosticLevel)ack.ActiveLevel}[/]{overridesBadge})"
            );
        }
        else
        {
            AnsiConsole.MarkupLine(
                $"[bold red]ERROR ({ack.StatusCode}):[/] {GetStatusDescription(ack.StatusCode)}"
            );
        }
    }

    protected static int HandleConnectionException(Exception ex, ushort nodeId, bool isJson)
    {
        string message = ex switch
        {
            SocketException se => $"Could not connect to node {nodeId} control socket ({se.SocketErrorCode})",
            FileNotFoundException => $"Unix domain socket for node {nodeId} not found. Is the node running?",
            TimeoutException => $"RPC timeout awaiting ACK from node {nodeId}.",
            _ => ex.Message
        };

        if (isJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { success = false, error = message }));
        }
        else
        {
            AnsiConsole.MarkupLine($"[bold red]Connection Error:[/] {message}");
        }

        return 2;
    }
}
