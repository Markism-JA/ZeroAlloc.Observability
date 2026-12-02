using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.State;
using Observability.Core.Metrics;
using Observability.TelemetryManifest.Schema.Decoding;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class MetricDetailDialog : Dialog
{
    public CockpitTableView FieldsTable { get; }

    public MetricDetailDialog(ObservabilityContext obsContext, MetricSlotModel slot)
    {
        Title = $"Metric Frame Inspector — {slot.StructName} (0x{slot.MetricTypeId:X8})";
        Width = Dim.Percent(80);
        Height = Dim.Percent(80);
        SetScheme(CockpitTheme.ModalScheme);

        var headerFrame = new FrameView
        {
            Title = "  Double-Buffered Seqlock Slot Header  ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 6,
            CanFocus = false
        };
        headerFrame.SetScheme(CockpitTheme.UnfocusedPaneScheme);

        var headerLabel = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 1,
            Height = Dim.Fill(),
            CanFocus = false,
            Text = $"Struct Name:      {slot.StructName}\n" +
                   $"Type ID:          0x{slot.MetricTypeId:X8} ({slot.MetricTypeId})\n" +
                   $"ClickHouse Table: {slot.ClickHouseTable}\n" +
                   $"Origin Node:      N{slot.OriginNodeId:D2}  |  Highway: H{slot.HighwayId:D2}  |  Payload Size: {slot.SnapshotFrame.PayloadSize}B"
        };
        headerFrame.Add(headerLabel);

        var fieldsFrame = new FrameView
        {
            Title = " ● Decoded 64-Byte Schema Payload Fields · ACTIVE ",
            X = 0,
            Y = Pos.Bottom(headerFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill() - 2,
            CanFocus = true
        };
        fieldsFrame.SetScheme(CockpitTheme.FocusedPaneScheme);

        FieldsTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        var dt = new DataTable();
        dt.Columns.Add("FIELD NAME");
        dt.Columns.Add("TYPE");
        dt.Columns.Add("OFFSET");
        dt.Columns.Add("VALUE");

        if (obsContext.Schema != null && obsContext.Schema.TryGetMetric(slot.MetricTypeId, out var metricDef) && metricDef != null)
        {
            var frame = slot.SnapshotFrame;
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, MetricSnapshotFrame.MaxPayloadSize);
            unsafe
            {
                var span = new ReadOnlySpan<byte>(&frame.Payload[0], payloadLen);
                foreach (var f in metricDef.Fields)
                {
                    var val = MetricPayloadDecoder.DecodeField(span, f);
                    dt.Rows.Add(f.Name, f.TypeName, $"0x{f.ByteOffset:X2}", val?.ToString() ?? "<null>");
                }
            }
        }
        else
        {
            dt.Rows.Add("ActiveValue", "Float64", "0x00", slot.ActiveValue.ToString("N2"));
            dt.Rows.Add("DeltaPerSec", "Float64", "0x08", $"{slot.DeltaPerSec:F2}/s");
        }

        FieldsTable.Table = new DataTableSource(dt);
        fieldsFrame.Add(FieldsTable);

        var closeBtn = new Button
        {
            Text = "Close (Esc)",
            X = Pos.Center(),
            Y = Pos.Bottom(fieldsFrame),
            ShadowStyle = ShadowStyles.None
        };
        closeBtn.Accepting += (s, e) => RequestStop();

        Add(headerFrame, fieldsFrame, closeBtn);
        FieldsTable.SetFocus();
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q)
        {
            RequestStop();
            return true;
        }

        if (TuiNavigationHelper.HandleVimTableKeys(FieldsTable, key))
        {
            return true;
        }

        return base.OnKeyDown(key);
    }
}
