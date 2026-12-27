using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using PhotoExplorer.Presentation.ViewModels;

namespace PhotoExplorer.Presentation.Views;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        // 詳細オプションを開いても、下の進捗と一覧が隠れない高さにする（入りきらない分はスクロール）
        SizeChanged += (_, e) => OptionsScroll.MaxHeight = Math.Max(220, e.NewSize.Height - 540);
        _vm = viewModel;
        DataContext = viewModel;

        RestoreWindowPlacement();
        viewModel.LogAppended += (_, _) => ScrollLogToEnd();

        // DatePicker の透かし文字（既定は英語の "Select a date"）を日本語にする
        EventManager.RegisterClassHandler(typeof(DatePicker), LoadedEvent, new RoutedEventHandler(LocalizeDatePicker));

        // ライブラリ: 幅に合わせて 1 行の枚数を変え、タブを初めて開いたときに読み込む
        LibraryList.SizeChanged += (_, e) => _vm.Library.SetAvailableWidth(e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 8);
        LibraryList.PreviewMouseDown += (_, _) => LibraryList.Focus();
        LibraryList.PreviewKeyDown += OnLibraryKeyDown;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == MainTabs && MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
        };
        Loaded += (_, _) =>
        {
            if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
        };

        AddHandler(PreviewDragOverEvent, new DragEventHandler(OnPreviewDragOver), handledEventsToo: true);
        AddHandler(PreviewDropEvent, new DragEventHandler(OnPreviewDrop), handledEventsToo: true);
    }

    private void OnOpenOrganizeTab(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = OrganizeTab;

    /// <summary>F5・Ctrl+S・Ctrl+E は開いているタブに応じて動作を変える</summary>
    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        bool library = MainTabs.SelectedItem == LibraryTab, organize = MainTabs.SelectedItem == OrganizeTab;
        System.Windows.Input.ICommand? command = (System.Windows.Input.Keyboard.Modifiers, e.Key) switch
        {
            (System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.F5) when library     => _vm.Library.ReloadCommand,
            (System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.F5) when organize    => _vm.StartCommand,
            (System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.S) when organize  => _vm.SaveLogCommand,
            (System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.E) when library   => _vm.Library.ExportCsvCommand,
            (System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.E) when organize  => _vm.ExportCsvCommand,
            _ => null,
        };
        if (command == null) return;
        FocusedInput.Commit();
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    private void OnLibraryKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        IReadOnlyList<LibraryItemViewModel>? targetRow = e.Key switch
        {
            System.Windows.Input.Key.Left  => _vm.Library.MoveSelection(-1),
            System.Windows.Input.Key.Right => _vm.Library.MoveSelection(1),
            System.Windows.Input.Key.Up    => _vm.Library.MoveSelectionRow(-1),
            System.Windows.Input.Key.Down  => _vm.Library.MoveSelectionRow(1),
            _ => null,
        };
        if (targetRow != null)
        {
            LibraryList.ScrollIntoView(targetRow);
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Enter && _vm.Library.OpenCommand.CanExecute(null))
        {
            _vm.Library.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ScrollLogToEnd()
    {
        if (!_vm.AutoScroll || LogListBox.Items.Count == 0) return;
        LogListBox.ScrollIntoView(LogListBox.Items[^1]);
    }

    private const double DefaultLibraryPreviewWidth = 340;

    // ---- タスクトレイ常駐とカメラの接続検出 ----

    /// <summary>タスクトレイのアイコンがある（閉じるボタンでトレイにしまえる）</summary>
    public bool TrayAvailable { get; set; }

    /// <summary>トレイにしまったとき。引数は初めてしまったかどうか</summary>
    public event EventHandler<bool>? HiddenToTray;

    private bool _exitRequested;
    private bool _hiddenOnce;
    private DispatcherTimer? _deviceDebounce;

    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;

    /// <summary>ウィンドウを出さずに起動する（接続の通知を受けるためにウィンドウハンドルだけ作る）</summary>
    public void StartHidden()
    {
        new WindowInteropHelper(this).EnsureHandle();
        _hiddenOnce = true; // サインイン時の起動では「トレイにいます」の案内を出さない
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!IsLoaded) return;
        // 他のウィンドウの後ろに隠れないように一瞬だけ最前面にする
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>トレイにしまわずに本当に終了する</summary>
    public void ExitApplication()
    {
        _exitRequested = true;
        if (!IsVisible && _vm.IsRunning) Show(); // 処理中の確認ダイアログを出せるように
        Close();
        if (!_closed) _exitRequested = false; // 確認で「いいえ」を選んだ
    }

    private bool _closed;

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WndProc);

        // 機器の接続・取り外しは続けて何度も届くので、落ち着いてから 1 回だけ調べる
        _deviceDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _deviceDebounce.Tick += (_, _) =>
        {
            _deviceDebounce.Stop();
            _ = _vm.RefreshCamerasAsync(notify: true);
        };
        // 起動時にすでにつながっているカメラも知らせる
        _deviceDebounce.Start();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE && _deviceDebounce != null)
        {
            int ev = wParam.ToInt32();
            if (ev is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
            {
                _deviceDebounce.Stop();
                _deviceDebounce.Start();
            }
        }
        return IntPtr.Zero;
    }

    private static void LocalizeDatePicker(object sender, RoutedEventArgs e)
    {
        if (sender is not DatePicker dp) return;
        if (dp.Template.FindName("PART_TextBox", dp) is System.Windows.Controls.Primitives.DatePickerTextBox tb)
        {
            tb.ApplyTemplate();
            if (tb.Template.FindName("PART_Watermark", tb) is ContentControl wm)
                wm.Content = "日付を選択";
        }
    }

    // ---- フォルダのドラッグ＆ドロップ（Tag="Input" / "Output" / "Trash" のテキストボックス） ----

    private static string? DropTarget(DragEventArgs e) =>
        (e.OriginalSource as DependencyObject) is { } src && FindTaggedTextBox(src) is { Tag: string tag } ? tag : null;

    private static TextBox? FindTaggedTextBox(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is TextBox { Tag: string } tb) return tb;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && DropTarget(e) != null)
        {
            e.Effects = DragDropEffects.Link;
            e.Handled = true;
        }
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (DropTarget(e) is not { } target) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            _vm.SetDroppedFolder(target, paths[0]);
            e.Handled = true;
        }
    }

    // ---- ウィンドウの位置・大きさ・タブを保存 ----

    private void RestoreWindowPlacement()
    {
        var p = _vm.Preferences;
        if (p.WindowWidth >= MinWidth) Width = p.WindowWidth;
        if (p.WindowHeight >= MinHeight) Height = p.WindowHeight;

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!double.IsNaN(p.WindowLeft) && !double.IsNaN(p.WindowTop)
            && screen.Contains(new Point(p.WindowLeft + 50, p.WindowTop + 20)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = p.WindowLeft;
            Top = p.WindowTop;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (p.WindowMaximized) WindowState = WindowState.Maximized;
        if (p.MainTab >= 0 && p.MainTab < MainTabs.Items.Count) MainTabs.SelectedIndex = p.MainTab;
        if (p.LibraryPreviewWidth >= LibraryPreviewColumn.MinWidth)
            LibraryPreviewColumn.Width = new GridLength(Math.Min(p.LibraryPreviewWidth, 1200));
        LibrarySplitter.MouseDoubleClick += (_, _) => LibraryPreviewColumn.Width = new GridLength(DefaultLibraryPreviewWidth);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 画面の読み込み（InitializeComponent）に失敗したウィンドウが終了時に閉じられる場合は、何もせずに閉じる
        if (_vm is null)
        {
            base.OnClosing(e);
            return;
        }

        // 閉じるボタンではタスクトレイにしまい、カメラの接続を待ち続ける（処理中ならそのまま続ける）
        if (!_exitRequested && TrayAvailable && _vm.MinimizeToTray)
        {
            e.Cancel = true;
            SavePlacement();
            Hide();
            HiddenToTray?.Invoke(this, !_hiddenOnce);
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
        base.OnClosing(e);
    }

    private void SavePlacement()
    {
        if (!IsLoaded) return; // 一度も表示していない（トレイで起動したまま終了した）ときは保存しない
        var p = _vm.Preferences;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        p.WindowLeft = bounds.Left;
        p.WindowTop = bounds.Top;
        p.WindowWidth = bounds.Width;
        p.WindowHeight = bounds.Height;
        p.WindowMaximized = WindowState == WindowState.Maximized;
        p.MainTab = MainTabs.SelectedIndex;
        if (LibraryPreviewColumn.ActualWidth > 0) p.LibraryPreviewWidth = LibraryPreviewColumn.ActualWidth;
        _vm.SavePreferences();
    }
}
