using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.State;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class DriverDetailDialog : Dialog
{
    public CockpitTableView RegistersTable { get; }

    public DriverDetailDialog(ObservabilityContext obsContext, DriverSummaryModel drv)
    {
        Title = $"Driver Inspector — {drv.DriverName} (Node N{drv.NodeId:D2}, Slot #{drv.DriverId})";
        Width = Dim.Percent(80);
        Height = Dim.Percent(75);
        SetScheme(CockpitTheme.ModalScheme);

        obsContext.Drivers.TryGetDriver(drv.DriverTypeId, out var manifestDef);

        var headerFrame = new FrameView
        {
            Title = "  Egress Driver Seqlock Snapshot (DRVM)  ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 7,
            CanFocus = false
        };
        headerFrame.SetScheme(CockpitTheme.UnfocusedPaneScheme);

        string classDesc = manifestDef != null && !string.IsNullOrWhiteSpace(manifestDef.Description)
            ? manifestDef.Description
            : "Transport store egress driver.";

        string transitStr = drv.LastTransitMs < 1.0
            ? $"{drv.LastTransitMs * 1000:F0}µs"
            : $"{drv.LastTransitMs:F3}ms";

        var headerLabel = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 1,
            Height = Dim.Fill(),
            CanFocus = false,
            Text = $"Driver Name:      {drv.DriverName}  (Type ID: 0x{drv.DriverTypeId:X4})\n" +
                   $"Origin Node:      N{drv.NodeId:D2}  |  Driver Slot: #{drv.DriverId}\n" +
                   $"Traffic Totals:   {drv.BatchesProcessed:N0} batches  |  {drv.ItemsProcessed:N0} items  |  {drv.BytesEgressed:N0} bytes\n" +
                   $"Last Transit:     {transitStr}\n" +
                   $"Description:      {classDesc}"
        };
        headerFrame.Add(headerLabel);

        var regFrame = new FrameView
        {
            Title = " ● Custom 64-Bit Telemetry Registers (Custom0 .. Custom2) · ACTIVE ",
            X = 0,
            Y = Pos.Bottom(headerFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill() - 2,
            CanFocus = true
        };
        regFrame.SetScheme(CockpitTheme.FocusedPaneScheme);

        RegistersTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        var dt = new DataTable();
        dt.Columns.Add("REGISTER");
        dt.Columns.Add("METRIC NAME");
        dt.Columns.Add("VALUE (DEC)");
        dt.Columns.Add("VALUE (HEX)");
        dt.Columns.Add("UNIT");
        dt.Columns.Add("DESCRIPTION");

        ulong[] customs = [drv.Custom0, drv.Custom1, drv.Custom2];
        for (int i = 0; i < 3; i++)
        {
            var slotDef = manifestDef?.Slots.FirstOrDefault(s => s.SlotIndex == i);
            string name = slotDef?.Name ?? $"Custom{i}";
            string unit = slotDef?.Unit ?? "raw";
            string desc = slotDef?.Description ?? $"Driver custom register #{i}";
            dt.Rows.Add($"Custom{i}", name, customs[i].ToString("N0"), $"0x{customs[i]:X16}", unit, desc);
        }

        RegistersTable.Table = new DataTableSource(dt);
        regFrame.Add(RegistersTable);

        var closeBtn = new Button
        {
            Text = "Close (Esc)",
            X = Pos.Center(),
            Y = Pos.Bottom(regFrame),
            ShadowStyle = ShadowStyles.None
        };
        closeBtn.Accepting += (s, e) => RequestStop();

        Add(headerFrame, regFrame, closeBtn);
        RegistersTable.SetFocus();
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q)
        {
            RequestStop();
            return true;
        }

        if (TuiNavigationHelper.HandleVimTableKeys(RegistersTable, key))
        {
            return true;
        }

        return base.OnKeyDown(key);
    }
}
