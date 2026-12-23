using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PhotoExplorer.Application;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Services;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation.Services;
using PhotoExplorer.Presentation.ViewModels;
using PhotoExplorer.Presentation.Views;

namespace PhotoExplorer;

public partial class App : WpfApplication
{
    private ServiceProvider? _serviceProvider;
    private TrayIcon? _tray;
    private Mutex? _singleInstance;
    private EventWaitHandle? _showSignal;
    private const string InstanceName = "PhotoExplorer.SingleInstance";
    private const string ShowSignalName = "PhotoExplorer.ShowWindow";

    /// <summary>スクリーンショット作成中の出力先（通常の起動では null）</summary>
    private static string? _screenshotDir;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ReportFatal(args.ExceptionObject as Exception, "予期しないエラー");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            args.SetObserved();
        };

        // README 用のスクリーンショットを作る: PhotoExplorer.exe --screenshots <出力フォルダ>
        int shotIndex = Array.IndexOf(e.Args, "--screenshots");
        string? screenshotDir = _screenshotDir = shotIndex >= 0 && shotIndex + 1 < e.Args.Length ? e.Args[shotIndex + 1] : null;
        if (screenshotDir != null)
            Environment.SetEnvironmentVariable(AppPaths.DataDirEnvironmentVariable,
                Path.Combine(Path.GetTempPath(), "PhotoExplorerScreenshots", "data"));

        // 2 つ目の起動は、すでに動いている（タスクトレイにいる）ほうのウィンドウを開いて終わる
        bool startInTray = screenshotDir == null && e.Args.Contains(StartupRegistration.TrayArgument, StringComparer.OrdinalIgnoreCase);
        if (screenshotDir == null && !AcquireSingleInstance(signalExisting: !startInTray))
        {
            Shutdown(0);
            return;
        }

        try
        {
            AppPaths.EnsureCreated();
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();

            // 画面を作る前に配色を決める（スクリーンショットは環境に左右されないようにライトで撮る）
            var theme = _serviceProvider.GetRequiredService<MainViewModel>().Theme;
            AppTheme.Initialize(screenshotDir != null ? ThemeChoice.Light : theme, dark =>
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                    dark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light));

            var window = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Closed += (_, _) => Shutdown();

            if (screenshotDir == null) SetUpTray(window, _serviceProvider.GetRequiredService<MainViewModel>());

            if (startInTray && _tray != null)
                window.StartHidden(); // Windows のサインイン時: ウィンドウは出さずにカメラの接続を待つ
            else
                window.Show();

            if (screenshotDir != null)
                _ = Presentation.Tools.ScreenshotRunner.RunAsync(this, window,
                    _serviceProvider.GetRequiredService<MainViewModel>(), screenshotDir);
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "起動に失敗しました");
            Shutdown(1);
        }
    }

    // ===================== 多重起動の防止 =====================

    private bool AcquireSingleInstance(bool signalExisting)
    {
        try
        {
            _singleInstance = new Mutex(true, $@"Local\{InstanceName}", out bool created);
            if (!created)
            {
                if (signalExisting)
                {
                    try { using var show = EventWaitHandle.OpenExisting($@"Local\{ShowSignalName}"); show.Set(); } catch { }
                }
                _singleInstance.Dispose();
                _singleInstance = null;
                return false;
            }

            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{ShowSignalName}");
            var signal = _showSignal;
            new Thread(() =>
            {
                try
                {
                    while (signal.WaitOne())
                        Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowFromTray());
                }
                catch { /* 終了時に破棄されたら抜ける */ }
            }) { IsBackground = true, Name = "PhotoExplorer show signal" }.Start();
        }
        catch { /* 確認できない環境ではそのまま起動する */ }
        return true;
    }

    // ===================== タスクトレイ =====================

    private void SetUpTray(MainWindow window, MainViewModel vm)
    {
        try { _tray = new TrayIcon(); }
        catch (Exception ex) { WriteCrashLog(ex); return; }

        var tray = _tray;
        window.TrayAvailable = true;
        tray.OpenRequested += (_, _) => window.ShowFromTray();
        tray.ExitRequested += (_, _) => window.ExitApplication();
        tray.ImportRequested += (_, _) => ImportFromTray(window, vm);

        window.HiddenToTray += (_, firstTime) =>
        {
            if (firstTime)
                tray.Notify("PhotoExplorer はタスクトレイで動いています",
                    "カメラや SD カードをつなぐとお知らせします。終了するにはアイコンを右クリックして「終了」を選んでください。");
        };

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.PendingCamera))
                tray.SetImportAvailable(vm.PendingCamera?.DisplayName);
        };
        vm.CameraDetected += (_, camera) =>
        {
            if (window.IsActive) return; // 画面を見ているならバナーで十分
            if (vm.CameraAutoImport)
                tray.Notify("カメラを検出しました", $"{camera.DisplayName}\n新しい写真を自動で取り込みます。");
            else
                tray.Notify("カメラを検出しました", $"{camera.DisplayName}\nここをクリックすると新しい写真を取り込みます。",
                    onClick: () => ImportFromTray(window, vm));
        };
        vm.CameraImportFinished += (_, result) =>
        {
            if (window.IsActive) return;
            bool problem = result.Organize is { TotalErrors: > 0 } || result.KeptOnCard > 0;
            tray.Notify("カメラからの取り込みが終わりました", result.Summary, warning: problem);
        };
        vm.WorkingCopyNeedsConfirmation += (_, message) =>
            tray.Notify("作業用フォルダへのコピーを保留しました", message + "\nここをクリックすると確認してコピーします。", warning: true,
                onClick: () =>
                {
                    window.ShowFromTray();
                    if (vm.CopyPendingWorkingCopyCommand.CanExecute(null)) vm.CopyPendingWorkingCopyCommand.Execute(null);
                });
        vm.CameraImportFailed += (_, message) =>
            tray.Notify("カメラから取り込めませんでした", message, warning: true);
    }

    private static void ImportFromTray(MainWindow window, MainViewModel vm)
    {
        window.ShowFromTray();
        if (vm.ImportFromCameraCommand.CanExecute(null)) vm.ImportFromCameraCommand.Execute(null);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_ => new MappingConfigProvider(MappingConfig.DefaultPath));
        services.AddSingleton<INormalizer>(sp => new Normalizer(sp.GetRequiredService<MappingConfigProvider>()));
        services.AddSingleton<IPathResolver, PathResolver>();
        services.AddSingleton<IDuplicateDetector<ImageAsset>, DuplicateDetector>();
        services.AddSingleton<IFileScanner, FileScanner>();
        services.AddSingleton<IMetadataExtractor>(_ => new ExifToolMetadataExtractor());
        services.AddSingleton<IFileOperator, FileOperator>();
        services.AddSingleton<IAssetRepository>(_ => new SqliteAssetRepository(AppPaths.AssetDatabase));
        services.AddSingleton(_ => new StatsHistoryRepository(AppPaths.HistoryDatabase));
        services.AddSingleton<IRunHistory>(sp => sp.GetRequiredService<StatsHistoryRepository>());
        services.AddSingleton(_ => new OperationJournal(AppPaths.HistoryDatabase));
        services.AddSingleton<UndoService>();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<IOrganizeUseCase, OrganizeUseCase>();
        services.AddSingleton(_ => new CameraImportHistory(AppPaths.HistoryDatabase));
        services.AddSingleton<IPortableCameraAccess, PortableCameraProvider>();
        services.AddSingleton(sp => new CameraImportService(
            sp.GetRequiredService<IOrganizeUseCase>(),
            sp.GetRequiredService<OperationJournal>(),
            sp.GetRequiredService<CameraImportHistory>(),
            sp.GetRequiredService<IPortableCameraAccess>(),
            Path.Combine(AppPaths.DataDirectory, "import")));

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        ReportFatal(e.Exception, "エラーが発生しました");
    }

    private static void ReportFatal(Exception? ex, string title)
    {
        var logPath = WriteCrashLog(ex);
        if (_screenshotDir != null)
        {
            // 無人実行（CI）ではダイアログを閉じる人がいないので、原因を書き出してすぐ終わる
            try
            {
                Directory.CreateDirectory(_screenshotDir);
                File.WriteAllText(Path.Combine(_screenshotDir, "screenshot-error.txt"), $"{title}\n{ex}");
            }
            catch { }
            Environment.Exit(1);
        }
        var message = $"{title}。\n\n{ex?.Message}\n\n詳細はログに記録しました:\n{logPath}";
        try
        {
            System.Windows.MessageBox.Show(message, "PhotoExplorer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
    }

    private static string WriteCrashLog(Exception? ex)
    {
        try
        {
            AppPaths.EnsureCreated();
            var sb = new StringBuilder()
                .AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({Presentation.ViewModels.MainViewModel.BuildVersionText(typeof(App).Assembly)}) ====")
                .AppendLine(ex?.ToString() ?? "(例外情報なし)");
            File.AppendAllText(AppPaths.CrashLog, sb.ToString());
        }
        catch { }
        return AppPaths.CrashLog;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _serviceProvider?.Dispose();
        try { _showSignal?.Dispose(); } catch { }
        try { _singleInstance?.ReleaseMutex(); } catch { }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
