using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class HelpCheatsheetDialog : Dialog
{
    public HelpCheatsheetDialog()
    {
        Title = "Observability Cockpit — Keybindings & Navigation Reference";
        Width = 78;
        Height = 26;
        SetScheme(CockpitTheme.ModalScheme);

        var cheatsheet =
            "  WORKSPACE & PANE NAVIGATION:\n" +
            "    1..5 / F1..F5  Switch directly to Workspace Tab (Topology, Events, etc.)\n" +
            "    [  /  ]        Switch to Previous / Next Workspace Tab\n" +
            "    Tab / Shift+Tab Cycle focus forward / backward between Panes (Pane A..D)\n" +
            "\n" +
            "  TABLE & MODAL ROW NAVIGATION:\n" +
            "    j / Down       Move row cursor down (auto-scrolls viewport)\n" +
            "    k / Up         Move row cursor up (auto-scrolls viewport)\n" +
            "    Ctrl+D / PgDn  Scroll down half page\n" +
            "    Ctrl+U / PgUp  Scroll up half page\n" +
            "    g / Home       Jump to first row (resumes tail-follow in Events)\n" +
            "    G / End        Jump to last row\n" +
            "    Enter          Open drill-down inspector modal / dispatch selected action\n" +
            "\n" +
            "  STREAMING, FILTERING & CONTROL RPC:\n" +
            "    Space / p      Pause / Resume live polling and stream ingestion\n" +
            "    /              Jump to Events workspace and focus live grep search bar\n" +
            "    f              Open Tier-1 & Tier-2 Hardware/Bitmask Event Filter Modal\n" +
            "    n              Toggle cluster-wide Node Isolation to selected Node ID\n" +
            "    r / H          Toggle Historical Reverse Ring Scan vs Live Stream\n" +
            "    s / i / v      (Events) Cycle Min Severity / Toggle Case / Toggle Invert\n" +
            "    h/l / w / x/u  (Control RPC) Select Level / Cycle Scope / Reset / Query\n" +
            "    e / t          (Egress) Toggle DEVT Errors-Only / Driver Traffic-Only\n" +
            "    m / ? / q      Open Gate RPC Modal / Toggle Cheatsheet / Quit Cockpit";

        var label = new Label
        {
            Text = cheatsheet,
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 2,
            Height = Dim.Fill() - 2,
            CanFocus = false
        };

        var closeBtn = new Button
        {
            Text = "Close (Esc)",
            X = Pos.Center(),
            Y = Pos.Bottom(label),
            ShadowStyle = ShadowStyles.None
        };
        closeBtn.Accepting += (s, e) => RequestStop();

        Add(label, closeBtn);
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q || key == Key.Enter || key == (Key)'?')
        {
            RequestStop();
            return true;
        }

        return base.OnKeyDown(key);
    }
}
