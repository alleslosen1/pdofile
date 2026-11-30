using System.Numerics;
using Pdofile.Board;
using Pdofile.Ink;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Windows.Foundation;
using Windows.UI;

namespace Pdofile.View;

// Blackboard mode: no PDF behind the ink, just one very large page starting at the centre.
// The rest of the view (ink tiles, tools, undo) works on it exactly as on a PDF page.
public sealed partial class DocumentView
{
    const float BoardSize = 40000f;
    const float GridStep = 20f;

    bool _board;
    bool _boardNeedsFit;
    int _roughSeed;

    public void LoadBoard(InkStore store)
    {
        Unload();
        _board = true;
        _store = store;
        store.Changed += OnStoreChanged;
        _canvas.ClearColor = BoardTheme.Background(Settings.BoardDark);
        _size = [new Vector2(BoardSize, BoardSize)];
        _pageTop = [0f];
        _pageLeft = [0f];
        _docW = _docH = BoardSize;
        _fitWidth = false;
        _boardNeedsFit = ViewW <= 1;
        FitBoard();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void BoardThemeChanged()
    {
        if (!_board) return;
        _canvas.ClearColor = BoardTheme.Background(Settings.BoardDark);
        ResetTiles();
        Invalidate();
    }

    void ClampBoard()
    {
        _offX = Math.Clamp(_offX, 0, MathF.Max(0, _docW - ViewW / _px));
        _offY = Math.Clamp(_offY, 0, MathF.Max(0, _docH - ViewH / _px));
    }

    /// <summary>Shows everything on the board, at no more than 100%; an empty board opens at its centre.</summary>
    void FitBoard()
    {
        var b = Box.Empty;
        foreach (var s in _store!.PageStrokes(0)) b.Include(s.Bounds);
        float px = BasePx;
        var center = new Vector2(BoardSize / 2);
        if (!b.IsEmpty)
        {
            float m = 64 * Dpi;
            px = MathF.Min(px, MathF.Min((ViewW - 2 * m) / MathF.Max(1, b.Width), (ViewH - 2 * m) / MathF.Max(1, b.Height)));
            center = b.Center;
        }
        _px = MathF.Round(Math.Clamp(px, BasePx * 0.1f, BasePx * 8f) * 1000) / 1000;
        _offX = center.X - ViewW / _px / 2;
        _offY = center.Y - ViewH / _px / 2;
        Clamp();
        Invalidate();
        RaiseView();
    }

    void DrawBoard(CanvasDrawingSession ds, CanvasDevice dev, int level)
    {
        DrawBoardGrid(ds);
        if (!_store!.HasStrokes(0) && !_inkByPage.ContainsKey(0) && _wetHl == null) return;
        var o = PageOrigin(0);
        int W = PageW(0), H = PageH(0);
        int vx0 = Math.Max(0, (int)-o.X), vy0 = Math.Max(0, (int)-o.Y);
        int vx1 = Math.Min(W, ViewW - (int)o.X), vy1 = Math.Min(H, ViewH - (int)o.Y);
        if (vx1 <= vx0 || vy1 <= vy0) return;
        // There is no page to multiply onto, and on a dark board a multiply would vanish.
        float hlOpacity = Settings.BoardDark ? 0.45f : 1f;
        for (int ty = vy0 / Tile; ty <= (vy1 - 1) / Tile; ty++)
        for (int tx = vx0 / Tile; tx <= (vx1 - 1) / Tile; tx++)
        {
            var it = GetInkTile(dev, 0, level, tx, ty, W, H);
            if (it.Full)
            {
                DrawInkFallback(ds, 0, o, it);
                continue;
            }
            var dst = new Rect(o.X + tx * Tile, o.Y + ty * Tile, it.W, it.H);
            if (it.Hl != null) ds.DrawImage(it.Hl, dst, PxRect(it.Hl), hlOpacity, CanvasImageInterpolation.NearestNeighbor);
            if (it.Pen != null) ds.DrawImage(it.Pen, dst, PxRect(it.Pen), 1, CanvasImageInterpolation.NearestNeighbor);
        }
    }

    void DrawBoardGrid(CanvasDrawingSession ds)
    {
        if (!Settings.BoardGrid) return;
        float step = GridStep;
        while (step * _px < 10 * Dpi) step *= 5;
        step *= _px;
        byte tone = Settings.BoardDark ? (byte)255 : (byte)0;
        Color minor = ColorHelper.FromArgb(14, tone, tone, tone), major = ColorHelper.FromArgb(32, tone, tone, tone);
        var o = PageOrigin(0);
        for (int k = (int)MathF.Floor(-o.X / step); k * step + o.X < ViewW; k++)
        {
            float x = MathF.Round(o.X + k * step) + 0.5f;
            ds.DrawLine(x, 0, x, ViewH, k % 5 == 0 ? major : minor, 1);
        }
        for (int k = (int)MathF.Floor(-o.Y / step); k * step + o.Y < ViewH; k++)
        {
            float y = MathF.Round(o.Y + k * step) + 0.5f;
            ds.DrawLine(0, y, ViewW, y, k % 5 == 0 ? major : minor, 1);
        }
    }
}
