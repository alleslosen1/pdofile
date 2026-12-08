using System.Text.Json;

namespace Pdofile;

public enum Tool { Pen, Highlighter, Eraser, Lasso, Hand, Line, Arrow, Rect, Ellipse, Axes, Diamond }

public enum FillStyle { Hachure, Cross, Solid }

public sealed class ToolSettings
{
    public Tool Tool { get; set; } = Tool.Pen;
    public uint PenColor { get; set; } = 0x000000;
    public float PenWidth { get; set; } = 1.6f;
    public uint HlColor { get; set; } = 0xFFF176;
    /// <summary>Last colour chosen from the colour wheel, shown as an extra swatch.</summary>
    public uint PenCustomColor { get; set; } = 0x7B1FA2;
    public uint HlCustomColor { get; set; } = 0xFFCC80;
    public float HlWidth { get; set; } = 12f;
    /// <summary>Eraser radius in screen DIPs, so it feels the same at any zoom.</summary>
    public float EraserRadius { get; set; } = 10f;
    public bool EraserWholeStroke { get; set; }
    public int Smoothing { get; set; } = 2;
    public bool Pressure { get; set; } = true;
    public bool HoldToShape { get; set; } = true;
    public int AxesUnits { get; set; } = 5;
    public bool AxesGrid { get; set; }
    public bool AxesFirstQuadrant { get; set; }
    public bool RulerVisible { get; set; }

    // Blackboard only: PDF tabs and blackboards each have their own ToolSettings.
    public const uint NoFill = 0xFFFFFFFF;
    /// <summary>0 = clean lines, 1 = hand-drawn, 2 = very loose.</summary>
    public int Sloppiness { get; set; } = 1;
    public uint FillColor { get; set; } = NoFill;
    public FillStyle FillStyle { get; set; }
    public bool BoardGrid { get; set; }
    public bool BoardDark { get; set; } = true;

    public static bool IsShapeTool(Tool t) => t is Tool.Line or Tool.Arrow or Tool.Rect or Tool.Ellipse or Tool.Axes or Tool.Diamond;

    static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string FilePath => Path.Combine(AppData, "Pdofile", "settings.json");
    static string BoardFilePath => Path.Combine(AppData, "Pdofile", "board-settings.json");
    // Settings written before the app was renamed.
    static string OldFilePath => Path.Combine(AppData, "InkPDF", "settings.json");

    public static ToolSettings Load()
    {
        try
        {
            string path = File.Exists(FilePath) ? FilePath : OldFilePath;
                return JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(path)) ?? new ToolSettings();
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        return new ToolSettings();
    }

    public static ToolSettings LoadBoard()
    {
        try
        {
            if (File.Exists(BoardFilePath))
                return JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(BoardFilePath)) ?? NewBoard();
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        return NewBoard();
    }

    static ToolSettings NewBoard() => new() { PenColor = 0xFFFFFF, PenCustomColor = 0xD0BFFF };

    public void Save() => Write(FilePath);

    public void SaveBoard() => Write(BoardFilePath);

    void Write(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch
        {
            // Settings are a convenience; never fail because of them.
        }
    }
}
