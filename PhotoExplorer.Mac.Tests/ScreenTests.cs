using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation;
using PhotoExplorer.Presentation.Tools;
using PhotoExplorer.Presentation.ViewModels;
using PhotoExplorer.Presentation.Views;
using PhotoExplorer.Tests;

namespace PhotoExplorer.Mac.Tests;

/// <summary>
/// 本物の画面を組み立てて、整理の実行から全タブの表示までを通す。
/// 環境変数 PHOTOEXPLORER_SCREENSHOTS にフォルダを指定すると、各タブの画像も保存する。
/// </summary>
public sealed class ScreenTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("PhotoExplorerMac").FullName;

    public ScreenTests()
    {
        Environment.SetEnvironmentVariable("PHOTOEXPLORER_DATA_DIR", Path.Combine(_root, "data"));
        Dialogs.AutoAnswer = true;
    }

    public void Dispose()
    {
        Dialogs.AutoAnswer = null;
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [ExifToolFact]
    public Task AllTabs_WorkEndToEnd_WithoutBindingErrors() => HeadlessApp.Run(async () =>
    {
        var photos = Path.Combine(_root, "SDカード");
        var output = Path.Combine(_root, "Pictures");
        int unique = ScreenshotRunner.CreateDemoPhotos(photos);
        AppPaths.EnsureCreated();
        HeadlessApp.BindingErrors.Clear();

        await using var provider = AppServices.Build();
        var window = provider.GetRequiredService<MainWindow>();
        var vm = provider.GetRequiredService<MainViewModel>();
        window.Width = 1280;
        window.Height = 900;
        window.Show();

        // 整理（お試し → コピー → 元に戻す → コピー）。ログは表示していないタブで進める
        window.MainTabs.SelectedItem = window.OrganizeTab;
        window.OrganizeTabs.SelectedItem = window.FilesSubTab;
        vm.InputDirectory = photos;
        vm.OutputDirectory = output;
        vm.TrashDirectory = Path.Combine(_root, "重複");
        await Run(vm, OperationMode.DryRun);
        Assert.Equal(0, CountPhotos(output));
        await Run(vm, OperationMode.Copy);
        Assert.Equal(unique, CountPhotos(output));
        vm.UndoLastRunCommand.Execute(null);
        await WaitIdle(vm);
        Assert.Equal(0, CountPhotos(output));
        await Run(vm, OperationMode.Copy);
        Assert.Equal(unique, CountPhotos(output));

        await Settle();
        Assert.NotEmpty(window.AssetsGrid.GetVisualDescendants().OfType<DataGridRow>());
        Save(window, "organize-files");
        window.OrganizeTabs.SelectedItem = window.DuplicatesSubTab;
        await Settle();
        Save(window, "organize-duplicates");

        // 実行ログ: 後から開いても最後の行まで進み、詳細オプションを開いても、いちばん小さいウィンドウでも見える
        window.OrganizeTabs.SelectedItem = window.LogSubTab;
        await Settle();
        AssertLogAtEnd(window);
        Save(window, "organize-log");
        window.OptionsExpander.IsExpanded = true;
        await Settle(500); // 開く動きが終わるまで
        AssertLogAtEnd(window);
        Save(window, "organize-options");
        window.Height = window.MinHeight;
        await Settle();
        AssertLogAtEnd(window);
        Save(window, "organize-small");
        window.OptionsExpander.IsExpanded = false;
        window.Height = 900;

        // ライブラリ: 写真を選ぶと右側にプレビューの情報が出る
        await vm.Library.EnsureLoadedAsync();
        window.MainTabs.SelectedItem = window.LibraryTab;
        await Settle();
        vm.Library.Selected = vm.Library.Rows.First().First();
        await Settle();
        Save(window, "library");

        foreach (var (tab, name) in new[] { (window.StatisticsTab, "stats"), (window.SettingsTab, "settings"), (window.HelpTab, "help") })
        {
            window.MainTabs.SelectedItem = tab;
            await Settle();
            Save(window, name);
        }

        AppTheme.Set(ThemeChoice.Dark);
        window.MainTabs.SelectedItem = window.LibraryTab;
        await Settle();
        Save(window, "library-dark");
        AppTheme.Set(ThemeChoice.Light);
        window.Close();

        // 「まだ選んでいない」などの null は正常なので、名前や型の間違いだけを数える
        var errors = HeadlessApp.BindingErrors.Where(e => !e.EndsWith("Value is null.", StringComparison.Ordinal)).Distinct().ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    });

    [Fact]
    public Task Dialogs_WaitForAnswer() => HeadlessApp.Run(() =>
    {
        bool shown = false;
        DispatcherTimer.RunOnce(() => shown = true, TimeSpan.FromMilliseconds(50));
        Assert.Equal(42, UiThread.Wait(Task.Delay(200).ContinueWith(_ => 42)));
        Assert.True(shown, "待っている間も画面が動く");
        return Task.CompletedTask;
    });

    private static void AssertLogAtEnd(MainWindow window)
    {
        var scroll = window.LogListBox.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(window.LogListBox.Bounds.Height >= 100, $"実行ログが見える高さがある: {window.LogListBox.Bounds.Height}");
        Assert.True(scroll.Offset.Y > 0 && scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 16,
            $"自動スクロールでログの最後の行まで進む: {scroll.Offset.Y} + {scroll.Viewport.Height} / {scroll.Extent.Height}");
    }

    private static int CountPhotos(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.JPG", SearchOption.AllDirectories).Count() : 0;

    private static async Task Run(MainViewModel vm, OperationMode mode)
    {
        vm.OperationMode = mode;
        vm.StartCommand.Execute(null);
        await WaitIdle(vm);
    }

    private static async Task WaitIdle(MainViewModel vm)
    {
        var limit = DateTime.UtcNow.AddMinutes(1);
        await Task.Delay(300);
        while (vm.IsRunning)
        {
            Assert.True(DateTime.UtcNow < limit, "処理が終わりません");
            await Task.Delay(50);
        }
    }

    private static async Task Settle(int ms = 120)
    {
        for (int i = 0; i < ms / 30; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Save(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("PHOTOEXPLORER_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
    }
}
