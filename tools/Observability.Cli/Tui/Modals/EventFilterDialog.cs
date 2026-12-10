using System.Globalization;
using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Tui.State;
using Observability.Core;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

/// <summary>
/// Interactive modal exposing the full Tier-1 hardware EventFilterDescriptor
/// and Tier-2 EventSemanticGrepDescriptor capabilities from Observability.Reader.
/// </summary>
public sealed class EventFilterDialog : Dialog
{
    private static readonly DiagnosticLevel[] OrderedLevels =
    [
        DiagnosticLevel.Trace,
        DiagnosticLevel.Debug,
        DiagnosticLevel.Info,
        DiagnosticLevel.Warning,
        DiagnosticLevel.Error,
        DiagnosticLevel.Critical
    ];

    private static readonly string[] LevelLabels =
    [
        "Trace",
        "Debug",
        "Info",
        "Warn",
        "Error",
        "Crit"
    ];

    private readonly CockpitTuiState _state;
    private readonly ObservabilityContext? _obsContext;

    private readonly TextField _nodeField;
    private readonly Button _cycleNodeBtn;
    private readonly TextField _highwayField;
    private readonly Button _cycleHwyBtn;
    private readonly Button _severityModeBtn;
    private readonly Button[] _levelPills;
    private readonly TextField _minLevelField;
    private readonly TextField _maxLevelField;
    private readonly TextField _templateIdField;
    private readonly Button _cycleTidBtn;
    private readonly TextField _sinceField;
    private readonly TextField _arg0MaskField;
    private readonly TextField _arg0ExpectedField;
    private readonly TextField _arg1MaskField;
    private readonly TextField _arg1ExpectedField;
    private readonly Label _flagsLabel;
    private readonly Label _statusLabel;

    private bool _exactLevelMode;
    private DiagnosticLevel _selectedLevel;
    private bool _ignoreCase;
    private bool _invertMatch;
    private readonly List<uint> _discoveredTids = [0];

    public EventFilterDialog(CockpitTuiState state, ObservabilityContext? obsContext = null)
    {
        _state = state;
        _obsContext = obsContext;
        _ignoreCase = state.GrepIgnoreCase;
        _invertMatch = state.GrepInvertMatch;
        _exactLevelMode = state.FilterMaxLevel != DiagnosticLevel.Off && state.FilterMinLevel == state.FilterMaxLevel;
        _selectedLevel = state.FilterMinLevel == DiagnosticLevel.Off ? DiagnosticLevel.Trace : state.FilterMinLevel;

        lock (state.Lock)
        {
            foreach (var ev in state.EventsBuffer)
            {
                if (ev.TemplateId != 0 && !_discoveredTids.Contains(ev.TemplateId))
                {
                    _discoveredTids.Add(ev.TemplateId);
                }
            }
        }
        _discoveredTids.Sort();

        Title = "Target Event Filter — Hardware Tier-1 & Semantic Tier-2";
        Width = 82;
        Height = 24;
        SetScheme(CockpitTheme.ModalScheme);

        // Row 1: Target Node & Highway (with interactive quick-cycle pills + tolerant text fields)
        var row1Lbl1 = new Label { Text = "Target Node (* or N01):", X = 2, Y = 1, CanFocus = false };
        _nodeField = new TextField
        {
            Text = state.IsolatedNodeId.HasValue ? $"N{state.IsolatedNodeId.Value:D2}" : "*",
            X = 26,
            Y = 1,
            Width = 7
        };
        _nodeField.SetScheme(CockpitTheme.InputFieldScheme);

        _cycleNodeBtn = new Button
        {
            Text = " Cycle ",
            X = 34,
            Y = 1,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _cycleNodeBtn.SetScheme(CockpitTheme.InactiveTabButtonScheme);
        _cycleNodeBtn.Accepting += (s, e) => CycleNodeField();

        var row1Lbl2 = new Label { Text = "Highway (* or H00):", X = 43, Y = 1, CanFocus = false };
        _highwayField = new TextField
        {
            Text = state.FilterHighwayId.HasValue ? $"H{state.FilterHighwayId.Value:D2}" : "*",
            X = 63,
            Y = 1,
            Width = 7
        };
        _highwayField.SetScheme(CockpitTheme.InputFieldScheme);

        _cycleHwyBtn = new Button
        {
            Text = " Cycle ",
            X = 71,
            Y = 1,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _cycleHwyBtn.SetScheme(CockpitTheme.InactiveTabButtonScheme);
        _cycleHwyBtn.Accepting += (s, e) => CycleHighwayField();

        // Row 2: Interactive Severity Level Pills & Mode Selector
        var sevLabel = new Label { Text = "Severity Mode:", X = 2, Y = 3, CanFocus = false };
        _severityModeBtn = new Button
        {
            Text = " ● >= Threshold (At or Above) [m: toggle] ",
            X = 18,
            Y = 3,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _severityModeBtn.Accepting += (s, e) => ToggleSeverityMode();

        var sevPillsLabel = new Label { Text = "Target Level:", X = 2, Y = 4, CanFocus = false };
        _levelPills = new Button[OrderedLevels.Length];
        View prevPill = sevPillsLabel;
        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            var lvl = OrderedLevels[i];
            var pill = new Button
            {
                Text = $"  {LevelLabels[i]}  ",
                X = i == 0 ? 18 : Pos.Right(prevPill) + 1,
                Y = 4,
                CanFocus = false,
                ShadowStyle = ShadowStyles.None,
                NoDecorations = true,
                NoPadding = true
            };
            pill.Accepting += (s, e) => SelectSeverityPill(lvl);
            _levelPills[i] = pill;
            prevPill = pill;
        }

        // Row 3: Min Level & Max Level Fields (auto-synced with pills, also directly editable)
        var row2Lbl1 = new Label { Text = "Floor Level (Min):     ", X = 2, Y = 6, CanFocus = false };
        _minLevelField = new TextField
        {
            Text = state.FilterMinLevel.ToString(),
            X = 26,
            Y = 6,
            Width = 12
        };
        _minLevelField.SetScheme(CockpitTheme.InputFieldScheme);

        var row2Lbl2 = new Label { Text = "Ceiling Level (Max): ", X = 43, Y = 6, CanFocus = false };
        _maxLevelField = new TextField
        {
            Text = state.FilterMaxLevel.ToString(),
            X = 64,
            Y = 6,
            Width = 12
        };
        _maxLevelField.SetScheme(CockpitTheme.InputFieldScheme);

        // Row 4: Template ID (with Cycle Active TID button) & Since Window
        var row3Lbl1 = new Label { Text = "Template ID / Method:  ", X = 2, Y = 8, CanFocus = false };
        _templateIdField = new TextField
        {
            Text = state.FilterTemplateId == 0 ? "0" : $"0x{state.FilterTemplateId:X}",
            X = 26,
            Y = 8,
            Width = 10
        };
        _templateIdField.SetScheme(CockpitTheme.InputFieldScheme);

        _cycleTidBtn = new Button
        {
            Text = " Cycle ",
            X = 37,
            Y = 8,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _cycleTidBtn.SetScheme(CockpitTheme.InactiveTabButtonScheme);
        _cycleTidBtn.Accepting += (s, e) => CycleTemplateIdField();

        var row3Lbl2 = new Label { Text = "Since Window (30s/5m):", X = 45, Y = 8, CanFocus = false };
        _sinceField = new TextField
        {
            Text = state.FilterSinceDurationNs > 0 ? $"{state.FilterSinceDurationNs / 1_000_000_000L}s" : "",
            X = 68,
            Y = 8,
            Width = 10
        };
        _sinceField.SetScheme(CockpitTheme.InputFieldScheme);

        // Row 5 & 6: 64-Bit Register Arg0 & Arg1 Bitmasks / Expected Values
        var row4Lbl1 = new Label { Text = "Arg0 Expected (Dec/Hex):", X = 2, Y = 10, CanFocus = false };
        _arg0ExpectedField = new TextField
        {
            Text = state.FilterArg0Expected == 0 ? "0x0" : $"0x{state.FilterArg0Expected:X}",
            X = 26,
            Y = 10,
            Width = 14
        };
        _arg0ExpectedField.SetScheme(CockpitTheme.InputFieldScheme);

        var row4Lbl2 = new Label { Text = "Arg0 Mask (0=Exact): ", X = 43, Y = 10, CanFocus = false };
        _arg0MaskField = new TextField
        {
            Text = state.FilterArg0Mask == 0 ? "0x0" : $"0x{state.FilterArg0Mask:X}",
            X = 64,
            Y = 10,
            Width = 14
        };
        _arg0MaskField.SetScheme(CockpitTheme.InputFieldScheme);

        var row5Lbl1 = new Label { Text = "Arg1 Expected (Dec/Hex):", X = 2, Y = 12, CanFocus = false };
        _arg1ExpectedField = new TextField
        {
            Text = state.FilterArg1Expected == 0 ? "0x0" : $"0x{state.FilterArg1Expected:X}",
            X = 26,
            Y = 12,
            Width = 14
        };
        _arg1ExpectedField.SetScheme(CockpitTheme.InputFieldScheme);

        var row5Lbl2 = new Label { Text = "Arg1 Mask (0=Exact): ", X = 43, Y = 12, CanFocus = false };
        _arg1MaskField = new TextField
        {
            Text = state.FilterArg1Mask == 0 ? "0x0" : $"0x{state.FilterArg1Mask:X}",
            X = 64,
            Y = 12,
            Width = 14
        };
        _arg1MaskField.SetScheme(CockpitTheme.InputFieldScheme);

        _flagsLabel = new Label
        {
            X = 2,
            Y = 14,
            Width = Dim.Fill() - 2,
            CanFocus = false
        };

        var toggleCaseBtn = new Button { Text = "Toggle Case (Aa)", X = 2, Y = 16, CanFocus = true, ShadowStyle = ShadowStyles.None };
        var toggleInvertBtn = new Button { Text = "Toggle Invert (!)", X = Pos.Right(toggleCaseBtn) + 2, Y = 16, CanFocus = true, ShadowStyle = ShadowStyles.None };
        var resetBtn = new Button { Text = "Reset All Filters", X = Pos.Right(toggleInvertBtn) + 2, Y = 16, CanFocus = true, ShadowStyle = ShadowStyles.None };

        toggleCaseBtn.Accepting += (s, e) => { _ignoreCase = !_ignoreCase; UpdateFlagsLabel(); };
        toggleInvertBtn.Accepting += (s, e) => { _invertMatch = !_invertMatch; UpdateFlagsLabel(); };
        resetBtn.Accepting += (s, e) => ResetFields();

        _statusLabel = new Label
        {
            Text = "Tip: Click pills or press Tab between fields, Enter to apply, Esc to cancel.",
            X = 2,
            Y = 18,
            Width = Dim.Fill() - 2,
            CanFocus = false
        };

        var applyBtn = new Button { Text = "Apply Filter (Enter)", X = 14, Y = 19, CanFocus = true, ShadowStyle = ShadowStyles.None };
        var cancelBtn = new Button { Text = "Cancel (Esc)", X = Pos.Right(applyBtn) + 4, Y = 19, CanFocus = true, ShadowStyle = ShadowStyles.None };

        applyBtn.Accepting += (s, e) => ApplyAndClose();
        cancelBtn.Accepting += (s, e) => RequestStop();

        Add(
            row1Lbl1, _nodeField, _cycleNodeBtn, row1Lbl2, _highwayField, _cycleHwyBtn,
            sevLabel, _severityModeBtn, sevPillsLabel
        );
        foreach (var pill in _levelPills)
        {
            Add(pill);
        }
        Add(
            row2Lbl1, _minLevelField, row2Lbl2, _maxLevelField,
            row3Lbl1, _templateIdField, _cycleTidBtn, row3Lbl2, _sinceField,
            row4Lbl1, _arg0ExpectedField, row4Lbl2, _arg0MaskField,
            row5Lbl1, _arg1ExpectedField, row5Lbl2, _arg1MaskField,
            _flagsLabel,
            toggleCaseBtn, toggleInvertBtn, resetBtn,
            _statusLabel,
            applyBtn, cancelBtn
        );

        UpdateSeverityVisuals();
        UpdateFlagsLabel();
    }

    public void SelectSeverityPill(DiagnosticLevel level, bool? exactOnly = null)
    {
        _selectedLevel = level;
        if (exactOnly.HasValue)
        {
            _exactLevelMode = exactOnly.Value;
        }
        _minLevelField.Text = level.ToString();
        _maxLevelField.Text = _exactLevelMode ? level.ToString() : DiagnosticLevel.Off.ToString();
        UpdateSeverityVisuals();
    }

    public void ToggleSeverityMode()
    {
        _exactLevelMode = !_exactLevelMode;
        if (TryParseLevel(_minLevelField.Text?.ToString(), out var curMin) && curMin != DiagnosticLevel.Off)
        {
            _selectedLevel = curMin;
        }
        _maxLevelField.Text = _exactLevelMode ? _selectedLevel.ToString() : DiagnosticLevel.Off.ToString();
        UpdateSeverityVisuals();
    }

    private void UpdateSeverityVisuals()
    {
        _severityModeBtn.Text = _exactLevelMode
            ? " ● == Exact Level Only [m: toggle] "
            : " ● >= Threshold (At or Above) [m: toggle] ";
        _severityModeBtn.SetScheme(_exactLevelMode ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);

        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            bool active = OrderedLevels[i] == _selectedLevel;
            _levelPills[i].Text = active ? $" ● {LevelLabels[i].ToUpperInvariant()} " : $"   {LevelLabels[i]} ";
            _levelPills[i].SetScheme(active ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);
        }
    }

    private void CycleNodeField()
    {
        List<string> options = ["*"];
        lock (_state.Lock)
        {
            foreach (var n in _state.DiscoveredNodes)
            {
                options.Add($"N{n.NodeId:D2}");
            }
        }
        if (options.Count == 1) options.AddRange(["N01", "N02", "N03"]);

        string cur = _nodeField.Text?.ToString()?.Trim() ?? "*";
        int idx = options.FindIndex(o => string.Equals(o, cur, StringComparison.OrdinalIgnoreCase));
        _nodeField.Text = options[(idx + 1) % options.Count];
    }

    private void CycleHighwayField()
    {
        List<string> options = ["*", "H00", "H01", "H02", "H03"];
        string cur = _highwayField.Text?.ToString()?.Trim() ?? "*";
        int idx = options.FindIndex(o => string.Equals(o, cur, StringComparison.OrdinalIgnoreCase));
        _highwayField.Text = options[(idx + 1) % options.Count];
    }

    private void CycleTemplateIdField()
    {
        uint curTid = ParseTemplateId(_templateIdField.Text?.ToString(), _obsContext);
        int idx = _discoveredTids.IndexOf(curTid);
        uint nextTid = _discoveredTids[(idx + 1) % _discoveredTids.Count];
        _templateIdField.Text = nextTid == 0 ? "0" : $"0x{nextTid:X}";
    }

    private void UpdateFlagsLabel()
    {
        _flagsLabel.Text = $"Semantic Flags:  IgnoreCase = [{(_ignoreCase ? "ON" : "OFF")}]   |   InvertMatch = [{(_invertMatch ? "ON" : "OFF")}]";
    }

    private void ResetFields()
    {
        _nodeField.Text = "*";
        _highwayField.Text = "*";
        _exactLevelMode = false;
        _selectedLevel = DiagnosticLevel.Trace;
        _minLevelField.Text = DiagnosticLevel.Trace.ToString();
        _maxLevelField.Text = DiagnosticLevel.Off.ToString();
        _templateIdField.Text = "0";
        _sinceField.Text = "";
        _arg0MaskField.Text = "0x0";
        _arg0ExpectedField.Text = "0x0";
        _arg1MaskField.Text = "0x0";
        _arg1ExpectedField.Text = "0x0";
        _ignoreCase = true;
        _invertMatch = false;
        UpdateSeverityVisuals();
        UpdateFlagsLabel();
        _statusLabel.Text = "All filter fields reset to defaults (press Enter to apply).";
    }

    public void ApplyAndClose()
    {
        _state.IsolatedNodeId = ParseNodeId(_nodeField.Text?.ToString());
        _state.FilterHighwayId = ParseHighwayId(_highwayField.Text?.ToString());

        if (TryParseLevel(_minLevelField.Text?.ToString()?.Trim(), out var minLvl))
        {
            _state.FilterMinLevel = minLvl;
        }

        if (TryParseLevel(_maxLevelField.Text?.ToString()?.Trim(), out var maxLvl))
        {
            _state.FilterMaxLevel = maxLvl;
        }

        // Normalize if both bounds are set and inverted in syslog numeric order
        if (_state.FilterMinLevel != DiagnosticLevel.Off
            && _state.FilterMaxLevel != DiagnosticLevel.Off
            && (byte)_state.FilterMinLevel < (byte)_state.FilterMaxLevel)
        {
            (_state.FilterMinLevel, _state.FilterMaxLevel) = (_state.FilterMaxLevel, _state.FilterMinLevel);
        }

        _state.FilterTemplateId = ParseTemplateId(_templateIdField.Text?.ToString(), _obsContext);

        string sinceStr = _sinceField.Text?.ToString()?.Trim() ?? "";
        if (string.IsNullOrEmpty(sinceStr) || sinceStr == "0")
        {
            _state.FilterSinceDurationNs = 0;
        }
        else if (DurationParser.TryParse(sinceStr, out var span))
        {
            _state.FilterSinceDurationNs = (long)(span.TotalMilliseconds * 1_000_000.0);
        }

        ulong arg0Exp = ParseHexOrDec(_arg0ExpectedField.Text?.ToString());
        ulong arg0Mask = ParseHexOrDec(_arg0MaskField.Text?.ToString());
        if (arg0Exp != 0 && arg0Mask == 0)
        {
            arg0Mask = ulong.MaxValue; // Auto-enable exact 64-bit register match when Expected is specified
        }
        _state.FilterArg0Mask = arg0Mask;
        _state.FilterArg0Expected = arg0Exp;

        ulong arg1Exp = ParseHexOrDec(_arg1ExpectedField.Text?.ToString());
        ulong arg1Mask = ParseHexOrDec(_arg1MaskField.Text?.ToString());
        if (arg1Exp != 0 && arg1Mask == 0)
        {
            arg1Mask = ulong.MaxValue; // Auto-enable exact 64-bit register match when Expected is specified
        }
        _state.FilterArg1Mask = arg1Mask;
        _state.FilterArg1Expected = arg1Exp;

        _state.GrepIgnoreCase = _ignoreCase;
        _state.GrepInvertMatch = _invertMatch;
        _state.FilterRefreshRequested = true;

        if (_state.IsHistoricalMode)
        {
            _state.HistoricalScanRequested = true;
        }

        RequestStop();
    }

    public static ushort? ParseNodeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s is "*" or "all" or "ALL" or "any" or "ANY") return null;
        if (s.StartsWith("Node", StringComparison.OrdinalIgnoreCase)) s = s[4..].Trim();
        else if (s.StartsWith('N') || s.StartsWith('n')) s = s[1..].Trim();

        return ushort.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort nid) ? nid : null;
    }

    public static byte? ParseHighwayId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s is "*" or "all" or "ALL" or "any" or "ANY") return null;
        if (s.StartsWith("Highway", StringComparison.OrdinalIgnoreCase)) s = s[7..].Trim();
        else if (s.StartsWith("Hwy", StringComparison.OrdinalIgnoreCase)) s = s[3..].Trim();
        else if (s.StartsWith('H') || s.StartsWith('h')) s = s[1..].Trim();

        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte hid) ? hid : null;
    }

    public static uint ParseTemplateId(string? raw, ObservabilityContext? obsContext = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        string s = raw.Trim();
        if (s is "*" or "0" or "any" or "ANY" or "all" or "ALL") return 0;
        if (s.StartsWith("TID:", StringComparison.OrdinalIgnoreCase)) s = s[4..].Trim();
        else if (s.StartsWith("TID", StringComparison.OrdinalIgnoreCase)) s = s[3..].Trim();

        ulong parsed = ParseHexOrDec(s);
        if (parsed != 0) return (uint)parsed;

        if (obsContext?.Schema != null && obsContext.Schema.TryGetEventByName(s, out var evtDef) && evtDef != null)
        {
            return evtDef.TemplateId;
        }

        return 0;
    }

    public static ulong ParseHexOrDec(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        string s = raw.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hex) ? hex : 0;
        }
        if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong dec))
        {
            return dec;
        }
        return ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong fallbackHex) ? fallbackHex : 0;
    }

    public static bool TryParseLevel(string? input, out DiagnosticLevel level)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            level = DiagnosticLevel.Trace;
            return false;
        }
        string clean = input.Trim();
        if (byte.TryParse(clean, out byte num) && num <= (byte)DiagnosticLevel.Trace)
        {
            level = (DiagnosticLevel)num;
            return true;
        }
        if (Enum.TryParse<DiagnosticLevel>(clean, ignoreCase: true, out var parsed))
        {
            level = parsed;
            return true;
        }
        if (clean.StartsWith("Warn", StringComparison.OrdinalIgnoreCase))
        {
            level = DiagnosticLevel.Warning;
            return true;
        }
        if (clean.StartsWith("Crit", StringComparison.OrdinalIgnoreCase))
        {
            level = DiagnosticLevel.Critical;
            return true;
        }
        if (clean.StartsWith("Err", StringComparison.OrdinalIgnoreCase))
        {
            level = DiagnosticLevel.Error;
            return true;
        }
        level = DiagnosticLevel.Trace;
        return false;
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc)
        {
            RequestStop();
            return true;
        }

        if (key == Key.Enter && MostFocused is TextField)
        {
            ApplyAndClose();
            return true;
        }

        if (MostFocused is not TextField)
        {
            if (key == Key.M)
            {
                ToggleSeverityMode();
                return true;
            }
        }

        return base.OnKeyDown(key);
    }
}
