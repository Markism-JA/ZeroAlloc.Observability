using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Observability.Cli.Tui;

/// <summary>
/// Provides a modern 24-bit RGB TokyoNight / Catppuccin Mocha dark theme and pane focus
/// illumination for the Observability Cockpit TUI.
/// </summary>
public static class CockpitTheme
{
    // Base Palette (Catppuccin Mocha / TokyoNight Storm)
    private static readonly Color CanvasBg = new(24, 24, 37);         // #181825 Mantle
    private static readonly Color SurfaceBg = new(30, 30, 46);        // #1E1E2E Base
    private static readonly Color ElevatedBg = new(49, 50, 68);       // #313244 Surface0
    private static readonly Color SelectionBg = new(59, 66, 97);      // #3B4261 TokyoNight Selection
    private static readonly Color UnfocusedSelBg = new(36, 39, 58);   // #24273A Macchiato Base

    private static readonly Color TextPrimary = new(205, 214, 244);   // #CDD6F4 Text
    private static readonly Color TextSubtle = new(166, 173, 200);    // #A6ADC8 Subtext0
    private static readonly Color TextMuted = new(108, 112, 134);     // #6C7086 Overlay0

    private static readonly Color AccentSapphire = new(137, 180, 250);// #89B4FA Blue / Sapphire
    private static readonly Color AccentLavender = new(180, 190, 254);// #B4BEFE Lavender
    private static readonly Color AccentTeal = new(148, 226, 213);    // #94E2D5 Teal
    private static readonly Color AccentGreen = new(166, 227, 161);   // #A6E3A1 Green
    private static readonly Color AccentAmber = new(249, 226, 175);   // #F9E2AF Yellow / Amber
    private static readonly Color AccentPeach = new(250, 179, 135);   // #FAB387 Peach / Orange
    private static readonly Color AccentRed = new(243, 139, 168);     // #F38BA8 Red / Salmon
    private static readonly Color AccentCrimson = new(255, 85, 85);   // #FF5555 Bright Crimson
    private static readonly Color AccentMauve = new(203, 166, 247);   // #CBA6F7 Mauve
    private static readonly Color DarkInk = new(17, 17, 27);          // #11111B Crust

    public static readonly Scheme WindowScheme = new()
    {
        Normal = new Attribute(TextPrimary, CanvasBg),
        Focus = new Attribute(TextPrimary, CanvasBg),
        HotNormal = new Attribute(AccentSapphire, CanvasBg),
        HotFocus = new Attribute(AccentSapphire, CanvasBg),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme FocusedPaneScheme = new()
    {
        Normal = new Attribute(AccentSapphire, SurfaceBg),
        Focus = new Attribute(AccentSapphire, SurfaceBg),
        HotNormal = new Attribute(AccentTeal, SurfaceBg),
        HotFocus = new Attribute(AccentTeal, SurfaceBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme UnfocusedPaneScheme = new()
    {
        Normal = new Attribute(TextMuted, CanvasBg),
        Focus = new Attribute(TextSubtle, CanvasBg),
        HotNormal = new Attribute(TextSubtle, CanvasBg),
        HotFocus = new Attribute(TextSubtle, CanvasBg),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme FocusedTableScheme = new()
    {
        Normal = new Attribute(TextPrimary, SurfaceBg),
        Focus = new Attribute(AccentLavender, SelectionBg),
        HotNormal = new Attribute(AccentTeal, SurfaceBg),
        HotFocus = new Attribute(AccentTeal, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme UnfocusedTableScheme = new()
    {
        Normal = new Attribute(TextSubtle, CanvasBg),
        Focus = new Attribute(TextPrimary, UnfocusedSelBg),
        HotNormal = new Attribute(TextSubtle, CanvasBg),
        HotFocus = new Attribute(TextPrimary, UnfocusedSelBg),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme ActiveTabButtonScheme = new()
    {
        Normal = new Attribute(DarkInk, AccentSapphire),
        Focus = new Attribute(DarkInk, AccentSapphire),
        HotNormal = new Attribute(DarkInk, AccentSapphire),
        HotFocus = new Attribute(DarkInk, AccentSapphire),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme InactiveTabButtonScheme = new()
    {
        Normal = new Attribute(TextSubtle, ElevatedBg),
        Focus = new Attribute(TextPrimary, SelectionBg),
        HotNormal = new Attribute(AccentSapphire, ElevatedBg),
        HotFocus = new Attribute(AccentSapphire, SelectionBg),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme BannerLiveScheme = new()
    {
        Normal = new Attribute(AccentTeal, ElevatedBg),
        Focus = new Attribute(AccentTeal, ElevatedBg),
        HotNormal = new Attribute(AccentSapphire, ElevatedBg),
        HotFocus = new Attribute(AccentSapphire, ElevatedBg),
        Disabled = new Attribute(TextMuted, ElevatedBg)
    };

    public static readonly Scheme BannerFrozenScheme = new()
    {
        Normal = new Attribute(AccentAmber, ElevatedBg),
        Focus = new Attribute(AccentAmber, ElevatedBg),
        HotNormal = new Attribute(AccentAmber, ElevatedBg),
        HotFocus = new Attribute(AccentAmber, ElevatedBg),
        Disabled = new Attribute(TextMuted, ElevatedBg)
    };

    public static readonly Scheme BannerHistoricalScheme = new()
    {
        Normal = new Attribute(AccentMauve, ElevatedBg),
        Focus = new Attribute(AccentMauve, ElevatedBg),
        HotNormal = new Attribute(AccentMauve, ElevatedBg),
        HotFocus = new Attribute(AccentMauve, ElevatedBg),
        Disabled = new Attribute(TextMuted, ElevatedBg)
    };

    public static readonly Scheme InputFieldScheme = new()
    {
        Normal = new Attribute(TextPrimary, ElevatedBg),
        Focus = new Attribute(AccentAmber, SelectionBg),
        HotNormal = new Attribute(AccentSapphire, ElevatedBg),
        HotFocus = new Attribute(AccentAmber, SelectionBg),
        Disabled = new Attribute(TextMuted, CanvasBg)
    };

    public static readonly Scheme ModalScheme = new()
    {
        Normal = new Attribute(TextPrimary, SurfaceBg),
        Focus = new Attribute(AccentLavender, SelectionBg),
        HotNormal = new Attribute(AccentSapphire, SurfaceBg),
        HotFocus = new Attribute(AccentTeal, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityCriticalScheme = new()
    {
        Normal = new Attribute(AccentCrimson, SurfaceBg),
        Focus = new Attribute(AccentCrimson, SelectionBg),
        HotNormal = new Attribute(AccentCrimson, SurfaceBg),
        HotFocus = new Attribute(AccentCrimson, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityErrorScheme = new()
    {
        Normal = new Attribute(AccentRed, SurfaceBg),
        Focus = new Attribute(AccentRed, SelectionBg),
        HotNormal = new Attribute(AccentRed, SurfaceBg),
        HotFocus = new Attribute(AccentRed, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityWarningScheme = new()
    {
        Normal = new Attribute(AccentAmber, SurfaceBg),
        Focus = new Attribute(AccentAmber, SelectionBg),
        HotNormal = new Attribute(AccentAmber, SurfaceBg),
        HotFocus = new Attribute(AccentAmber, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityInfoScheme = new()
    {
        Normal = new Attribute(AccentSapphire, SurfaceBg),
        Focus = new Attribute(AccentSapphire, SelectionBg),
        HotNormal = new Attribute(AccentSapphire, SurfaceBg),
        HotFocus = new Attribute(AccentSapphire, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityDebugScheme = new()
    {
        Normal = new Attribute(AccentTeal, SurfaceBg),
        Focus = new Attribute(AccentTeal, SelectionBg),
        HotNormal = new Attribute(AccentTeal, SurfaceBg),
        HotFocus = new Attribute(AccentTeal, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme SeverityTraceScheme = new()
    {
        Normal = new Attribute(TextSubtle, SurfaceBg),
        Focus = new Attribute(AccentLavender, SelectionBg),
        HotNormal = new Attribute(TextSubtle, SurfaceBg),
        HotFocus = new Attribute(AccentLavender, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme StatusHealthyScheme = new()
    {
        Normal = new Attribute(AccentGreen, SurfaceBg),
        Focus = new Attribute(AccentGreen, SelectionBg),
        HotNormal = new Attribute(AccentGreen, SurfaceBg),
        HotFocus = new Attribute(AccentGreen, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static readonly Scheme StatusDegradedScheme = new()
    {
        Normal = new Attribute(AccentPeach, SurfaceBg),
        Focus = new Attribute(AccentPeach, SelectionBg),
        HotNormal = new Attribute(AccentPeach, SurfaceBg),
        HotFocus = new Attribute(AccentPeach, SelectionBg),
        Disabled = new Attribute(TextMuted, SurfaceBg)
    };

    public static string FormatSeverityBadge(Observability.Core.DiagnosticLevel level) => level switch
    {
        Observability.Core.DiagnosticLevel.Critical => "● CRIT ",
        Observability.Core.DiagnosticLevel.Error    => "● ERROR",
        Observability.Core.DiagnosticLevel.Warning  => "▲ WARN ",
        Observability.Core.DiagnosticLevel.Info     => "● INFO ",
        Observability.Core.DiagnosticLevel.Debug    => "◆ DEBUG",
        Observability.Core.DiagnosticLevel.Trace    => "· TRACE",
        _                                           => "  OFF  "
    };

    public static Scheme? GetSeverityCellScheme(string? cellText)
    {
        if (string.IsNullOrEmpty(cellText)) return null;
        if (cellText.Contains("CRIT", StringComparison.OrdinalIgnoreCase)) return SeverityCriticalScheme;
        if (cellText.Contains("ERR", StringComparison.OrdinalIgnoreCase)) return SeverityErrorScheme;
        if (cellText.Contains("WARN", StringComparison.OrdinalIgnoreCase)) return SeverityWarningScheme;
        if (cellText.Contains("INFO", StringComparison.OrdinalIgnoreCase)) return SeverityInfoScheme;
        if (cellText.Contains("DEBUG", StringComparison.OrdinalIgnoreCase)) return SeverityDebugScheme;
        if (cellText.Contains("TRACE", StringComparison.OrdinalIgnoreCase)) return SeverityTraceScheme;
        return null;
    }

    public static Scheme? GetStatusCellScheme(string? cellText)
    {
        if (string.IsNullOrEmpty(cellText)) return null;
        if (cellText.Contains("ACTIVE", StringComparison.OrdinalIgnoreCase)
            || cellText.Contains("HEALTHY", StringComparison.OrdinalIgnoreCase)
            || cellText.Contains("OK", StringComparison.OrdinalIgnoreCase))
        {
            return StatusHealthyScheme;
        }
        if (cellText.Contains("STALE", StringComparison.OrdinalIgnoreCase)
            || cellText.Contains("DEGRADED", StringComparison.OrdinalIgnoreCase))
        {
            return StatusDegradedScheme;
        }
        if (cellText.Contains("ERR", StringComparison.OrdinalIgnoreCase)
            || cellText.Contains("FAULT", StringComparison.OrdinalIgnoreCase)
            || cellText.Contains("DISABLED", StringComparison.OrdinalIgnoreCase))
        {
            return SeverityErrorScheme;
        }
        return null;
    }

    /// <summary>
    /// Illuminates the frame border, title, and inner table scheme based on focus state.
    /// </summary>
    public static void ApplyPaneFocusStyle(
        FrameView frame,
        View? contentView,
        bool hasFocus,
        string baseTitle,
        int paneIndex = 0)
    {
        frame.HotKeySpecifier = new System.Text.Rune(0xFFFF);
        char paneLetter = paneIndex > 0 ? (char)('A' + paneIndex - 1) : ' ';
        string prefix = paneIndex > 0 ? $"[Pane {paneLetter}] " : "";
        frame.Title = hasFocus ? $" ● {prefix}{baseTitle} · ACTIVE " : $"   {prefix}{baseTitle} ";
        frame.SetScheme(hasFocus ? FocusedPaneScheme : UnfocusedPaneScheme);

        if (contentView is TableView tv)
        {
            tv.SetScheme(hasFocus ? FocusedTableScheme : UnfocusedTableScheme);
        }
    }
}
