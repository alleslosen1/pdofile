using System.Diagnostics;
using System.Numerics;
using System.Text;
using Pdofile.Board;
using Pdofile.Ink;
using Pdofile.Pdf;

namespace Pdofile;

// Hidden test mode:  Pdofile.exe --selftest <in.pdf> <out.pdf> <log.txt> [--keep]
// Fills page 1 with dense synthetic handwriting, drags the eraser across it while timing
// every frame, adds shapes and highlights, saves, reopens and checks the ink round-trips.
public sealed partial class MainWindow
{
    internal async Task RunSelfTest(string input, string output, string logPath, bool keepOpen)
    {
        var log = new StringBuilder();
        void L(string s) { log.AppendLine(s); Debug.WriteLine(s); }
        try
        {
            Recovery.Delete(input);   // never stop at a recovery prompt
            await OpenPath(input);
            if (Store == null || Engine == null) throw new Exception("open failed");
            // Read the ink that already exists in the file (e.g. from other apps) on every page.
            var store = Store;
            var sw = Stopwatch.StartNew();
            Engine.PreImport(Enumerable.Range(0, Engine.PageCount));
            await WaitFor(() => Enumerable.Range(0, store.PageCount).All(store.IsAcknowledged), 60000);
            for (int i = 0; i < 5; i++) await DocView.NextFrame();
            var existing = Enumerable.Range(0, store.PageCount).Where(p => store.HasStrokes(p)).ToList();
            L($"open: pages={Engine.PageCount}, existing ink read on all pages in {sw.ElapsedMilliseconds} ms: " +
              (existing.Count == 0 ? "none" : string.Join(", ", existing.Select(p => $"p{p + 1}={store.PageStrokes(p).Count}"))));
            _inkPage = existing.Where(p => p > 1).OrderByDescending(p => store.PageStrokes(p).Count).Select(p => (int?)p).FirstOrDefault();

            // Dense handwriting-like strokes over page 1.
            var rnd = new Random(7);
            var strokes = new List<Stroke>();
            var size = Engine.PageSizes[0];
            for (float y = 40; y < size.Y - 40; y += 9)
            for (float x = 40; x < size.X - 40; x += 9)
            {
                var pts = new InkPoint[24];
                float px = x, py = y, ang = (float)(rnd.NextDouble() * Math.PI * 2);
                for (int k = 0; k < pts.Length; k++)
                {
                    ang += (float)(rnd.NextDouble() - 0.5) * 1.2f;
                    px += MathF.Cos(ang) * 0.6f;
                    py += MathF.Sin(ang) * 0.6f;
                    pts[k] = new InkPoint(px, py, 0.5f + 0.35f * MathF.Sin(k * 0.4f));
                }
                strokes.Add(new Stroke { Page = 0, Points = pts, Color = 0x1E5BD8, Seq = Store.NextSeq() });
            }
            sw.Restart();
            DocView.TestCommit(strokes);
            var (maxF, frames) = await DrainInk();
            L($"added {strokes.Count} strokes; fully drawn after {sw.ElapsedMilliseconds} ms over {frames} frames, worst frame {maxF:0.0} ms");

            sw.Restart();
            DocView.ZoomBy(1.25f);
            (maxF, frames) = await DrainInk();
            L($"zoom step: ink redrawn after {sw.ElapsedMilliseconds} ms over {frames} frames, worst frame {maxF:0.0} ms");
            DocView.ZoomBy(1 / 1.25f);
            await DrainInk();

            // Idle frames (nothing dirty) should be cheap: just blits.
            var idle = new List<double>();
            for (int i = 0; i < 10; i++) { await DocView.NextFrame(); idle.Add(DocView.LastDrawMs); }
            L($"idle frame: avg {idle.Average():0.00} ms, max {idle.Max():0.00} ms");

            // Eraser drag across the middle of the page in small steps, like a pointer would.
            var cb = new ChangeBuilder();
            var eraseMs = new List<double>();
            var frameMs = new List<double>();
            float ey = size.Y / 2, r = 6f;
            Vector2 last = new(30, ey);
            for (int i = 1; i <= 120; i++)
            {
                var cur = new Vector2(30 + (size.X - 60) * i / 120f, ey + 20 * MathF.Sin(i * 0.2f));
                var t = Stopwatch.StartNew();
                Eraser.Erase(Store, 0, last, cur, r, false, cb);
                eraseMs.Add(t.Elapsed.TotalMilliseconds);
                await DocView.NextFrame();
                frameMs.Add(DocView.LastDrawMs);
                last = cur;
            }
            var change = cb.Build();
            DocView.TestPushChange(change);
            L($"erase step: avg {eraseMs.Average():0.000} ms, max {eraseMs.Max():0.000} ms");
            L($"erase frame (dirty-tile redraw): avg {frameMs.Average():0.00} ms, p95 {Pct(frameMs, 0.95):0.00} ms, max {frameMs.Max():0.00} ms");
            L($"erase change: removed {change.Removed.Count}, added pieces {change.Added.Count}");

            // Undo / redo of the whole drag.
            int before = Store.PageStrokes(0).Count;
            DocView.Undo();
            int undone = Store.PageStrokes(0).Count;
            DocView.Redo();
            L($"undo/redo: {before} -> {undone} -> {Store.PageStrokes(0).Count} (expect {strokes.Count} after undo)");

            // Shapes + highlighter on page 2.
            int p2 = Math.Min(1, Engine.PageCount - 1);
            var shapes = new List<Stroke>();
            shapes.AddRange(Shapes.Axes(p2, new Box(100, 100, 400, 400), 5, true, false, 0.8f, 0));
            shapes.AddRange(Shapes.Arrow(p2, new(100, 500), new(300, 450), 0.8f, 0xD32F2F));
            shapes.AddRange(Shapes.Ellipse(p2, new(450, 600), 60, 40, 0.8f, 0x2E7D32));
            int g = Stroke.NewGroup();
            DocView.TestCommit(shapes.Select(s => s.Clone(group: g, seq: Store.NextSeq())).ToList());
            DocView.TestCommit([new Stroke
            {
                Page = p2, Kind = StrokeKind.Highlighter, Color = 0xFFF176, Seq = Store.NextSeq(),
                Points = [new(80, 180, 6), new(200, 182, 6), new(330, 179, 6)],
            }]);
            await DocView.NextFrame();

            var expect = new Dictionary<int, int>();
            for (int i = 0; i < Engine.PageCount; i++) expect[i] = Store.PageStrokes(i).Count;
            sw.Restart();
            bool saved = await Save(output);
            L($"save: ok={saved} {sw.ElapsedMilliseconds} ms, size {new FileInfo(output).Length / 1024} KB");

            // Reopen the saved file in a fresh engine and read the ink back.
            using var e2 = await PdfEngine.OpenAsync(output);
            var got = new Dictionary<int, List<Stroke>>();
            var tcs = new TaskCompletionSource();
            e2.InkImported += (page, list) => { lock (got) { got[page] = list; if (got.Count == e2.PageCount) tcs.TrySetResult(); } };
            e2.PreImport(Enumerable.Range(0, e2.PageCount));
            await Task.WhenAny(tcs.Task, Task.Delay(10000));
            bool ok = true;
            foreach (var (page, n) in expect)
            {
                int m = got.TryGetValue(page, out var l) ? l.Count : -1;
                if (n != 0 || m != 0) L($"roundtrip page {page + 1}: saved {n}, reloaded {m}{(n == m ? "" : "   <-- MISMATCH")}");
                ok &= n == m;
            }
            var hl = got.GetValueOrDefault(p2)?.Count(s => s.Kind == StrokeKind.Highlighter) ?? 0;
            var groups = got.GetValueOrDefault(p2)?.Where(s => s.Group != 0).Select(s => s.Group).Distinct().Count() ?? 0;
            L($"page {p2 + 1}: highlighters {hl} (expect 1), shape groups {groups} (expect 1)");
            ok &= hl == 1 && groups == 1;
            ok &= await TestTabsAndBoard(L, input, output, keepOpen);
            L(ok ? "RESULT: PASS" : "RESULT: FAIL");
        }
        catch (Exception ex)
        {
            L("RESULT: ERROR " + ex);
        }
        if (keepOpen && DocView.PageCount > 1)
        {
            // Show existing third-party ink if the file had any, otherwise the shapes page.
            DocView.GoToPage(_inkPage ?? 1);
            for (int i = 0; i < 30 && Engine != null; i++) await DocView.NextFrame();
            await Task.Delay(500);
            await DocView.NextFrame();
        }
        await File.WriteAllTextAsync(logPath, log.ToString());
        if (!keepOpen)
        {
            foreach (var t in _tabs) t.SavedVersion = t.Store.Version;
            Close();
        }
    }

    async Task<bool> TestTabsAndBoard(Action<string> L, string input, string output, bool keepOpen)
    {
        bool ok = true;
        void Check(string what, bool pass)
        {
            L($"{what}: {(pass ? "ok" : "FAILED")}");
            ok &= pass;
        }

        // Two documents rendering at once: PDFium must never be entered from both workers together.
        using (var a = await PdfEngine.OpenAsync(input))
        using (var b = await PdfEngine.OpenAsync(output))
        {
            a.Device = b.Device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
            List<TileKey> Keys(PdfEngine e) => Enumerable.Range(0, e.PageCount)
                .SelectMany(p => new[] { new TileKey(p, TileKey.Preview, 0, 0), new TileKey(p, 2000, 0, 0), new TileKey(p, 2000, 1, 0), new TileKey(p, 2000, 0, 1) }).ToList();
            var ka = Keys(a);
            var kb = Keys(b);
            int want = ka.Count + kb.Count;
            var sw = Stopwatch.StartNew();
            a.SetWanted(ka.ToList());
            b.SetWanted(kb.ToList());
            await WaitFor(() => ka.All(a.Tiles.ContainsKey) && kb.All(b.Tiles.ContainsKey), 60000);
            Check($"two engines rendered {a.Tiles.Count + b.Tiles.Count}/{want} tiles concurrently in {sw.ElapsedMilliseconds} ms", a.Tiles.Count + b.Tiles.Count == want);
        }

        // Left / Right snap between page tops.
        DocView.GoToPage(0);
        DocView.StepPage(1);
        bool next = DocView.TestPageAtTop(1);
        DocView.ScrollByScreens(0.15f);
        DocView.StepPage(-1);
        bool backToTop = DocView.TestPageAtTop(1);
        DocView.StepPage(-1);
        bool prev = DocView.TestPageAtTop(0);
        DocView.StepPage(-1);
        Check("arrow keys snap to page tops", next && backToTop && prev && DocView.TestPageAtTop(0));

        // Tabs.
        var first = _active!;
        await OpenPath(first.Path!);
        Check("reopening an open file shows its tab", _tabs.Count == 1 && _active == first);
        await WaitFor(() => first.Engine!.Tiles.Count > 0, 10000);
        await OpenPath(input);
        var second = _active!;
        Check("second PDF opens in its own tab", _tabs.Count == 2 && second != first && second.View != first.View && second.Engine != first.Engine);
        await Task.Delay(300);
        Check($"hidden tab gave back its tiles ({first.Engine!.Tiles.Count} left)", first.Engine.Tiles.Count <= 1);
        for (int i = 0; i < 5; i++) await DocView.NextFrame();
        await WaitFor(() => second.Engine!.Tiles.Count > 0, 10000);
        Check("active tab renders", second.Engine!.Tiles.Count > 0);
        CycleTab(1);
        Check("cycling tabs wraps round", _active == first);
        await CloseTab(second);
        Check("closing a clean tab", _tabs.Count == 1 && _active == first);

        // Blackboard.
        await NewBoard();
        var board = _active!;
        Check("new blackboard tab", board.IsBoard && OnBoard && !board.IsDirty && board.Path == null);
        var store = board.Store;
        var style = new ToolSettings { PenColor = 0x1E1E1E, PenWidth = 1.6f, Sloppiness = 1, FillColor = 0xA5D8FF };
        var repeat1 = RoughShapes.FromDrag(Tool.Rect, 0, new(100, 100), new(300, 200), false, style, 42);
        var repeat2 = RoughShapes.FromDrag(Tool.Rect, 0, new(100, 100), new(300, 200), false, style, 42);
        Check("same seed gives the same wobble", repeat1.Count == repeat2.Count && repeat1.Zip(repeat2).All(p => p.First.Points[0].X == p.Second.Points[0].X));
        Check("white chalk exports as near-black ink", BoardTheme.ForPaper(0xFFFFFF) == 0x121212);
        var themed = new ToolSettings { BoardDark = true, PenColor = BoardTheme.StrokesFor(false)[3], FillColor = BoardTheme.FillsFor(false)[2] };
        BoardTheme.FitToTheme(themed);
        Check("palette colours follow the board theme", themed.PenColor == BoardTheme.StrokesFor(true)[3] && themed.FillColor == BoardTheme.FillsFor(true)[2]);

        void Shape(Tool t, Vector2 a, Vector2 b, ToolSettings st, int seed)
        {
            var parts = RoughShapes.FromDrag(t, 0, a, b, false, st, seed);
            int g = Stroke.NewGroup();
            DocView.TestCommit(parts.Select(p => p.Clone(group: g, seq: store.NextSeq())).ToList());
        }
        float o = 20000;
        Shape(Tool.Rect, new(o - 330, o - 150), new(o - 130, o - 30), style, 1);
        var red = new ToolSettings { PenColor = 0xE03131, PenWidth = 1.6f, Sloppiness = 2, FillColor = 0xFFC9C9, FillStyle = FillStyle.Cross };
        Shape(Tool.Diamond, new(o - 60, o - 170), new(o + 130, o - 10), red, 2);
        var green = new ToolSettings { PenColor = 0x2F9E44, PenWidth = 3.2f, Sloppiness = 1, FillColor = 0xB2F2BB, FillStyle = FillStyle.Solid };
        Shape(Tool.Ellipse, new(o + 200, o - 160), new(o + 390, o - 20), green, 3);
        var plain = new ToolSettings { PenColor = 0x1E1E1E, PenWidth = 1.6f, Sloppiness = 1 };
        Shape(Tool.Arrow, new(o - 130, o - 90), new(o - 60, o - 90), plain, 4);
        Shape(Tool.Arrow, new(o + 130, o - 90), new(o + 200, o - 90), plain, 5);
        Shape(Tool.Line, new(o - 330, o + 50), new(o + 390, o + 50), new ToolSettings { PenColor = 0x1971C2, PenWidth = 1.6f, Sloppiness = 0 }, 6);
        var wave = new InkPoint[60];
        for (int i = 0; i < wave.Length; i++) wave[i] = new InkPoint(o - 330 + i * 12, o + 120 + 34 * MathF.Sin(i * 0.3f), 0.8f + 0.3f * MathF.Sin(i * 0.4f));
        DocView.TestCommit([new Stroke { Page = 0, Points = wave, Color = 0x1E1E1E, Seq = store.NextSeq() }]);
        DocView.TestCommit([new Stroke { Page = 0, Kind = StrokeKind.Highlighter, Color = 0xFFF176, Seq = store.NextSeq(), Points = [new(o - 200, o + 120, 7), new(o + 200, o + 122, 7)] }]);
        await DrainInk();
        int n = store.PageStrokes(0).Count;
        Check($"blackboard holds {n} strokes, unsaved", n > 100 && board.IsDirty);

        int beforeUndo = n;
        DocView.Undo();
        int afterUndo = store.PageStrokes(0).Count;
        DocView.Redo();
        Check("undo and redo on the board", afterUndo == beforeUndo - 1 && store.PageStrokes(0).Count == beforeUndo);

        // An untitled board has no path, so its journal needs its own key and a startup scan.
        WriteRecovery();
        await WaitFor(() => Recovery.UntitledBoards().Contains(board.UntitledKey), 5000);
        Check("untitled board is journalled", Recovery.TryRead(board.UntitledKey, 1)?[0].Count == n);

        var order = store.PageStrokes(0).OrderBy(s => s.Seq).ToList();
        string dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        string boardPath = Path.Combine(dir, "selftest" + BoardFile.Extension);
        string exportPath = Path.Combine(dir, "selftest-board.pdf");
        Check("saving the board", await Save(board, boardPath) && !board.IsDirty && board.Path == boardPath);
        await Task.Delay(100);
        Check("saving clears the untitled journal", !Recovery.UntitledBoards().Contains(board.UntitledKey));

        var read = BoardFile.Read(boardPath);
        Check($"board round trip: {read.Count} strokes", read.Count == n
            && read.Select(s => s.Color).SequenceEqual(order.Select(s => s.Color))
            && read.Select(s => s.IsFill).SequenceEqual(order.Select(s => s.IsFill))
            && read.Select(s => s.Kind).SequenceEqual(order.Select(s => s.Kind))
            && read.Where(s => s.Group != 0).Select(s => s.Group).Distinct().Count() == order.Where(s => s.Group != 0).Select(s => s.Group).Distinct().Count());
        Check("fills survive the round trip", read.Any(s => s.IsFill));

        await CloseTab(board);
        Check("closing a saved board", _tabs.Count == 1 && !_tabs.Contains(board));
        Recovery.Delete(boardPath);   // never stop at a recovery prompt
        await OpenPath(boardPath);
        board = _active!;
        Check("reopened board", board.IsBoard && board.Store.PageStrokes(0).Count == n && !board.IsDirty);
        await DrainInk();
        Check($"reopened board fits the view at {DocView.ZoomPercent:0}%", DocView.ZoomPercent <= 100.5f && DocView.ZoomPercent > 10);

        await PdfEngine.ExportBoardAsync(board.Store.PageStrokes(0).ToList(), exportPath, false);
        using (var e = await PdfEngine.OpenAsync(exportPath))
        {
            e.Device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
            var k = new TileKey(0, TileKey.Preview, 0, 0);
            int imported = -1;
            e.InkImported += (_, list) => imported = list.Count;
            e.SetWanted([k]);
            await WaitFor(() => e.Tiles.ContainsKey(k), 10000);
            var px = e.Tiles[k].GetPixelBytes();
            int inked = 0;
            for (int i = 0; i < px.Length; i += 4) if (px[i] < 200 || px[i + 1] < 200 || px[i + 2] < 200) inked++;
            Check($"exported PDF: {e.PageCount} page, {e.PageSizes[0].X:0}x{e.PageSizes[0].Y:0} pt, {inked} inked preview px, {imported} annotations left",
                e.PageCount == 1 && inked > 500 && imported == 0);
        }

        // White chalk from a dark board must still show on paper.
        string chalkPath = Path.Combine(dir, "selftest-chalk.pdf");
        await PdfEngine.ExportBoardAsync([new Stroke { Page = 0, Color = 0xFFFFFF, Points = [new(0, 0, 3), new(300, 0, 3)] }], chalkPath, true);
        using (var e = await PdfEngine.OpenAsync(chalkPath))
        {
            e.Device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
            var k = new TileKey(0, TileKey.Preview, 0, 0);
            e.SetWanted([k]);
            await WaitFor(() => e.Tiles.ContainsKey(k), 10000);
            var px = e.Tiles[k].GetPixelBytes();
            int dark = 0;
            for (int i = 0; i < px.Length; i += 4) if (px[i] < 80 && px[i + 1] < 80 && px[i + 2] < 80) dark++;
            Check($"white chalk exported from a dark board prints dark ({dark} px)", dark > 100);
        }
        File.Delete(chalkPath);

        // The gesture path a pointer takes: board tool, screen to board mapping, wobble, commit as one shape.
        var boardTool = _boardSettings.Tool;
        _boardSettings.Tool = Tool.Rect;
        int shapesBefore = board.Store.PageStrokes(0).Count;
        Vector2 from = new(o - 100, o + 200), to = new(o + 140, o + 290);
        DocView.TestDragShape(from, to);
        _boardSettings.Tool = boardTool;
        var added = board.Store.PageStrokes(0).OrderBy(s => s.Seq).Skip(shapesBefore).ToList();
        var got = Box.Empty;
        foreach (var s in added) got.Include(s.Bounds);
        Check($"dragging a rectangle: {added.Count} strokes, {got.Width:0}x{got.Height:0} pt", added.Count >= 4
            && added.Select(s => s.Group).Distinct().Count() == 1
            && MathF.Abs(got.Width - 240) < 12 && MathF.Abs(got.Height - 90) < 12 && Vector2.Distance(got.Center, (from + to) / 2) < 6);
        DocView.Undo();
        Check("undoing the drag removes the whole shape", board.Store.PageStrokes(0).Count == shapesBefore);

        string names = "C:\\d\0a.pdf\0b.pdf\0\0";
        IntPtr buf = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(names);
        string[] many = Win32.ReadNames(buf);
        System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
        buf = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("C:\\d\\one.pdf\0\0");
        string[] one = Win32.ReadNames(buf);
        System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
        Check("file dialog names", many.SequenceEqual(new[] { "C:\\d\\a.pdf", "C:\\d\\b.pdf" }) && one.SequenceEqual(new[] { "C:\\d\\one.pdf" }));

        if (!keepOpen)
        {
            File.Delete(boardPath);
            File.Delete(exportPath);
        }
        return ok;
    }

    /// <summary>Draws frames until no ink tiles are pending; returns the worst frame time and frame count.</summary>
    async Task<(double maxMs, int frames)> DrainInk()
    {
        double max = 0;
        int n = 0;
        do
        {
            await DocView.NextFrame();
            max = Math.Max(max, DocView.LastDrawMs);
            n++;
        } while (DocView.InkPending && n < 2000);
        return (max, n);
    }

    int? _inkPage;

    static double Pct(List<double> v, double p)
    {
        var s = v.OrderBy(x => x).ToList();
        return s[Math.Min(s.Count - 1, (int)(p * s.Count))];
    }

    static async Task WaitFor(Func<bool> cond, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }
}
