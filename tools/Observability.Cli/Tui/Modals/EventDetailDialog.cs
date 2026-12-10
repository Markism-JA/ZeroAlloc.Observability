using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.State;
using Observability.Core;
using Observability.Core.Events;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class EventDetailDialog : Dialog
{
    private readonly CockpitTuiState? _state;
    private readonly EventEnvelope _env;

    public EventDetailDialog(ObservabilityContext obsContext, in EventEnvelope env)
        : this(obsContext, null, in env)
    {
    }

    public EventDetailDialog(ObservabilityContext obsContext, CockpitTuiState? state, in EventEnvelope env)
    {
        _state = state;
        _env = env;

        Title = $"Event Envelope Inspector — TID {env.TemplateId} (0x{env.TemplateId:X8})";
        Width = Dim.Percent(78);
        Height = Dim.Percent(74);
        SetScheme(CockpitTheme.ModalScheme);

        string methodName = $"TID:{env.TemplateId}";
        string formattedMsg = $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";

        if (obsContext.Schema != null && obsContext.Schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
        {
            methodName = evtDef.MethodName ?? methodName;
            formattedMsg = obsContext.Schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1) ?? formattedMsg;
        }

        string ts = FormatTimestamp(env.TimestampNs);
        var level = (DiagnosticLevel)env.Level;

        var detailsFrame = new FrameView
        {
            Title = " ● 32-Byte Unmanaged EventEnvelope & Register Payload ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill() - 2
        };
        detailsFrame.SetScheme(CockpitTheme.FocusedPaneScheme);

        var detailsLabel = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 1,
            Height = Dim.Fill(),
            Text = $"Timestamp (UTC):   {ts}\n" +
                   $"Timestamp (Raw):   {env.TimestampNs:N0} ns\n" +
                   $"Origin Node:       N{env.NodeId:D2}\n" +
                   $"Execution Lane:    H{env.HighwayId:D2}\n" +
                   $"Severity Level:    {level} ({(byte)level})\n" +
                   $"Template ID:       {env.TemplateId} (0x{env.TemplateId:X8})\n" +
                   $"Method Name:       {methodName}\n" +
                   $"────────────────────────────────────────────────────────────\n" +
                   $"Decoded Message:\n  {formattedMsg}\n" +
                   $"────────────────────────────────────────────────────────────\n" +
                   $"Arg0 (Register 0): 0x{env.Arg0:X16}  ({env.Arg0:N0})\n" +
                   $"Arg1 (Register 1): 0x{env.Arg1:X16}  ({env.Arg1:N0})\n" +
                   $"────────────────────────────────────────────────────────────\n" +
                   $"Quick Actions:     [t] Filter by Template ID   │   [n] Isolate Node N{env.NodeId:D2}   │   [Esc/q] Close"
        };
        detailsFrame.Add(detailsLabel);

        var closeBtn = new Button
        {
            Text = "Close (Esc)",
            X = Pos.Center(),
            Y = Pos.Bottom(detailsFrame),
            ShadowStyle = ShadowStyles.None
        };
        closeBtn.Accepting += (s, e) => RequestStop();

        Add(detailsFrame, closeBtn);
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q || key == Key.Enter)
        {
            RequestStop();
            return true;
        }

        if (key == Key.T && _state != null)
        {
            _state.FilterTemplateId = _state.FilterTemplateId == _env.TemplateId ? 0u : _env.TemplateId;
            RequestStop();
            return true;
        }

        if (key == Key.N && _state != null)
        {
            _state.IsolatedNodeId = _state.IsolatedNodeId == _env.NodeId ? null : _env.NodeId;
            RequestStop();
            return true;
        }

        return base.OnKeyDown(key);
    }

    private static string FormatTimestamp(long timestampNs)
    {
        if (timestampNs <= 0) return "0000-00-00T00:00:00.000000Z";
        long unixTicks = timestampNs / 100;
        long totalTicks = unixTicks > 500_000_000_000_000_000L ? unixTicks : DateTime.UnixEpoch.Ticks + unixTicks;
        if (totalTicks < DateTimeOffset.MinValue.Ticks || totalTicks > DateTimeOffset.MaxValue.Ticks)
            return $"{timestampNs}";
        return new DateTimeOffset(totalTicks, TimeSpan.Zero).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
    }
}
