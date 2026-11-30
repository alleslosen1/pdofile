using Pdofile.Board;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Pdofile.View;

/// <summary>The blackboard's floating panels. Choices go straight into the board's settings or out as events.</summary>
public sealed partial class BoardChrome : UserControl
{
    static readonly float[] Widths = [0.8f, 1.6f, 3.2f];

    readonly (ToggleButton btn, Tool tool)[] _tools;
    readonly ToggleButton[] _widthButtons, _fillButtons, _sloppyButtons;
    ToolSettings _s = new();

    public event Action<Tool>? ToolSelected;
    public event Action<uint>? StrokeColorPicked;
    public event Action<uint>? FillColorPicked;
    public event Action? StyleChanged;
    public event Action? ThemeChanged;
    public event Action? RulerToggled;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    /// <summary>+1 zoom in, -1 zoom out, 0 back to 100%.</summary>
    public event Action<int>? ZoomRequested;

    public BoardChrome()
    {
        InitializeComponent();
        _tools =
        [
            (HandBtn, Tool.Hand), (LassoBtn, Tool.Lasso), (RectBtn, Tool.Rect), (DiamondBtn, Tool.Diamond), (EllipseBtn, Tool.Ellipse),
            (ArrowBtn, Tool.Arrow), (LineBtn, Tool.Line), (AxesBtn, Tool.Axes), (PenBtn, Tool.Pen), (HlBtn, Tool.Highlighter), (EraserBtn, Tool.Eraser),
        ];
        _widthButtons = [Thin, Bold, Heavy];
        _fillButtons = [Hachure, CrossHatch, SolidFill];
        _sloppyButtons = [Architect, Artist, Cartoonist];
    }

    public void Sync(ToolSettings s, uint[] penColors, uint[] hlColors, bool hasSelection)
    {
        _s = s;
        RequestedTheme = s.BoardDark ? ElementTheme.Dark : ElementTheme.Light;
        foreach (var (btn, tool) in _tools) btn.IsChecked = s.Tool == tool;
        RulerToggle.IsChecked = s.RulerVisible;
        GridToggle.IsChecked = s.BoardGrid;
        ThemeIcon.Glyph = s.BoardDark ? "" : "";   // sun on a dark board, moon on a light one

        bool closed = s.Tool is Tool.Rect or Tool.Ellipse or Tool.Diamond;
        bool sketchy = closed || s.Tool is Tool.Line or Tool.Arrow;
        bool drawing = s.Tool == Tool.Pen || ToolSettings.IsShapeTool(s.Tool);
        Show(PropsPanel, drawing || s.Tool == Tool.Highlighter || hasSelection);
        Show(BackgroundSection, closed || hasSelection);
        Show(FillSection, closed && s.FillColor != ToolSettings.NoFill);
        Show(WidthSection, drawing);
        Show(SloppySection, sketchy);

        int width = 0;
        for (int i = 1; i < Widths.Length; i++)
            if (MathF.Abs(Widths[i] - s.PenWidth) < MathF.Abs(Widths[width] - s.PenWidth)) width = i;
        for (int i = 0; i < 3; i++)
        {
            _widthButtons[i].IsChecked = i == width;
            _fillButtons[i].IsChecked = i == (int)s.FillStyle;
            _sloppyButtons[i].IsChecked = i == s.Sloppiness;
        }
        BuildStrokeRow(penColors, hlColors);
        BuildFillRow();
    }

    public void SetZoom(float percent) => ZoomReset.Content = $"{percent:0}%";

    static void Show(UIElement e, bool visible) => e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    void BuildStrokeRow(uint[] penColors, uint[] hlColors)
    {
        StrokeRow.Children.Clear();
        bool hl = _s.Tool == Tool.Highlighter;
        uint current = hl ? _s.HlColor : _s.PenColor;
        foreach (uint c in hl ? hlColors : penColors)
            StrokeRow.Children.Add(Swatch(c, c, c == current, () => StrokeColorPicked?.Invoke(c)));
        uint custom = hl ? _s.HlCustomColor : _s.PenCustomColor;
        StrokeRow.Children.Add(Swatch(custom, custom, custom == current, () => StrokeColorPicked?.Invoke(custom)));
        StrokeRow.Children.Add(WheelButton(custom, hl));
    }

    void BuildFillRow()
    {
        FillRow.Children.Clear();
        foreach (uint c in BoardTheme.FillsFor(_s.BoardDark))
            FillRow.Children.Add(Swatch(c, c & 0xFFFFFF, c == _s.FillColor, () => FillColorPicked?.Invoke(c), c == ToolSettings.NoFill));
    }

    Button Swatch(uint value, uint shown, bool selected, Action pick, bool none = false)
    {
        var chip = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(none ? Colors.Transparent : ColorHelper.FromArgb(255, (byte)(shown >> 16), (byte)(shown >> 8), (byte)shown)),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = new SolidColorBrush(selected ? BoardTheme.Accent : ColorHelper.FromArgb(70, 128, 128, 128)),
        };
        if (none) chip.Child = new FontIcon { Glyph = "", FontSize = 10, Foreground = (Brush)Resources["TransparentMark"] };
        var b = new Button
        {
            Padding = new Thickness(1),
            MinWidth = 0,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
            IsTabStop = false,
            Content = chip,
        };
        string name = none ? "Transparent" : $"#{value & 0xFFFFFF:X6}";
        ToolTipService.SetToolTip(b, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        b.Click += (_, _) => pick();
        return b;
    }

    Button WheelButton(uint custom, bool hl)
    {
        var picker = new ColorPicker
        {
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            Color = ColorHelper.FromArgb(255, (byte)(custom >> 16), (byte)(custom >> 8), (byte)custom),
        };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) =>
        {
            uint chosen = ((uint)picker.Color.R << 16) | ((uint)picker.Color.G << 8) | picker.Color.B;
            if (chosen == custom) return;
            if (hl) _s.HlCustomColor = chosen;
            else _s.PenCustomColor = chosen;
            StrokeColorPicked?.Invoke(chosen);
        };
        var wheel = new Button
        {
            Padding = new Thickness(3),
            MinWidth = 0,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
            IsTabStop = false,
            Content = new FontIcon { Glyph = "", FontSize = 15 },
            Flyout = flyout,
        };
        ToolTipService.SetToolTip(wheel, "More colours…");
        return wheel;
    }

    void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && Enum.TryParse<Tool>(t, out var tool)) ToolSelected?.Invoke(tool);
    }

    static int TagOf(object sender) => int.Parse((string)((FrameworkElement)sender).Tag);

    void Width_Click(object sender, RoutedEventArgs e)
    {
        _s.PenWidth = Widths[TagOf(sender)];
        StyleChanged?.Invoke();
    }

    void FillStyle_Click(object sender, RoutedEventArgs e)
    {
        _s.FillStyle = (FillStyle)TagOf(sender);
        StyleChanged?.Invoke();
    }

    void Sloppy_Click(object sender, RoutedEventArgs e)
    {
        _s.Sloppiness = TagOf(sender);
        StyleChanged?.Invoke();
    }

    void Ruler_Click(object sender, RoutedEventArgs e) => RulerToggled?.Invoke();

    void Grid_Click(object sender, RoutedEventArgs e)
    {
        _s.BoardGrid = !_s.BoardGrid;
        ThemeChanged?.Invoke();
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        _s.BoardDark = !_s.BoardDark;
        ThemeChanged?.Invoke();
    }

    void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(-1);
    void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(1);
    void ZoomReset_Click(object sender, RoutedEventArgs e) => ZoomRequested?.Invoke(0);
    void Undo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();
    void Redo_Click(object sender, RoutedEventArgs e) => RedoRequested?.Invoke();
}
