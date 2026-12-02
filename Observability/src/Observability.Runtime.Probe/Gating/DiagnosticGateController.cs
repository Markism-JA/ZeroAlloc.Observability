using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Control;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Runtime.Probe.Sinks;

namespace Observability.Runtime.Probe.Gating;

/// <summary>
/// Coordinator for <see cref="DiagnosticGate"/> state mutations and sink dispatches.
/// Pure unmanaged blittable struct suitable for unmanaged staging memory and C-ABI callbacks.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly unsafe struct DiagnosticGateController
{
    public ushort NodeId { get; }
    public DiagnosticGate* Gate { get; }

    private readonly NativeOutOfBandProbeContext _oob;
    private readonly UnmanagedGateSink _sink;
    private readonly UnmanagedGateResponseSink _responseSink;
    private readonly byte _hasTelemetry;
    private readonly byte _pad0 = 0;
    private readonly ushort _pad1 = 0;
    private readonly uint _pad2 = 0;

    /// <summary>
    /// Constructs a controller bound to native out-of-band self-telemetry and dispatch sinks.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DiagnosticGateController(
        ushort nodeId,
        DiagnosticGate* gate,
        in NativeOutOfBandProbeContext oob,
        UnmanagedGateSink sink,
        UnmanagedGateResponseSink responseSink
    )
    {
        NodeId = nodeId;
        Gate = gate;
        _oob = oob;
        _sink = sink;
        _responseSink = responseSink;
        _hasTelemetry = oob.IsBound ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// Constructs a controller bound to managed out-of-band self-telemetry and dispatch sinks.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DiagnosticGateController(
        ushort nodeId,
        DiagnosticGate* gate,
        in OutOfBandProbeContext? oob,
        UnmanagedGateSink sink,
        UnmanagedGateResponseSink responseSink
    )
        : this(nodeId, gate, oob != null ? oob.Native : default, sink, responseSink) { }

    /// <summary>
    /// Overload for isolated test harnesses or configurations operating without out-of-band telemetry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DiagnosticGateController(
        ushort nodeId,
        DiagnosticGate* gate,
        UnmanagedGateSink sink,
        UnmanagedGateResponseSink responseSink
    )
        : this(nodeId, gate, default(NativeOutOfBandProbeContext), sink, responseSink) { }

    #region Inbound Actuation (Transport Bridge -> Controller -> Response Sink)

    /// <summary>
    /// Executes an inbound wire command, mutates gate state,
    /// notifies local observers, and emits a synchronous ACK along the return token.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void IngestGateCommand(DiagnosticGateCommandWireFrame* cmd, ushort returnRouteToken)
    {
        if (cmd->TargetNodeId != NodeId && cmd->TargetNodeId != ushort.MaxValue)
        {
            SendAck(
                returnRouteToken,
                cmd->CorrelationId,
                cmd->Opcode,
                DiagnosticStatusCode.TargetNodeMismatch
            );
            return;
        }

        sbyte status = DiagnosticStatusCode.Ok;

        switch (cmd->Opcode)
        {
            case DiagnosticGateWireOpcode.SetGlobalLevel:
                if (!IsValidDiagnosticLevel(cmd->Level))
                {
                    status = DiagnosticStatusCode.InvalidLevel;
                    break;
                }

                if (Gate->GlobalLevel == cmd->Level)
                {
                    status = DiagnosticStatusCode.OkNoOp;
                    break;
                }

                SetGlobalLevel((DiagnosticLevel)cmd->Level);
                break;

            case DiagnosticGateWireOpcode.SetHighwayLevel:
                if (cmd->HighwayId >= 62)
                {
                    status = DiagnosticStatusCode.HighwayOutOfRange;
                    break;
                }

                if (!IsValidDiagnosticLevel(cmd->Level))
                {
                    status = DiagnosticStatusCode.InvalidLevel;
                    break;
                }

                if (Gate->HighwayLevels[cmd->HighwayId] == cmd->Level)
                {
                    status = DiagnosticStatusCode.OkNoOp;
                    break;
                }

                SetHighwayLevel(cmd->HighwayId, (DiagnosticLevel)cmd->Level);
                break;

            case DiagnosticGateWireOpcode.ClearOverrides:
                if (Gate->HasOverrides == 0)
                {
                    status = DiagnosticStatusCode.OkNoOp;
                    break;
                }

                ClearOverrides();
                break;

            case DiagnosticGateWireOpcode.QueryState:
                status = DiagnosticStatusCode.OkNoOp;
                break;

            default:
                status = DiagnosticStatusCode.UnknownOpcode;
                break;
        }

        SendAck(returnRouteToken, cmd->CorrelationId, cmd->Opcode, status);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SendAck(ushort returnRouteToken, uint correlationId, byte opcode, sbyte statusCode)
    {
        var ack = new DiagnosticAckWireFrame
        {
            CorrelationId = correlationId,
            StatusCode = statusCode,
            OpCode = opcode,
            ActiveLevel = Gate->GlobalLevel,
            HasOverrides = Gate->HasOverrides,
            RespondingNodeId = NodeId,
        };

        _responseSink.EmitAck(returnRouteToken, in ack);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidDiagnosticLevel(byte level) =>
        level <= (byte)DiagnosticLevel.Trace;

    #endregion

    #region Internal Mutations & Local Observer Dispatch

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetGlobalLevel(DiagnosticLevel level)
    {
        byte oldLevel = Gate->GlobalLevel;
        Gate->SetGlobalLevel(level);

        if (_hasTelemetry != 0)
        {
            ProbeTelemetryEvents.TryGateLevelChanged(
                in _oob,
                NodeId,
                DiagnosticGate.OutOfBandHighway,
                oldLevel,
                (byte)level
            );
        }

        if (_sink.OnGlobalChanged != null)
        {
            _sink.OnGlobalChanged(NodeId, level, _sink.Context);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetHighwayLevel(byte highwayId, DiagnosticLevel level)
    {
        if (highwayId < 62)
        {
            byte oldLevel =
                Gate->HighwayLevels[highwayId] != 0
                    ? Gate->HighwayLevels[highwayId]
                    : Gate->GlobalLevel;

            Gate->SetHighwayLevel(highwayId, level);

            if (_hasTelemetry != 0)
            {
                ProbeTelemetryEvents.TryGateLevelChanged(
                    in _oob,
                    NodeId,
                    highwayId,
                    oldLevel,
                    (byte)level
                );
            }

            if (_sink.OnHighwayChanged != null)
            {
                _sink.OnHighwayChanged(NodeId, highwayId, level, _sink.Context);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearOverrides()
    {
        Gate->ClearOverrides();

        if (_hasTelemetry != 0)
        {
            ProbeTelemetryEvents.TryGateLevelChanged(
                in _oob,
                NodeId,
                DiagnosticGate.OutOfBandHighway,
                0,
                Gate->GlobalLevel
            );
        }

        if (_sink.OnOverridesCleared != null)
        {
            _sink.OnOverridesCleared(NodeId, _sink.Context);
        }
    }

    #endregion
}
