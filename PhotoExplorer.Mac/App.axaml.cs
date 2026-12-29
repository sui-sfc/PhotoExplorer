using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation;
using PhotoExplorer.Presentation.Services;
using PhotoExplorer.Presentation.Tools;
using PhotoExplorer.Presentation.ViewModels;
using PhotoExplorer.Presentation.Views;

namespace PhotoExplorer;

public sealed class App : Avalonia.Application
{
    private ServiceProvider? _services;
    private MainWindow? _window;
    private FileStream? _instanceLock;
    private TrayIcon? _tray;

    /// <summary>スクリーンショット作成中の出力先（通常の起動では null）</summary>
    private static string? _screenshotDir;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportFatal(e.ExceptionObject as Exception, "予期しないエラー");
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ReportFatal(e.Exception, "エラーが発生しました");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog(e.Exception);
            e.SetObserved();
        };

        // 画面の確認・README 用のスクリーンショットを作る: PhotoExplorer --screenshots <出力フォルダ>
        var args = desktop.Args ?? [];
        int shotIndex = Array.IndexOf(args, "--screenshots");
        _screenshotDir = shotIndex >= 0 && shotIndex + 1 < args.Length ? Path.GetFullPath(args[shotIndex + 1]) : null;
        if (_screenshotDir != null)
            Environment.SetEnvironmentVariable("PHOTOEXPLORER_DATA_DIR", Directory.CreateTempSubdirectory("PhotoExplorerScreenshots").FullName);

        try
        {
            AppPaths.EnsureCreated();
            if (!AcquireSingleInstance())
            {
                desktop.Shutdown();
                return;
            }

            _services = AppServices.Build();
            var vm = _services.GetRequiredService<MainViewModel>();
            // 画面を作る前に配色を決める（スクリーンショットは環境に左右されないようにライトで撮る）
            AppTheme.Initialize(_screenshotDir != null ? ThemeChoice.Light : vm.Theme);

            var window = _window = _services.GetRequiredService<MainWindow>();
            window.Closed += (_, _) => desktop.Shutdown();
            desktop.Exit += (_, _) =>
            {
                _tray?.Dispose();
                _services.Dispose();
                _instanceLock?.Dispose();
            };

            if (_screenshotDir != null)
            {
                desktop.MainWindow = window;
                window.Show();
                _ = ScreenshotRunner.RunAsync(desktop, window, vm, _screenshotDir);
                return;
            }

            SetUpTray(window, vm);
            // Dock のアイコンをクリックしたとき・もう一度開いたとき
            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) window.ShowFromTray(); };

            // MainWindow に入れると自動で表示されるので、ログイン時の起動では表示するときまで入れない
            if (args.Contains(StartupRegistration.TrayArgument, StringComparer.OrdinalIgnoreCase)) window.StartHidden();
            else window.ShowFromTray();
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "起動に失敗しました");
            desktop.Shutdown(1);
        }
    }

    /// <summary>
    /// 同じデータを 2 つのアプリで同時に書き換えないようにする。
    /// ふつうの開き方では macOS が起動中のアプリを前に出すので、ここで止まるのはコマンドで直接起動したときだけ
    /// </summary>
    private bool AcquireSingleInstance()
    {
        try
        {
            _instanceLock = new FileStream(Path.Combine(AppPaths.DataDirectory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    // ===================== メニューバーのアイコン =====================

    private void SetUpTray(MainWindow window, MainViewModel vm)
    {
        var open = new NativeMenuItem("PhotoExplorer を開く");
        open.Click += (_, _) => window.ShowFromTray();
        var import = new NativeMenuItem("カードから取り込む") { IsVisible = false };
        import.Click += (_, _) =>
        {
            window.ShowFromTray();
            if (vm.ImportFromCameraCommand.CanExecute(null)) vm.ImportFromCameraCommand.Execute(null);
        };
        var exit = new NativeMenuItem("終了");
        exit.Click += (_, _) => window.ExitApplication();

        try
        {
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://PhotoExplorer/Assets/TrayIcon.png"))),
                ToolTipText = "PhotoExplorer（カードの接続を待っています）",
                Menu = new NativeMenu { Items = { open, import, new NativeMenuItemSeparator(), exit } },
            };
            MacOSProperties.SetIsTemplateIcon(_tray, true); // メニューバーの明暗に合わせて色を変える
            TrayIcon.SetIcons(this, [_tray]);
            window.TrayAvailable = true;
        }
        catch (Exception ex) { WriteCrashLog(ex); }

        window.HiddenToTray += (_, _) => Shell.Notify("PhotoExplorer はメニューバーで動いています",
            "SD カードをつなぐとお知らせします。終了するには、メニューバーのアイコンから「終了」を選んでください。");

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MainViewModel.PendingCamera)) return;
            import.IsVisible = vm.PendingCamera != null;
            if (vm.PendingCamera is { } camera) import.Header = $"{camera.DisplayName} から取り込む";
        };

        // 通知はクリックしてもアプリを開けないので、次にすることを文章で伝える。画面を見ているときはバナーで十分
        void Notify(string title, string message)
        {
            if (!window.IsActive) Shell.Notify(title, message);
        }
        vm.CameraDetected += (_, camera) => Notify("カードを検出しました", camera.DisplayName
            + (vm.CameraAutoImport ? "\n新しい写真を自動で取り込みます。" : "\nメニューバーのアイコンから新しい写真を取り込めます。"));
        vm.CameraImportFinished += (_, result) => Notify("取り込みが終わりました", result.Summary);
        vm.CameraImportFailed += (_, message) => Notify("取り込めませんでした", message);
        vm.WorkingCopyNeedsConfirmation += (_, message) => Notify("作業用フォルダへのコピーを保留しました", message + "\nアプリを開くと確認してコピーできます。");
    }

    private void OnAbout(object? sender, EventArgs e) => _window?.ShowHelp();

    // ===================== エラー =====================

    private static void ReportFatal(Exception? ex, string title)
    {
        var logPath = WriteCrashLog(ex);
        if (_screenshotDir != null)
        {
            // 無人実行（CI）ではダイアログを閉じる人がいないので、原因を書き出してすぐ終わる
            Console.Error.WriteLine($"{title}\n{ex}");
            Environment.Exit(1);
        }
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                Dialogs.Error($"{title}。\n\n{ex?.Message}\n\n詳細はログに記録しました:\n{logPath}");
        }
        catch { }
    }

    private static string WriteCrashLog(Exception? ex)
    {
        try
        {
            AppPaths.EnsureCreated();
            var sb = new StringBuilder()
                .AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({MainViewModel.BuildVersionText(typeof(App).Assembly)}) ====")
                .AppendLine(ex?.ToString() ?? "(例外情報なし)");
            File.AppendAllText(AppPaths.CrashLog, sb.ToString());
        }
        catch { }
        return AppPaths.CrashLog;
    }
}
