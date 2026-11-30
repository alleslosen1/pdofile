using Windows.UI;

namespace Pdofile.Board;

/// <summary>
/// Blackboard colours. Ink is drawn in exactly the colour picked; the palette follows the board
/// (chalk colours on the dark board, Excalidraw's on the white one).
/// </summary>
public static class BoardTheme
{
    static readonly uint[] LightStrokes = [0x1E1E1E, 0xE03131, 0x2F9E44, 0x1971C2];
    static readonly uint[] DarkStrokes = [0xFFFFFF, 0xA5D8FF, 0xFFA8A8, 0xFFEC99];
    static readonly uint[] LightFills = [ToolSettings.NoFill, 0xFFC9C9, 0xB2F2BB, 0xA5D8FF, 0xFFEC99];
    static readonly uint[] DarkFills = LightFills.Select(c => c == ToolSettings.NoFill ? c : ForPaper(c)).ToArray();
    public static readonly Color Accent = Color.FromArgb(255, 0x69, 0x65, 0xDB);

    public static uint[] StrokesFor(bool dark) => dark ? DarkStrokes : LightStrokes;
    public static uint[] FillsFor(bool dark) => dark ? DarkFills : LightFills;

    public static Color Background(bool dark) =>
        dark ? Color.FromArgb(255, 0x12, 0x12, 0x12) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    /// <summary>After the board changes theme, a palette colour becomes the same slot of the new palette.</summary>
    public static void FitToTheme(ToolSettings s)
    {
        s.PenColor = Swap(s.PenColor, StrokesFor(!s.BoardDark), StrokesFor(s.BoardDark));
        s.FillColor = Swap(s.FillColor, FillsFor(!s.BoardDark), FillsFor(s.BoardDark));
    }

    static uint Swap(uint c, uint[] from, uint[] to)
    {
        int i = Array.IndexOf(from, c);
        return i < 0 ? c : to[i];
    }

    /// <summary>
    /// Excalidraw's dark-mode filter (CSS invert(93%) hue-rotate(180deg)): turns light chalk on a dark
    /// board into dark ink on white paper, keeping the hue. Used when a dark board is exported.
    /// </summary>
    public static uint ForPaper(uint rgb)
    {
        float Invert(uint c) => c / 255f * 0.07f + (1 - c / 255f) * 0.93f;
        float r = Invert((rgb >> 16) & 255), g = Invert((rgb >> 8) & 255), b = Invert(rgb & 255);
        uint B(float v) => (uint)MathF.Round(Math.Clamp(v, 0, 1) * 255);
        return (B(-0.574f * r + 1.430f * g + 0.144f * b) << 16)
             | (B(0.426f * r + 0.430f * g + 0.144f * b) << 8)
             | B(0.426f * r + 1.430f * g - 0.856f * b);
    }
}
