using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation.ViewModels;
using PhotoExplorer.Presentation.Views;

namespace PhotoExplorer.Presentation.Tools;

/// <summary>
/// 配布する形のアプリが実際に動くことの確認と、README 用のスクリーンショット作成（PhotoExplorer --screenshots &lt;出力フォルダ&gt;）。
/// デモ用の写真を生成し、お試し・コピー・元に戻す・コピーの順に実行して、結果が正しくなければ終了コード 1 で終わる。
/// </summary>
internal static class ScreenshotRunner
{
    private sealed record DemoCamera(string Make, string Model, string Lens, string Prefix);

    private static readonly DemoCamera[] Cameras =
    [
        new("Canon", "Canon EOS R5", "RF24-105mm F4 L IS USM", "IMG_"),
        new("SONY", "ILCE-7M4", "FE 24-70mm F2.8 GM II", "DSC"),
        new("RICOH IMAGING COMPANY, LTD.", "RICOH GR IIIx", "GR LENS 26.1mm F2.8", "R00"),
    ];

    private static readonly (string Lat, string Lon)[] Places = [("35.6595", "139.7005"), ("35.0116", "135.7681"), ("26.2124", "127.6809")];

    public static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window, MainViewModel vm, string outputDir)
    {
        int exitCode = 0;
        var root = Directory.CreateTempSubdirectory("PhotoExplorerDemo").FullName;
        try
        {
            Log("デモ写真を作成");
            Directory.CreateDirectory(outputDir);
            var photos = Path.Combine(root, "SDカード");
            var output = Path.Combine(root, "Pictures");
            int unique = CreateDemoPhotos(photos);

            Log("確認ダイアログ");
            await CheckDialog(desktop, outputDir);
            Dialogs.AutoAnswer = true;

            window.Width = 1280;
            window.Height = 900;
            vm.InputDirectory = photos;
            vm.OutputDirectory = output;
            vm.TrashDirectory = Path.Combine(root, "重複");
            vm.FolderTemplate = "{yyyy}/{mm}/{camera}";
            Log("exiftool の確認");
            await Settle(1500); // exiftool の確認を待つ
            Check(vm.IsExifToolOk, "exiftool が見つかりません");

            Log("お試し");
            await Run(vm, OperationMode.DryRun);
            Log("コピー");
            Check(!Directory.Exists(output), "お試しなのにファイルが作られました");
            await Run(vm, OperationMode.Copy);
            Check(CountFiles(output) == unique, $"コピーされた数が違います: {CountFiles(output)} / {unique}");
            Log("元に戻す");
            vm.UndoLastRunCommand.Execute(null);
            await WaitIdle(vm);
            Log("もう一度コピー");
            Check(CountFiles(output) == 0, "元に戻したのにファイルが残っています");
            await Run(vm, OperationMode.Copy);
            Check(CountFiles(output) == unique, "2 回目のコピーの数が違います");

            Log("各画面を撮影");
            foreach (var (tab, subTab, name) in new (TabItem, TabItem?, string)[]
                     {
                         (window.OrganizeTab, window.LogSubTab, "mac-01-log"), (window.OrganizeTab, window.FilesSubTab, "mac-02-files"),
                         (window.OrganizeTab, window.DuplicatesSubTab, "mac-03-duplicates"), (window.StatisticsTab, null, "mac-04-statistics"),
                         (window.SettingsTab, null, "mac-05-settings"), (window.HelpTab, null, "mac-06-help"),
                     })
            {
                window.MainTabs.SelectedItem = tab;
                if (subTab != null) window.OrganizeTabs.SelectedItem = subTab;
                await Settle(1200);
                Save(window, outputDir, name);
            }

            Log("ライブラリ");
            window.MainTabs.SelectedItem = window.LibraryTab;
            await vm.Library.EnsureLoadedAsync();
            await Settle(500);
            vm.Library.Selected = vm.Library.Rows.FirstOrDefault()?.FirstOrDefault();
            await Settle(2500);
            Check(vm.Library.Preview != null, "写真のプレビューを作れませんでした");
            Save(window, outputDir, "mac-07-library");

            Log("ダークモード");
            AppTheme.Set(ThemeChoice.Dark);
            window.FilterToggle.IsChecked = true;
            await Settle(800);
            Save(window, outputDir, "mac-08-library-dark");
            window.MainTabs.SelectedItem = window.OrganizeTab;
            window.OptionsExpander.IsExpanded = true;
            await Settle(800);
            Save(window, outputDir, "mac-09-options-dark");
            window.OrganizeTabs.SelectedItem = window.LogSubTab;
            await Settle(800);
            Check(window.LogListBox.Bounds.Height >= 100, "詳細オプションを開くと実行ログが隠れます");
            var logScroll = window.LogListBox.GetVisualDescendants().OfType<ScrollViewer>().First();
            Check(logScroll.Offset.Y + logScroll.Viewport.Height >= logScroll.Extent.Height - 16, "自動スクロールでログの最後の行まで進みません");
            window.Height = window.MinHeight;
            await Settle(800);
            Save(window, outputDir, "mac-11-small");
            Check(window.LogListBox.Bounds.Height >= 100, "いちばん小さいウィンドウで実行ログが隠れます");
            Console.WriteLine($"スクリーンショットを保存しました: {outputDir}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            foreach (var line in vm.LogEntries.TakeLast(30)) Console.Error.WriteLine(line);
            exitCode = 1;
        }
        finally
        {
            Log("終了");
            Directory.Delete(root, recursive: true);
            desktop.Shutdown(exitCode);
        }
    }

    /// <summary>ダイアログは「閉じるまで戻らない」仕組みを自前で作っているので、本当に開いて閉じられるかを確かめる</summary>
    private static async Task CheckDialog(IClassicDesktopStyleApplicationLifetime desktop, string outputDir)
    {
        // 起動直後の遅い Mac でもダイアログより先に動かないよう、開いたのを確かめてから閉じる。
        // Avalonia のタイマーの中の例外はどこにも届かずに消えるので、自分で受け取る
        Exception? error = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (desktop.Windows.OfType<ConfirmDialog>().FirstOrDefault() is not { IsVisible: true } dialog) return;
            timer.Stop();
            Log("確認ダイアログを撮影して閉じる");
            try { Save(dialog, outputDir, "mac-10-confirm"); }
            catch (Exception ex) { error = ex; }
            dialog.Close();
        };
        timer.Start();
        await Settle(200);
        Log("確認ダイアログを開く");
        Check(!Dialogs.Confirm("写真を保存先へ移動します。元の場所からはなくなります。\n\n実行後でも「元に戻す」で取り消せます。", "移動しますか？", warning: true, action: "移動する"),
            "キャンセルしたのに実行する扱いになりました");
        if (error != null) throw new InvalidOperationException("ダイアログを撮影できませんでした", error);
    }

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>途中で止まったときに、どこまで進んだかがログからわかるようにする</summary>
    private static void Log(string step) => Console.Error.WriteLine($"[{Clock.Elapsed.TotalSeconds:F1}秒] {step}");

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static int CountFiles(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.JPG", SearchOption.AllDirectories).Count() : 0;

    private static async Task Run(MainViewModel vm, OperationMode mode)
    {
        vm.OperationMode = mode;
        vm.StartCommand.Execute(null);
        await WaitIdle(vm);
    }

    private static async Task WaitIdle(MainViewModel vm)
    {
        var clock = Stopwatch.StartNew();
        await Task.Delay(300);
        while (vm.IsRunning)
        {
            Check(clock.Elapsed < TimeSpan.FromMinutes(1), "処理が終わりません");
            await Task.Delay(100);
        }
    }

    private static async Task Settle(int ms)
    {
        await Task.Delay(ms);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Save(Window window, string dir, string name)
    {
        const double scale = 1.5;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)(window.Bounds.Width * scale), (int)(window.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
    }

    // ===================== デモ写真の生成 =====================

    /// <returns>重複を除いた枚数</returns>
    internal static int CreateDemoPhotos(string root)
    {
        var random = new Random(20240715);
        var exif = new List<string>();
        int n = 0;
        foreach (var (camera, index) in Cameras.Select((c, i) => (c, i)))
        {
            var folder = Path.Combine(root, "DCIM", $"{100 + index}DEMO");
            Directory.CreateDirectory(folder);
            for (int k = 0; k < 5 + index; k++)
            {
                var path = Path.Combine(folder, $"{camera.Prefix}{1001 + n}.JPG");
                DrawLandscape(path, n++);
                var shot = new DateTime(2023, 3, 1).AddDays(random.Next(560)).AddMinutes(random.Next(360, 1200));
                var place = Places[random.Next(Places.Length)];
                exif.AddRange([$"-Make={camera.Make}", $"-Model={camera.Model}", $"-LensModel={camera.Lens}",
                    $"-DateTimeOriginal={shot.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)}",
                    $"-GPSLatitude={place.Lat}", "-GPSLatitudeRef=N", $"-GPSLongitude={place.Lon}", "-GPSLongitudeRef=E",
                    $"-XMP:Rating={random.Next(0, 6)}", path, "-execute"]);
            }
        }
        exif.RemoveAt(exif.Count - 1);
        WriteExif(exif);

        var backup = Directory.CreateDirectory(Path.Combine(root, "バックアップ")).FullName;
        foreach (var source in Directory.GetFiles(Path.Combine(root, "DCIM"), "*.JPG", SearchOption.AllDirectories).Order().Take(2))
            File.Copy(source, Path.Combine(backup, Path.GetFileNameWithoutExtension(source) + " (1).JPG"));
        return n;
    }

    private static void WriteExif(List<string> args)
    {
        var psi = new ProcessStartInfo(ExifToolLocator.Resolve(null)) { UseShellExecute = false, RedirectStandardInput = true, StandardInputEncoding = new System.Text.UTF8Encoding(false) };
        foreach (var a in new[] { "-charset", "filename=utf8", "-@", "-", "-common_args", "-overwrite_original", "-q" }) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi)!;
        foreach (var a in args) process.StandardInput.WriteLine(a);
        process.StandardInput.Close();
        process.WaitForExit();
    }

    /// <summary>空・太陽・山の簡単な風景画</summary>
    private static void DrawLandscape(string path, int seed)
    {
        const int w = 900, h = 600;
        var r = new Random(seed * 7919 + 1);
        double hue = new[] { 20, 35, 200, 210, 260, 190 }[r.Next(6)];
        static IBrush Hsv(double h, double s, double v) => new SolidColorBrush(HsvColor.ToRgb((h % 360 + 360) % 360, s, v));

        using var bitmap = new RenderTargetBitmap(new PixelSize(w, h));
        using (var dc = bitmap.CreateDrawingContext())
        {
            dc.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(HsvColor.ToRgb(hue, 0.55, 0.95), 0), new GradientStop(HsvColor.ToRgb(hue, 0.2, 1), 1) },
            }, new Rect(0, 0, w, h));
            dc.DrawEllipse(Brush.Parse("#FFF4D6"), null, new Point(r.Next(120, w - 120), r.Next(80, 260)), 40, 40);
            for (int layer = 0; layer < 3; layer++)
            {
                double baseY = 350 + layer * 70;
                var points = new List<Point> { new(0, h), new(0, baseY) };
                for (double x = r.Next(60, 160); x < w; x += r.Next(60, 160)) points.Add(new Point(x, baseY - r.Next(10, 160 - layer * 40)));
                points.AddRange([new Point(w, baseY), new Point(w, h)]);
                dc.DrawGeometry(Hsv(hue + 200, 0.4, 0.55 - layer * 0.14), null, new PolylineGeometry(points, isFilled: true));
            }
        }
        bitmap.Save(path, new JpegBitmapEncoderOptions { Quality = 82 });
    }
}
