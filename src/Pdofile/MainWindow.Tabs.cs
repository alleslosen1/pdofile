using Pdofile.Board;
using Pdofile.Ink;
using Pdofile.Pdf;
using Pdofile.View;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Pdofile;

// Tabs: every open PDF or blackboard has its own view, ink store and undo history;
// only the active tab is shown and allowed to hold tiles.
public sealed partial class MainWindow
{
    readonly List<DocumentTab> _tabs = new();
    readonly SemaphoreSlim _openGate = new(1, 1);
    DocumentTab? _active;
    int _boardCount;

    DocumentView DocView => _active?.View ?? EmptyView;
    PdfEngine? Engine => _active?.Engine;
    InkStore? Store => _active?.Store;
    bool OnBoard => _active?.IsBoard == true;

    // ---- opening -----------------------------------------------------------------------

    async void Open_Click(object sender, RoutedEventArgs e) => await OpenDialog();
    async void NewBoard_Click(object sender, RoutedEventArgs e) => await NewBoard();

    async Task OpenDialog()
    {
        foreach (var p in Win32.PickDocuments(_hwnd, _active?.Path, "Open")) await OpenPath(p);
    }

    /// <summary>Opens a file in a new tab, or shows its tab if it is already open.</summary>
    async Task OpenPath(string path)
    {
        // One at a time: each open can ask about crash recovery, and that answer must not be skipped.
        await _openGate.WaitAsync();
        try
        {
            if (TabFor(path) is { } open) Activate(open);
            else if (BoardFile.IsBoardPath(path)) await OpenBoard(path);
            else await OpenPdf(path);
        }
        finally
        {
            _openGate.Release();
        }
    }

    DocumentTab? TabFor(string path)
    {
        string full = Path.GetFullPath(path);
        return _tabs.FirstOrDefault(t => t.Path != null && string.Equals(Path.GetFullPath(t.Path), full, StringComparison.OrdinalIgnoreCase));
    }

    async Task OpenPdf(string path)
    {
        PdfEngine engine;
        try
        {
            engine = await PdfEngine.OpenAsync(path);
        }
        catch (Exception ex)
        {
            await ShowMessage("Can't open this PDF", ex.Message);
            return;
        }
        var store = new InkStore(engine.PageCount);
        var tab = await AddTab(store, engine, path);
        tab.View.Load(engine, store);
        await OfferRecovery(tab);
        DocView.FocusCanvas();
    }

    async Task OpenBoard(string path)
    {
        List<Stroke> strokes;
        try
        {
            strokes = await Task.Run(() => BoardFile.Read(path));
        }
        catch (Exception ex)
        {
            await ShowMessage("Can't open this blackboard", ex.Message);
            return;
        }
        var store = new InkStore(1);
        store.ReceiveImport(0, strokes);
        var tab = await AddTab(store, null, path);
        tab.View.LoadBoard(store);
        await OfferRecovery(tab);
    }

    async Task NewBoard()
    {
        var store = new InkStore(1);
        store.Acknowledge(0);
        var tab = await AddTab(store, null, null);
        tab.View.LoadBoard(store);
    }

    async Task<DocumentTab> AddTab(InkStore store, PdfEngine? engine, string? path, string? untitledKey = null)
    {
        var view = new DocumentView { Settings = engine == null ? _boardSettings : _pdfSettings };
        var tab = new DocumentTab
        {
            View = view,
            Store = store,
            Engine = engine,
            Path = path,
            SavedVersion = store.Version,
            UntitledName = path == null ? $"Blackboard {++_boardCount}" : "",
            UntitledKey = untitledKey ?? (path == null ? Recovery.NewUntitledKey() : ""),
        };
        view.ViewChanged += (_, _) => { if (tab == _active) UpdateStatus(); };
        view.SelectionChanged += (_, _) => { if (tab == _active && tab.IsBoard) SyncBoard(); };
        view.InkEdited += (_, _) =>
        {
            tab.JournalPending = true;
            UpdateTab(tab);
            _recoveryTimer.Stop();
            _recoveryTimer.Start();
        };
        BuildHeader(tab);
        _tabs.Add(tab);
        ViewHost.Children.Add(view);
        TabStrip.Children.Add(tab.Header);
        Activate(tab);
        await view.WhenReady();
        return tab;
    }

    void Activate(DocumentTab? tab)
    {
        if (_active == tab) return;
        if (_active != null)
        {
            _active.View.Suspend();
            _active.View.Visibility = Visibility.Collapsed;
        }
        _active = tab;
        _settings = tab?.IsBoard == true ? _boardSettings : _pdfSettings;
        if (tab != null)
        {
            tab.View.Visibility = Visibility.Visible;
            tab.View.Resume();
        }
        EmptyView.Visibility = tab == null ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = tab == null ? Visibility.Visible : Visibility.Collapsed;

        bool board = OnBoard;
        var pdfChrome = board ? Visibility.Collapsed : Visibility.Visible;
        TopBar.Visibility = ToolRail.Visibility = NavRail.Visibility = pdfChrome;
        RailColumn.Width = NavColumn.Width = new GridLength(board ? 0 : 56);
        BoardUi.Visibility = board ? Visibility.Visible : Visibility.Collapsed;
        ExportItem.Text = board ? "Export as PDF…" : "Export flattened copy (for students)…";

        foreach (var t in _tabs) StyleHeader(t);
        tab?.Header.StartBringIntoView();
        SyncToolbar();
        UpdateStatus();
        UpdateTitle();
        // After layout: a view that was collapsed can't take focus yet.
        DispatcherQueue.TryEnqueue(() => DocView.FocusCanvas());
    }

    void CycleTab(int direction)
    {
        if (_active == null || _tabs.Count < 2) return;
        Activate(_tabs[(_tabs.IndexOf(_active) + direction + _tabs.Count) % _tabs.Count]);
    }

    // ---- tab strip -----------------------------------------------------------------------

    void BuildHeader(DocumentTab tab)
    {
        var title = new TextBlock { FontSize = 13, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button
        {
            Style = (Style)Root.Resources["BarButton"],
            MinWidth = 0,
            Padding = new Thickness(5),
            Content = new FontIcon { Glyph = "", FontSize = 9 },
        };
        ToolTipService.SetToolTip(close, "Close tab (Ctrl+W)");
        close.Click += async (_, _) => await CloseTab(tab);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new FontIcon
        {
            Glyph = tab.IsBoard ? "" : "",
            FontSize = 13,
            Foreground = new SolidColorBrush(tab.IsBoard ? ColorHelper.FromArgb(255, 0xA8, 0xA5, 0xFF) : ColorHelper.FromArgb(255, 0xE5, 0x53, 0x4B)),
        });
        row.Children.Add(title);
        row.Children.Add(close);
        var header = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Margin = new Thickness(0, 6, 2, 0),
            Padding = new Thickness(12, 0, 4, 0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        header.PointerPressed += async (_, e) =>
        {
            var props = e.GetCurrentPoint(header).Properties;
            if (props.IsMiddleButtonPressed) await CloseTab(tab);
            else if (props.IsLeftButtonPressed && _tabs.Contains(tab)) Activate(tab);
        };
        header.PointerEntered += (_, _) => { if (tab != _active) header.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 0x2A, 0x2A, 0x2A)); };
        header.PointerExited += (_, _) => StyleHeader(tab);
        tab.Header = header;
        tab.HeaderTitle = title;
        UpdateTab(tab);
    }

    void StyleHeader(DocumentTab tab) =>
        tab.Header.Background = tab == _active ? (Brush)Root.Resources["TabBrush"] : new SolidColorBrush(Colors.Transparent);

    void UpdateTab(DocumentTab tab)
    {
        tab.HeaderTitle.Text = tab.Title + (tab.IsDirty ? "  ●" : "");
        if (tab == _active) UpdateTitle();
    }

    void UpdateTitle()
    {
        Title = _active == null ? "pdofile" : $"{(_active.IsDirty ? "● " : "")}{_active.Title} — pdofile";
    }

    /// <summary>Keeps the tabs from pushing the drag area and the caption buttons off the title bar.</summary>
    void LimitTabStrip()
    {
        const double minDragArea = 64, addButton = 44;
        double used = MenuButton.ActualWidth + AppName.ActualWidth + AppName.Margin.Left + AppName.Margin.Right + CaptionColumn.ActualWidth + 6;
        TabScroll.MaxWidth = Math.Max(0, TitleBar.ActualWidth - used - addButton - minDragArea);
    }

    // ---- closing -----------------------------------------------------------------------

    async void Close_Click(object sender, RoutedEventArgs e) => await CloseActive();

    async Task CloseActive()
    {
        if (_active != null) await CloseTab(_active);
    }

    async Task CloseTab(DocumentTab tab)
    {
        if (tab.Busy || !_tabs.Contains(tab) || !await ConfirmUnsaved(tab) || !_tabs.Contains(tab)) return;
        int i = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        TabStrip.Children.Remove(tab.Header);
        if (_active == tab) Activate(_tabs.Count == 0 ? null : _tabs[Math.Min(i, _tabs.Count - 1)]);
        DisposeTab(tab);
    }

    void DisposeTab(DocumentTab tab)
    {
        tab.View.Release();
        ViewHost.Children.Remove(tab.View);
        tab.Engine?.Dispose();
    }

    /// <summary>Returns false if the user cancelled.</summary>
    async Task<bool> ConfirmUnsaved(DocumentTab tab)
    {
        if (!tab.IsDirty) return true;
        Activate(tab);
        var result = await ThreeWay("Save changes?", $"Save your changes to \"{tab.Title}\"?");
        if (result == ContentDialogResult.Primary) return await Save(tab, null);
        if (result == ContentDialogResult.Secondary)
        {
            Recovery.Delete(tab.JournalKey);
            tab.SavedVersion = tab.Store.Version;
            UpdateTab(tab);
            return true;
        }
        return false;
    }

    // The caption button raises this; Window.Close() doesn't, which is why Exit goes through ExitApp.
    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_closeConfirmed || !_tabs.Any(t => t.IsDirty))
        {
            ShutDown();
            return;
        }
        e.Cancel = true;
        await ExitApp();
    }

    async Task ExitApp()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            foreach (var t in _tabs.Where(t => t.IsDirty).ToList())
                if (!await ConfirmUnsaved(t)) return;
            _closeConfirmed = true;
            ShutDown();
            Close();
        }
        finally
        {
            _closing = false;
        }
    }

    void ShutDown()
    {
        _pdfSettings.Save();
        _boardSettings.SaveBoard();
        _recoveryTimer.Stop();
        foreach (var t in _tabs) DisposeTab(t);
        _tabs.Clear();
        _active = null;
    }

    // ---- saving ------------------------------------------------------------------------

    async void Save_Click(object sender, RoutedEventArgs e) => await Save(null);
    async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveAs();

    async Task SaveAs()
    {
        if (_active is not { } tab) return;
        if (await AskSavePath(tab) is { } p) await Save(tab, p);
    }

    /// <summary>Null if the user cancelled, or chose a file that's open in another tab.</summary>
    async Task<string?> AskSavePath(DocumentTab tab)
    {
        string? p = tab.IsBoard
            ? Win32.PickBoard(_hwnd, tab.Path ?? tab.UntitledName + BoardFile.Extension, "Save blackboard as")
            : Win32.PickPdf(_hwnd, tab.Path, "Save PDF as");
        if (p == null) return null;
        var other = TabFor(p);
        if (other == null || other == tab) return p;
        await ShowMessage("Choose another name", $"\"{other.Title}\" is open in another tab. Close it first, or save under a different name.");
        return null;
    }

    Task<bool> Save(string? target) => _active == null ? Task.FromResult(false) : Save(_active, target);

    async Task<bool> Save(DocumentTab tab, string? target)
    {
        if (tab.Busy) return false;
        string? path = target ?? tab.Path ?? await AskSavePath(tab);
        if (path == null) return false;
        tab.Busy = true;
        try
        {
            int version = tab.Store.Version;
            byte[] bytes;
            if (tab.Engine is { } engine)
            {
                var (strokes, ack) = tab.Store.SnapshotForSave();
                bytes = await engine.BuildPdfAsync(strokes, ack);
            }
            else bytes = BoardFile.Serialize(tab.Store);
            await Task.Run(() => FileUtil.WriteAtomic(path, bytes));
            Recovery.Delete(tab.JournalKey);
            tab.Path = path;
            tab.SavedVersion = version;
            UpdateTab(tab);
            return true;
        }
        catch (Exception ex)
        {
            string hint = ex is IOException or UnauthorizedAccessException
                ? "\n\nIf the file is open in another program, close it there and try again, or use Save as."
                : "";
            await ShowMessage("Couldn't save", ex.Message + hint);
            return false;
        }
        finally
        {
            tab.Busy = false;
        }
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_active is not { Busy: false } tab) return;
        if (tab.IsBoard)
        {
            await ExportBoard(tab);
            return;
        }
        string suggested = Path.Combine(Path.GetDirectoryName(tab.Path) ?? "", Path.GetFileNameWithoutExtension(tab.Path) + " (annotated).pdf");
        var p = Win32.PickPdf(_hwnd, suggested, "Export flattened copy");
        if (p == null) return;
        if (TabFor(p) != null)
        {
            await ShowMessage("Choose another name", "The flattened copy can't replace a file that's open in a tab.");
            return;
        }
        tab.Busy = true;
        try
        {
            var (strokes, ack) = tab.Store.SnapshotForSave();
            var bytes = await tab.Engine!.BuildPdfAsync(strokes, ack);
            await tab.Engine.ExportFlattenedAsync(bytes, p);
            await ShowMessage("Exported", $"Saved a flattened copy to:\n{p}");
        }
        catch (Exception ex)
        {
            await ShowMessage("Couldn't export", ex.Message);
        }
        finally
        {
            tab.Busy = false;
        }
    }

    async Task ExportBoard(DocumentTab tab)
    {
        if (!tab.Store.HasStrokes(0))
        {
            await ShowMessage("Nothing to export", "This blackboard is empty.");
            return;
        }
        string name = Path.GetFileNameWithoutExtension(tab.Title) + ".pdf";
        string suggested = tab.Path == null ? name : Path.Combine(Path.GetDirectoryName(tab.Path) ?? "", name);
        var p = Win32.PickPdf(_hwnd, suggested, "Export blackboard as PDF");
        if (p == null) return;
        if (TabFor(p) != null)
        {
            await ShowMessage("Choose another name", "The export can't replace a file that's open in a tab.");
            return;
        }
        tab.Busy = true;
        try
        {
            await PdfEngine.ExportBoardAsync(tab.Store.PageStrokes(0).ToList(), p, _boardSettings.BoardDark);
            await ShowMessage("Exported", $"Saved the blackboard to:\n{p}");
        }
        catch (Exception ex)
        {
            await ShowMessage("Couldn't export", ex.Message);
        }
        finally
        {
            tab.Busy = false;
        }
    }

    // ---- crash recovery ------------------------------------------------------------------

    void WriteRecovery()
    {
        foreach (var tab in _tabs)
        {
            if (!tab.JournalPending || !tab.IsDirty) continue;
            tab.JournalPending = false;
            var data = Recovery.Snapshot(tab.Store);
            var key = tab.JournalKey;
            _ = Task.Run(() => Recovery.Write(key, data));
        }
    }

    async Task OfferRecovery(DocumentTab tab)
    {
        var rec = Recovery.TryRead(tab.JournalKey, tab.Store.PageCount);
        if (rec is not { Count: > 0 }) return;
        if (await Ask("Recover unsaved changes?",
                "pdofile closed before your last changes to this file were saved. Restore them?", "Restore", "Discard"))
        {
            Restore(tab, rec);
            tab.Engine?.PreImport(rec.Keys);
        }
        else Recovery.Delete(tab.JournalKey);
    }

    void Restore(DocumentTab tab, Dictionary<int, List<Stroke>> rec)
    {
        var groups = new Dictionary<int, int>();
        foreach (var (page, strokes) in rec)
        {
            tab.Store.Restore(page, strokes.Select(s =>
            {
                int g = 0;
                if (s.Group != 0 && !groups.TryGetValue(s.Group, out g)) groups[s.Group] = g = Stroke.NewGroup();
                return s.Clone(group: g);
            }).ToList());
        }
        tab.SavedVersion = -1;
        UpdateTab(tab);
        if (tab.IsBoard) tab.View.FitWidth();
    }

    /// <summary>A board that never got a file has nothing to open it by, so it is offered at startup.</summary>
    async Task RecoverUntitledBoards()
    {
        var keys = Recovery.UntitledBoards();
        if (keys.Count == 0) return;
        string what = keys.Count == 1 ? "an unsaved blackboard" : $"{keys.Count} unsaved blackboards";
        if (!await Ask("Recover unsaved blackboards?", $"pdofile closed before {what} could be saved. Restore?", "Restore", "Discard"))
        {
            foreach (var k in keys) Recovery.Delete(k);
            return;
        }
        foreach (var k in keys)
        {
            var rec = Recovery.TryRead(k, 1);
            if (rec is not { Count: > 0 })
            {
                Recovery.Delete(k);
                continue;
            }
            var store = new InkStore(1);
            store.Acknowledge(0);
            var tab = await AddTab(store, null, null, k);
            tab.View.LoadBoard(store);
            Restore(tab, rec);
        }
    }

    // ---- drag and drop -------------------------------------------------------------------

    void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var f in items.OfType<StorageFile>().Where(f =>
                     f.FileType.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || BoardFile.IsBoardPath(f.Path)).ToList())
            await OpenPath(f.Path);
    }

    // ---- blackboard panels ---------------------------------------------------------------

    void WireBoardUi()
    {
        BoardUi.ToolSelected += SetTool;
        BoardUi.StrokeColorPicked += PickColor;
        BoardUi.FillColorPicked += c =>
        {
            _settings.FillColor = c;
            if (c != ToolSettings.NoFill) DocView.RecolorSelectionFill(c);
            SyncToolbar();
        };
        BoardUi.StyleChanged += () =>
        {
            SyncToolbar();
            DocView.RefreshOverlay();
        };
        BoardUi.ThemeChanged += () =>
        {
            BoardTheme.FitToTheme(_settings);
            DocView.BoardThemeChanged();
            SyncToolbar();
        };
        BoardUi.RulerToggled += ToggleRuler;
        BoardUi.UndoRequested += () => DocView.Undo();
        BoardUi.RedoRequested += () => DocView.Redo();
        BoardUi.ZoomRequested += d =>
        {
            if (d == 0) DocView.SetZoomPercent(100);
            else DocView.ZoomBy(d > 0 ? 1.2f : 1 / 1.2f);
        };
    }

    void SyncBoard() => BoardUi.Sync(_settings, BoardTheme.StrokesFor(_settings.BoardDark), HlColors, DocView.HasSelection);
}
