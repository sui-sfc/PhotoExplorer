using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PhotoExplorer.Presentation.ViewModels;

namespace PhotoExplorer.Presentation.Views;

public partial class MainWindow : Window
{
    private const double DefaultLibraryPreviewWidth = 340;

    private readonly MainViewModel _vm;
    private ColumnDefinition LibraryPreviewColumn => LibraryGrid.ColumnDefinitions[2];

    /// <summary>XAML のプレビュー用</summary>
    public MainWindow() => throw new NotSupportedException();

    public MainWindow(MainViewModel viewModel)
    {
        _vm = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        // 詳細オプションを開いたときや小さな画面でも下の進捗と一覧が隠れないように、設定の方をスクロールさせる
        OrganizePanel.SizeChanged += (_, e) => SettingsScroll.MaxHeight = Math.Max(160, e.NewSize.Height - 350);

        RestoreWindowPlacement();
        viewModel.LogAppended += (_, _) =>
        {
            if (viewModel.AutoScroll) ScrollLogToEnd();
        };
        // 別のタブを見ている間は送れないので、ログが表示されたとき（大きさが変わったときも）に最後の行まで送る
        LogListBox.SizeChanged += (_, _) =>
        {
            if (viewModel.AutoScroll) ScrollLogToEnd();
        };

        // ライブラリ: 幅に合わせて 1 行の枚数を変え、タブを初めて開いたときに読み込む
        LibraryList.SizeChanged += (_, e) => _vm.Library.SetAvailableWidth(e.NewSize.Width - 20);
        LibraryList.AddHandler(PointerPressedEvent, OnLibraryPointerPressed, RoutingStrategies.Tunnel);
        LibraryList.DoubleTapped += (_, e) => { if (PhotoAt(e.Source) is { } photo) _vm.Library.OpenCommand.Execute(photo); };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        MainTabs.SelectionChanged += (_, e) => { if (e.Source == MainTabs) LoadLibraryIfVisible(); };
        Opened += (_, _) => LoadLibraryIfVisible();
        LibrarySplitter.DoubleTapped += (_, _) => LibraryPreviewColumn.Width = new GridLength(DefaultLibraryPreviewWidth);

        AssetsGrid.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is ImageAssetViewModel asset)
                _vm.OpenFileCommand.Execute(asset);
        };

        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Tunnel);
        WatchCards();
    }

    private bool _scrollPending;

    /// <summary>追加した行が並べ終わってから送る。続けて呼ばれた分は 1 回にまとめる</summary>
    private void ScrollLogToEnd()
    {
        if (_scrollPending) return;
        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            if (LogListBox.ItemCount > 0) LogListBox.ScrollIntoView(LogListBox.ItemCount - 1);
        }, DispatcherPriority.Background);
    }

    private void LoadLibraryIfVisible()
    {
        if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
    }

    private void OnOpenOrganizeTab(object? sender, RoutedEventArgs e) => MainTabs.SelectedItem = OrganizeTab;

    public void ShowHelp()
    {
        MainTabs.SelectedItem = HelpTab;
        ShowFromTray();
    }

    // ---- キーボードとマウス ----

    /// <summary>⌘R・⌘S・⌘E は開いているタブに応じて動作を変える</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        bool library = MainTabs.SelectedItem == LibraryTab, organize = MainTabs.SelectedItem == OrganizeTab;
        ICommand? command = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, Key.F5) or (KeyModifiers.Meta, Key.R) => library ? _vm.Library.ReloadCommand : organize ? _vm.StartCommand : null,
            (KeyModifiers.Meta, Key.E) => library ? _vm.Library.ExportCsvCommand : organize ? _vm.ExportCsvCommand : null,
            (KeyModifiers.Meta, Key.S) when organize => _vm.SaveLogCommand,
            _ => null,
        };
        if (command != null)
        {
            e.Handled = true;
            FocusedInput.Commit();
            if (command.CanExecute(null)) command.Execute(null);
        }
        else if (LibraryList.IsKeyboardFocusWithin) OnLibraryKeyDown(e);
    }

    private void OnLibraryKeyDown(KeyEventArgs e)
    {
        var targetRow = e.Key switch
        {
            Key.Left  => _vm.Library.MoveSelection(-1),
            Key.Right => _vm.Library.MoveSelection(1),
            Key.Up    => _vm.Library.MoveSelectionRow(-1),
            Key.Down  => _vm.Library.MoveSelectionRow(1),
            _ => null,
        };
        if (targetRow != null)
        {
            LibraryList.ScrollIntoView(targetRow);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _vm.Library.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnLibraryPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (PhotoAt(e.Source) is not { } photo) return;
        _vm.Library.SelectCommand.Execute(photo);
        LibraryList.Focus();
    }

    private static LibraryItemViewModel? PhotoAt(object? source) => (source as StyledElement)?.DataContext as LibraryItemViewModel;

    // ---- フォルダのドラッグ＆ドロップ（Tag="Input" / "Output" / "Trash" / "WorkingCopy" のテキストボックス） ----

    private static string? DropTarget(DragEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true)?.Tag as string;

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        if (DropTarget(e) == null || !e.DataTransfer.Contains(DataFormat.File)) return;
        e.DragEffects = DragDropEffects.Link;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DropTarget(e) is not { } target || e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _vm.SetDroppedFolder(target, path);
        e.Handled = true;
    }

    // ---- カードの接続検出 ----

    /// <summary>/Volumes の顔ぶれが変わったら（カードの抜き差し）、カメラのカードがないか調べる。名前を見るだけなので負担はほぼない</summary>
    private void WatchCards()
    {
        string? known = null;
        void Check()
        {
            string now;
            try { now = string.Join('\n', Directory.EnumerateDirectories("/Volumes").Order(StringComparer.Ordinal)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            if (now == known) return;
            known = now;
            _ = _vm.RefreshCamerasAsync(notify: true);
        }
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => Check();
        timer.Start();
    }

    // ---- メニューバーへの常駐と終了 ----

    /// <summary>メニューバーのアイコンがある（ウィンドウを閉じても動き続けられる）</summary>
    public bool TrayAvailable { get; set; }

    /// <summary>初めてウィンドウを閉じて、メニューバーだけになったとき</summary>
    public event EventHandler? HiddenToTray;

    private bool _exitRequested;
    private bool _hiddenOnce;
    private bool _shown;

    /// <summary>ウィンドウを出さずに起動した（案内はもう要らない）</summary>
    public void StartHidden() => _hiddenOnce = true;

    public void ShowFromTray()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = this;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _shown = true;
    }

    /// <summary>メニューバーに残さずに本当に終了する</summary>
    public void ExitApplication()
    {
        _exitRequested = true;
        if (!_shown)
        {
            // 一度も表示していないウィンドウは Close しても Closed が来ない
            (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            return;
        }
        if (!IsVisible && _vm.IsRunning) ShowFromTray(); // 処理中の確認ダイアログを出せるように
        Close();
        _exitRequested = false; // 確認で「キャンセル」を選んだ
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        bool quitting = _exitRequested || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;

        // 閉じるボタンではメニューバーに残り、カードの接続を待ち続ける（処理中ならそのまま続ける）
        if (!quitting && TrayAvailable && _vm.MinimizeToTray)
        {
            e.Cancel = true;
            SavePlacement();
            Hide();
            if (!_hiddenOnce) HiddenToTray?.Invoke(this, EventArgs.Empty);
            _hiddenOnce = true;
            return;
        }

        if (_vm.IsRunning && _vm.ConfirmOnExitWhileRunning && !Dialogs.Confirm("処理中です。中断して終了しますか？\n（ここまでの操作は次回起動後も元に戻せます）", "終了の確認", warning: true, action: "中断して終了"))
        {
            e.Cancel = true;
            return;
        }
        if (_vm.IsRunning && _vm.StopCommand.CanExecute(null)) _vm.StopCommand.Execute(null);
        SavePlacement();
    }

    // ---- ウィンドウの位置・大きさ・タブを保存 ----

    private void RestoreWindowPlacement()
    {
        var p = _vm.Preferences;
        if (p.WindowWidth >= MinWidth) Width = p.WindowWidth;
        if (p.WindowHeight >= MinHeight) Height = p.WindowHeight;

        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (!double.IsNaN(p.WindowLeft) && !double.IsNaN(p.WindowTop))
        {
            var position = new PixelPoint((int)p.WindowLeft, (int)p.WindowTop);
            if (Screens.All.Any(s => s.WorkingArea.Contains(position + new PixelPoint(50, 20))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
        }

        if (p.WindowMaximized) WindowState = WindowState.Maximized;
        if (p.MainTab >= 0 && p.MainTab < MainTabs.ItemCount) MainTabs.SelectedIndex = p.MainTab;
        if (p.LibraryPreviewWidth >= LibraryPreviewColumn.MinWidth)
            LibraryPreviewColumn.Width = new GridLength(Math.Min(p.LibraryPreviewWidth, 1200));
    }

    private void SavePlacement()
    {
        if (!_shown) return;
        var p = _vm.Preferences;
        if (WindowState == WindowState.Normal)
        {
            p.WindowLeft = Position.X;
            p.WindowTop = Position.Y;
            p.WindowWidth = Width;
            p.WindowHeight = Height;
        }
        p.WindowMaximized = WindowState == WindowState.Maximized;
        p.MainTab = MainTabs.SelectedIndex;
        if (LibraryPreviewColumn.ActualWidth > 0) p.LibraryPreviewWidth = LibraryPreviewColumn.ActualWidth;
        _vm.SavePreferences();
    }
}
